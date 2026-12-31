#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [ValidatePattern('^emulator-[0-9]+$')][string]$Serial,
    [string]$Adb='adb.exe',
    [switch]$Disposable
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$project=Split-Path -Parent $PSScriptRoot
$ca="$project\.cache\android"
$bt="$ca\sdk\build-tools\android-16"
$java=Join-Path (Get-ChildItem "$ca\jdk" -Directory|Select-Object -First 1).FullName 'bin\java.exe'
$version=([xml](Get-Content "$project\src\OneClash.csproj" -Raw)).Project.PropertyGroup.Version
$out=[IO.Directory]::CreateDirectory([IO.Path]::GetFullPath($OutputDirectory)).FullName
$hostId='app.oneclash.dev'
$pluginId='app.oneclash.core.xray.dev'
$main="$project\artifacts\$version\android-debug"
$dir="$project\artifacts\plugins\dev"
$apks=@("$dir\OneClash-core-xray-v26.12.22-1-dev.apk","$dir\OneClash-core-xray-v26.12.31-2-dev.apk","$dir\OneClash-core-xray-v26.12.22-3-dev.apk")
function Read-SignedPackage([string]$Path,[string]$Name,[int]$Code,[string[]]$Allowed){
    $info=& "$bt\aapt2.exe" dump badging $Path
    if($LASTEXITCODE -or !$info[0].StartsWith("package: name='$Name' versionCode='$Code' ")){throw 'Package identity mismatch'}
    $result=& $java -jar "$bt\lib\apksigner.jar" verify --print-certs $Path
    $found=[regex]::Matches(($result -join ' '),'certificate SHA-256 digest: ([a-fA-F0-9]{64})')
    if($LASTEXITCODE -or $found.Count -ne 1){throw 'APK signature failed'}
    $cert=$found[0].Groups[1].Value
    $zip=[IO.Compression.ZipFile]::OpenRead($Path)
    try{
        $libs=@($zip.Entries|Where-Object FullName -CLike 'lib/*'|Sort-Object FullName|Select-Object -ExpandProperty FullName)
        if(($libs -join ',') -cne (($Allowed|Sort-Object) -join ',') -or
            @($zip.Entries|Where-Object FullName -Match '\.(apk|dex\.zip|exe)$|^assets/(concord|singbox|xray|libbox)').Count){throw 'Unexpected payload'}
    }finally{$zip.Dispose()}
    [ordered]@{file=[IO.Path]::GetFileName($Path);package=$Name;code=$Code;sha256=(Get-FileHash $Path).Hash;
        bytes=(Get-Item $Path).Length;signer=$cert;native=$libs}
}
$abiList=@('arm64-v8a','armeabi-v7a','x86_64')
$records=@(foreach($abi in $abiList+@('universal')){
    $libs=@(foreach($item in $abiList){if($item -eq $abi -or $abi -eq 'universal'){"lib/$item/libbridge.so";"lib/$item/libmihomo.so"}})
    Read-SignedPackage "$main\OneClash-$version-android-$abi.apk" $hostId 2000000 $libs
}
for($i=0;$i -lt 3;$i++){
    Read-SignedPackage $apks[$i] $pluginId ($i+1) @('lib/arm64-v8a/libxray.so','lib/x86_64/libxray.so')
})
if(@($records|ForEach-Object {$_.signer}|Sort-Object -Unique).Count -ne 1){throw 'Signers differ'}
$report=[ordered]@{channel='development';packages=$records;emulator='not run';vpn='not run';device='not run'}
$report|ConvertTo-Json -Depth 6|Set-Content "$out\android.json" -Encoding utf8NoBOM
'PASS four host and three Xray build identities, signer and payload checks'
if(!$Serial -and !$Disposable){return}
if(!$Serial -or !$Disposable){throw 'Specify both -Serial and -Disposable for a clean development emulator.'}
function Invoke-Device {
    $lines=@(& $Adb -s $Serial @args)
    if($LASTEXITCODE){throw 'Android transport failed'}
    ($lines -join [Environment]::NewLine).Trim()
}
function Test-Present([string]$Name){
    (Invoke-Device shell pm list packages $Name) -split '\r?\n' -ccontains "package:$Name"
}
function Install-DevPackage([string]$Path,[string]$Name,[int]$Code){
    if((Invoke-Device install -r $Path) -notmatch '(?m)^Success\s*$'){throw 'APK installation failed'}
    $installed=Invoke-Device shell dumpsys package $Name
    if($installed -notmatch "\bversionCode=$Code\b"){throw 'Installed version does not match'}
}
function Read-HostHash {
    $path=Invoke-Device shell pm path $hostId
    if($path -cnotmatch '^package:(/data/app/[a-zA-Z0-9._~=/+-]+/base\.apk)$'){throw 'Invalid application path'}
    (Invoke-Device shell sha256sum $Matches[1]).Split(' ')[0]
}
if((Invoke-Device shell getprop ro.kernel.qemu) -ne '1' -or
    (Invoke-Device shell getprop ro.product.cpu.abi) -notin @('x86_64','arm64-v8a')){throw 'Expected a compatible emulator'}
if((Test-Present $hostId) -or (Test-Present $pluginId)){throw 'Do not overwrite existing user data. Use a clean snapshot.'}
$hostFile="$main\OneClash-$version-android-universal.apk"
$hash=(Get-FileHash $hostFile).Hash
$hostOwned=$false;$pluginOwned=$false
try{
    Install-DevPackage $hostFile $hostId 2000000
    $hostOwned=$true
    foreach($i in 0,1,2){
        Install-DevPackage $apks[$i] $pluginId ($i+1)
        $pluginOwned=$true
        if((Read-HostHash) -ne $hash){throw 'Host APK changed'}
    }
    if((Invoke-Device uninstall $pluginId) -ne 'Success' -or (Test-Present $pluginId)){throw 'Removal failed'}
    $pluginOwned=$false
    Install-DevPackage $apks[1] $pluginId 2
    $pluginOwned=$true
    if((Read-HostHash) -ne $hash){throw 'Host APK changed on reinstall'}
    $report.emulator='adb install 1 -> 2 -> 3, uninstall and 2 reinstalled, host checksum unchanged'
    $report|ConvertTo-Json -Depth 6|Set-Content "$out\android.json" -Encoding utf8NoBOM
    Write-Output $report.emulator
}finally{
    if($pluginOwned -and (Test-Present $pluginId)){Invoke-Device uninstall $pluginId}
    if($hostOwned -and (Test-Present $hostId) -and (Read-HostHash) -eq $hash){Invoke-Device uninstall $hostId}
}
