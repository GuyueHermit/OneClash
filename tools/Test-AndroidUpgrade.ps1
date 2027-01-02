#requires -Version 7.2
# Exercise a pinned legacy updater offline. Only the temporary test
# package is installed or removed. The operator controls both real installs.
[CmdletBinding(DefaultParameterSetName='Device')]
param(
    [Parameter(Mandatory)][string]$BaselineApk,
    [Parameter(Mandatory,ParameterSetName='Device')][ValidatePattern('^emulator-\d+$')][string]$Serial,
    [Parameter(Mandatory,ParameterSetName='Build')][switch]$BuildOnly,
    [string]$Adb='adb.exe',
    [ValidateRange(1024,65535)][int]$AdbPort=5037
)
$ErrorActionPreference='Stop'
$project=Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'BuildScratch.ps1')
$ca=Join-Path $project '.cache\android'
$java=Join-Path (Get-ChildItem "$ca\jdk" -Directory|Select-Object -First 1).FullName 'bin'
$bt=Join-Path $ca 'sdk\build-tools\android-16'
$android=Join-Path $ca 'sdk\platforms\android-36\android.jar'
$keys=Get-OneClashDevelopmentKeys
$sources=Join-Path $project 'tests\mobile\upgrade'
$version=([xml](Get-Content -LiteralPath "$project\src\OneClash.csproj" -Raw)).Project.PropertyGroup.Version
$publish=Join-Path $project "artifacts\$version\publish"
$name="OneClash-$version-android-x86_64.apk"
$baseline=Get-Item -LiteralPath $BaselineApk -Force
if($baseline.PSIsContainer -or $baseline.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Expected an original APK file'}
# Pin both the source of the code and the installed base package.
$pin=(Get-FileHash -LiteralPath $baseline.FullName).Hash.ToLowerInvariant()
if($pin -cnotin @('52da0df57e833b09e48d340e2d8545b298fc58d5deb42a0d9eebb749b16fb90b',
                  '48ae5f6a0b777e758939b171c006a8ad7c83ba5c9d306333d50230a176fab819',
                  'a23c8e4937ab0354aa0df452e532cefde562b5da1047fce3291f56fe11d4325c',
                  'fd52368b7eaedf84f0d9277664e90e335ad69af68ea45881263cf2172ba2a776',
                  'f5420cd382b9cef3e2ae985577c4a473e52d9887147d0915c33d27092e2a8d8d',
                  'f46065f7bcc7e7584e84c00c89ee62515395982fb6f69d7951f818361782e70b',
                  'c769d78c76fef66061c97dbb905ad75f0b441d990ee537f4e7bdf5c70cf1a790',
                  '686b5173026d4362145df92bc81184fcceaf6400a926b7af1280eb1f876c7988',
                  '6492c1fb7f47799beceb1c382fcbd520eb0f383d17c7a465edc0104f9f7a6e1f',
                  '286a3d4e3308f24ed759e59d798e0ae4ad09be4e5a0729c622ba2e2973e22b1d',
                  '466ee8eecd055c91856a0fe94c284fd7cb6a50fd266c1674c03177877002a7fa',
                  '76009a86455c4e1ec11678c22e8a5c84d5bfbac9bb95b6855241138689cdaa45',
                  '20d72996c507acfad4cbdc0ed5912ceb49e58ecad5f28d7ac2f720f3845ef4aa',
                  'f26c35bce718ebce768adc2684e787925222bbf4b4b7e2be3c06d0cf086e29dc',
                  'fa02c688c2d08d70e34ac39d95c15e6f18b2741e51996816d02864842ad964b1',
                  'dca019282e1715b990131101491bb44ab3f84b1f8fcf1554617678b3f91508e1')){
    throw 'Use an original supported x86_64 or universal APK through v2.0.2.'
}
& "$PSScriptRoot\Measure-Release.ps1" -Directory $publish | Out-Null
$expected=Get-Item -LiteralPath "$publish\$name"
$digest=(Get-FileHash -LiteralPath $expected.FullName).Hash.ToLowerInvariant()
foreach($apk in $baseline.FullName,$expected.FullName){
    $proof=& "$java\java.exe" -jar "$bt\lib\apksigner.jar" verify --print-certs $apk
    if($LASTEXITCODE -or !($proof -cmatch 'certificate SHA-256 digest: 9b61162d659a3110f9039d02af8b30d345ee44719f9aad26b66bee0b5d928f5f$')){
        throw 'APK does not use the original publishing identity.'
    }
}
function Invoke-FeedDevice {
    & $Adb -P $AdbPort -s $Serial @args
    if($LASTEXITCODE){throw 'Emulator command failed.'}
}
function Confirm-FeedDevice {
    if((Invoke-FeedDevice shell getprop ro.kernel.qemu).Trim() -ne '1' -or
       (Invoke-FeedDevice shell getprop ro.hardware).Trim() -ne 'ranchu' -or
       (Invoke-FeedDevice shell getprop ro.product.cpu.abi).Trim() -ne 'x86_64' -or
       (Invoke-FeedDevice shell getprop ro.build.version.sdk).Trim() -ne '36'){
        throw 'Only use a disposable API 36 x86_64 AOSP emulator.'
    }
}
function Get-FeedPackageHash {
    $paths=@(Invoke-FeedDevice shell pm path app.oneclash.feedcheck)
    if($paths.Count -ne 1 -or $paths[0] -cnotmatch '^package:(/data/app/[a-zA-Z0-9~=_-]+/app\.oneclash\.feedcheck-[a-zA-Z0-9~=_-]+/base\.apk)$'){
        throw 'Unexpected test installation path.'
    }
    $path=$Matches[1]
    (Invoke-FeedDevice shell sha256sum $path).Split(' ')[0].ToLowerInvariant()
}
if(!$BuildOnly){
    Confirm-FeedDevice
    $packages=@(Invoke-FeedDevice shell pm list packages -3)
    if($packages -cnotcontains 'package:app.oneclash' -or $packages -ccontains 'package:app.oneclash.feedcheck'){
        throw 'Install the baseline first. Do not replace an existing test package.'
    }
}
$work=New-OneClashBuildStage
$installed=$false
try{
    & "$bt\aapt2.exe" link -I $android --manifest "$sources\AndroidManifest.xml" -o "$work\unsigned.apk"
    if($LASTEXITCODE){throw 'Manifest failed.'}
    & "$java\javac.exe" -encoding UTF-8 -source 8 -target 8 -Xlint:-options -bootclasspath "$android;$bt\core-lambda-stubs.jar" -d $work "$sources\FeedCheck.java"
    if($LASTEXITCODE){throw 'Test compilation failed.'}
    & "$java\java.exe" -cp "$bt\lib\d8.jar" com.android.tools.r8.D8 --min-api 28 --lib $android --output $work "$work\app\oneclash\FeedCheck.class"
    if($LASTEXITCODE){throw 'Test DEX build failed.'}
    [IO.File]::WriteAllText("$work\baseline.sha256",$pin)
    [IO.File]::WriteAllText("$work\expected.txt",$name)
    $z=[IO.Compression.ZipFile]::OpenRead($baseline.FullName)
    try{
        if(@($z.Entries|Where-Object FullName -Match '^classes\d*\.dex$').Count -ne 1){throw 'Unexpected original DEX layout.'}
        [IO.Compression.ZipFileExtensions]::ExtractToFile($z.GetEntry('classes.dex'),"$work\classes2.dex")
    }finally{$z.Dispose()}
    if((Get-FileHash -LiteralPath $baseline.FullName).Hash -ine $pin){throw 'Baseline changed.'}
    $entries=[ordered]@{
        'classes.dex'="$work\classes.dex"
        'classes2.dex'="$work\classes2.dex"
        'assets/baseline.sha256'="$work\baseline.sha256"
        'assets/expected.txt'="$work\expected.txt"
        'assets/OneClash-update.json'="$publish\OneClash-update.json"
        'assets/package.bin'=$expected.FullName
    }
    $z=[IO.Compression.ZipFile]::Open("$work\unsigned.apk",[IO.Compression.ZipArchiveMode]::Update)
    try{
        foreach($entry in $entries.GetEnumerator()){
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($z,$entry.Value,$entry.Key,[IO.Compression.CompressionLevel]::NoCompression)
        }
    }finally{$z.Dispose()}
    & "$bt\zipalign.exe" -f 4 "$work\unsigned.apk" "$work\aligned.apk"
    if($LASTEXITCODE){throw 'Alignment failed.'}
    $env:OC_APKSIGN=[Convert]::ToBase64String([Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes("$keys\android-password.dpapi"),$null,'CurrentUser'))
    try{
        & "$java\java.exe" -jar "$bt\lib\apksigner.jar" sign --ks "$keys\OneClash.p12" --ks-key-alias oneclash --ks-pass env:OC_APKSIGN --key-pass env:OC_APKSIGN --v4-signing-enabled false --out "$work\check.apk" "$work\aligned.apk"
        if($LASTEXITCODE){throw 'Development test signing failed.'}
    }finally{$env:OC_APKSIGN=$null}
    $ours=(Get-FileHash -LiteralPath "$work\check.apk").Hash.ToLowerInvariant()
    if($BuildOnly){'Built offline updater probe. No device checks were executed.';return}
    Confirm-FeedDevice
    if(@(Invoke-FeedDevice shell pm list packages) -ccontains 'package:app.oneclash.feedcheck'){throw 'Test package is already installed.'}
    Invoke-FeedDevice install -t "$work\check.apk"
    $installed=$true
    if((Get-FeedPackageHash) -cne $ours){throw 'Wrong test package.'}
    $id=[guid]::NewGuid().ToString('N')
    Invoke-FeedDevice shell am start -n app.oneclash.feedcheck/app.oneclash.FeedCheck --es id $id
    $until=[DateTime]::UtcNow.AddSeconds(45)
    do{
        Start-Sleep -Milliseconds 400
        $log=@(Invoke-FeedDevice logcat -d -s OneClashFeedQA:I)
        if($log -cmatch "$id FAILED"){$log|Select-Object -Last 10;throw 'Old update checks failed.'}
        $marker="$id PASS $name $($expected.Length) $digest"
        if($log|Select-String -SimpleMatch $marker){$marker;return}
    }while([DateTime]::UtcNow -lt $until)
    throw 'No result from the old update code.'
}finally{
    try{
        if($installed){
            Confirm-FeedDevice
            if((Get-FeedPackageHash) -cne $ours){throw 'Refusing to remove a different package.'}
            Invoke-FeedDevice uninstall app.oneclash.feedcheck
        }
    }finally{Remove-OneClashBuildStage -Path $work}
}
