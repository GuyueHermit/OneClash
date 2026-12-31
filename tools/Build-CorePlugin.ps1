#requires -Version 7.2
[CmdletBinding()]
param(
    [ValidateSet('xray')][string]$Engine='xray',
    [ValidateSet('v26.12.31','v26.12.22')][string]$Tag='v26.12.31',
    [ValidateRange(1,2100000000)][int]$Code=2,
    [string]$InputRoot,
    [switch]$Unsigned
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'BuildScratch.ps1')
$project=Split-Path -Parent $PSScriptRoot
$ca="$project\.cache\android"
$bt="$ca\sdk\build-tools\android-16"
$platform="$ca\sdk\platforms\android-36"
$java=Join-Path (Get-ChildItem "$ca\jdk" -Directory|Select-Object -First 1).FullName 'bin'
$src="$project\android"
$variants=([IO.File]::ReadAllText("$project\vendor\android-plugins.json")|ConvertFrom-Json -AsHashtable)[$Engine][$Tag]
function Invoke-PluginTool([string]$Exe,[string[]]$Parameters){
    & $Exe @Parameters
    if($LASTEXITCODE){throw "Plugin build failed at $([IO.Path]::GetFileName($Exe))"}
}
$stage=New-OneClashBuildStage
try{
    $kind=if($Unsigned){'unsigned'}else{'dev'}
    $dest="$project\artifacts\plugins\$kind"
    foreach($path in @($dest,"$stage\java","$stage\classes","$stage\dex","$stage\assets")){
        [void][IO.Directory]::CreateDirectory($path)
    }
    $manifest=[IO.File]::ReadAllText("$src\plugins\AndroidManifest.xml")
    if(!$Unsigned){
        $manifest=$manifest.Replace('package="app.oneclash.core.xray"','package="app.oneclash.core.xray.dev"').Replace('name="app.oneclash"','name="app.oneclash.dev"').Replace('app.oneclash.permission.CORE','app.oneclash.dev.permission.CORE')
    }
    [IO.File]::WriteAllText("$stage\AndroidManifest.xml",$manifest)
    $meta=[ordered]@{id=$Engine;tag=$Tag;code=$Code;ipc=1;abis=[ordered]@{}}
    foreach($abi in $variants.Keys){
        $pin=$variants[$abi];$name=$pin.asset
        $file="$stage\$name"
        if($InputRoot){$file=Join-Path $InputRoot "$Engine-$Tag\$name"}
        else{Invoke-PluginTool 'curl.exe' @('-fLsS','--proto','=https','--proto-redir','=https','--retry','2','-o',$file,"https://github.com/XTLS/Xray-core/releases/download/$Tag/$name")}
        if((Get-FileHash -LiteralPath $file).Hash -ne $pin.archive){throw "Bad Xray archive for $abi"}
        $zip=[IO.Compression.ZipFile]::OpenRead($file)
        try{
            $bin="$stage\$abi.so"
            [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry('xray'),$bin)
            if((Get-FileHash -LiteralPath $bin).Hash -ne $pin.binary){throw 'Unexpected Android native file'}
            if(!(Test-Path -LiteralPath "$stage\assets\LICENSE")){
                [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry('LICENSE'),"$stage\assets\LICENSE")
            }
            $meta.abis[$abi]=$pin.binary
        }finally{$zip.Dispose()}
    }
    [IO.File]::WriteAllText("$stage\assets\plugin.json",($meta|ConvertTo-Json -Depth 5 -Compress))
    Invoke-PluginTool "$bt\aidl.exe" @("-p$platform\framework.aidl","-I$src\ipc","-o$stage\java","$src\ipc\app\oneclash\ipc\ICore.aidl")
    Invoke-PluginTool "$java\javac.exe" @('-encoding','UTF-8','-source','8','-target','8','-Xlint:-options','-bootclasspath',"$platform\android.jar;$bt\core-lambda-stubs.jar",'-d',"$stage\classes","$stage\java\app\oneclash\ipc\ICore.java","$src\plugins\src\app\oneclash\plugin\CoreService.java")
    Invoke-PluginTool "$java\jar.exe" @('cf',"$stage\plugin.jar",'-C',"$stage\classes",'.')
    Invoke-PluginTool "$java\java.exe" @('-cp',"$bt\lib\d8.jar",'com.android.tools.r8.D8','--release','--min-api','28','--lib',"$platform\android.jar",'--output',"$stage\dex","$stage\plugin.jar")
    Invoke-PluginTool "$bt\aapt2.exe" @('link','-I',"$platform\android.jar",'--manifest',"$stage\AndroidManifest.xml",'--version-code',"$Code",'--version-name',$Tag,'-A',"$stage\assets",'-o',"$stage\base.apk")
    $zip=[IO.Compression.ZipFile]::Open("$stage\base.apk",[IO.Compression.ZipArchiveMode]::Update)
    try{
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,"$stage\dex\classes.dex",'classes.dex')
        foreach($abi in $variants.Keys){
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,"$stage\$abi.so","lib/$abi/libxray.so")
        }
    }finally{$zip.Dispose()}
    Invoke-PluginTool "$bt\zipalign.exe" @('-P','16','-f','4',"$stage\base.apk","$stage\aligned.apk")
    $apk="$dest\OneClash-core-$Engine-$Tag-$Code-$kind.apk"
    if($Unsigned){[IO.File]::Copy("$stage\aligned.apk",$apk,$true)}
    else{
        $keys=Get-OneClashDevelopmentKeys
        $env:OC_APKSIGN=[Convert]::ToBase64String([Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes("$keys\android-password.dpapi"),$null,'CurrentUser'))
        Invoke-PluginTool "$java\java.exe" @('-jar',"$bt\lib\apksigner.jar",'sign','--ks',"$keys\OneClash.p12",'--ks-key-alias','oneclash','--ks-pass','env:OC_APKSIGN','--key-pass','env:OC_APKSIGN','--v4-signing-enabled','false','--out',$apk,"$stage\aligned.apk")
        Invoke-PluginTool "$java\java.exe" @('-jar',"$bt\lib\apksigner.jar",'verify','--print-certs',$apk)
    }
    Invoke-PluginTool "$bt\zipalign.exe" @('-c','-P','16','4',$apk)
    $archive=[IO.Compression.ZipFile]::OpenRead($apk)
    try{
        foreach($abi in $variants.Keys){
            $stream=$archive.GetEntry("lib/$abi/libxray.so").Open()
            try{if((Get-FileHash -InputStream $stream).Hash -ne $variants[$abi].binary){throw 'Plugin APK altered'}}finally{$stream.Dispose()}
        }
    }finally{$archive.Dispose()}
    "Xray $Tag $Code $kind $((Get-Item -LiteralPath $apk).Length) bytes $((Get-FileHash -LiteralPath $apk).Hash)"
}finally{
    $env:OC_APKSIGN=$null
    Remove-OneClashBuildStage $stage
}
