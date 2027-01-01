#requires -Version 7.2
[CmdletBinding()]
param(
    [switch]$BootstrapSdk,
    [switch]$Test,
    [switch]$FastCheck,
    [switch]$PrepareFastCheck,
    [switch]$Offline,
    [switch]$FullCheck,
    [switch]$Screens,
    [switch]$Arm64,
    [switch]$LegacyWindows,
    [switch]$SourceArchive
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if($PrepareFastCheck -and ($Offline -or $FastCheck)){throw 'PrepareFastCheck populates the cache for a separate FastCheck run.'}
if(($FastCheck -or $PrepareFastCheck) -and ($Test -or $FullCheck -or $Screens -or $Arm64 -or $LegacyWindows -or $SourceArchive)){
    throw 'FastCheck builds the x64 worker and runs the x64 test driver. Use Test or FullCheck to build installers.'
}
if($Offline -and !$FastCheck){throw 'Offline mode is supported for FastCheck.'}
if (-not $IsWindows -or ![Environment]::Is64BitOperatingSystem) {
    throw 'OneClash requires 64-bit Windows.'
}
$project = Split-Path -Parent $PSScriptRoot
$cache = Join-Path $project '.cache'
$version = ([xml](Get-Content -LiteralPath (Join-Path $project 'src\OneClash.csproj') -Raw)).Project.PropertyGroup.Version
$output = Join-Path $project "artifacts\$version"
$report = Join-Path $output 'verification.txt'
$sdk = Join-Path $cache 'dotnet'
$variables = @('DOTNET_CLI_HOME','DOTNET_CLI_TELEMETRY_OPTOUT','DOTNET_NOLOGO','NUGET_PACKAGES','DOTNET_ROOT','PATH')
$prior = @{}
foreach ($key in $variables) { $prior[$key] = [Environment]::GetEnvironmentVariable($key) }

function Get-VerifiedAsset([string]$Uri,[string]$File,[string]$Digest,[string]$Algorithm='SHA256') {
    $download = ![IO.File]::Exists($File)
    $item = if ($download) { "$File.part" } else { $File }
    if ($download -and $Offline) { Write-Output 'Required SDK archive is missing.';exit 2 }
    if ($download) {
        & curl.exe --fail --location --silent --show-error --retry 3 --proto '=https' --proto-redir '=https' --output $item $Uri
        if ($LASTEXITCODE -ne 0) { throw "Download failed for $Uri" }
    }
    if ((Get-FileHash -LiteralPath $item -Algorithm $Algorithm).Hash -ne $Digest) {
        throw "Unexpected $Algorithm for $item"
    }
    if ($download) { [IO.File]::Move($item, $File) }
}
function Invoke-OneClashDotNet([string[]]$Arguments) {
    & dotnet.exe @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($Arguments[0]) failed, exit $LASTEXITCODE" }
}
function Invoke-OneClashTests([string[]]$Options) {
    $exe = Join-Path $project 'tests\bin\Release\net10.0-windows\OneClash.Tests.exe'
    $results = & $exe @Options 2>&1
    $status = $LASTEXITCODE
    $results | Tee-Object -FilePath $report -Append
    if ($status -eq 2) { Write-Output 'Test evidence is incomplete.';exit 2 }
    if ($status -ne 0) { throw "Tests failed, exit $status" }
}
. (Join-Path $PSScriptRoot 'BuildScratch.ps1')
. (Join-Path $PSScriptRoot 'WindowsPackages.ps1')
. (Join-Path $PSScriptRoot 'Setup\Compile.ps1')
. (Join-Path $PSScriptRoot 'Setup\Test.ps1')

$stage=$null
Push-Location -LiteralPath $project
try {
    foreach ($dir in @($cache, $output)) { [IO.Directory]::CreateDirectory($dir) | Out-Null }
    $env:DOTNET_CLI_HOME = Join-Path $cache 'cli'
    $env:NUGET_PACKAGES = Join-Path $cache 'nuget'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_NOLOGO = '1'
    $localSdk = Join-Path $sdk 'dotnet.exe'
    if ($BootstrapSdk -and !(Test-Path -LiteralPath $localSdk)) {
        $zip = Join-Path $cache 'sdk.zip'
        Get-VerifiedAsset 'https://builds.dotnet.microsoft.com/dotnet/Sdk/10.0.405/dotnet-sdk-10.0.405-win-x64.zip' $zip '0F6F74B00A3A610520F722AE54EF00FDD5039DF797EAE23F42ED705A0D7D156759CA4AEDBF888F5039D60D75E9A547E330E03E3F73A567A06C519FB09237C282' 'SHA512'
        [IO.Compression.ZipFile]::ExtractToDirectory($zip, $sdk)
    }
    if (Test-Path -LiteralPath $localSdk) {
        $env:DOTNET_ROOT = $sdk
        $env:PATH = "$sdk;$env:PATH"
    }
    if (!(Get-Command dotnet.exe -ErrorAction SilentlyContinue) -or !(dotnet.exe --list-sdks | Select-String '^10\.0\.4\d\d ')) {
        throw 'Use -BootstrapSdk or install the .NET 10.0.405 SDK for Windows x64.'
    }
    & (Join-Path $PSScriptRoot 'Test-MihomoScope.ps1')
    if($LASTEXITCODE -ne 0){throw 'Mihomo production scope failed'}
    if($SourceArchive -or $FastCheck){
        & (Join-Path $PSScriptRoot 'Package.ps1') -CheckSourceList
    }
    & (Join-Path $PSScriptRoot 'GeoData.ps1') -PackWindows -Offline:$Offline
    if($LASTEXITCODE -eq 2){exit 2}
    & (Join-Path $PSScriptRoot 'Build-Mihomo.ps1') -Target win-x64 -BootstrapSdk:$BootstrapSdk -Check:($FastCheck -or $FullCheck -or $Test) -Offline:$Offline
    if($LASTEXITCODE -eq 2){exit 2}
    if($PrepareFastCheck){
        Invoke-OneClashDotNet @('restore','tests','--locked-mode','-p:NuGetAudit=false')
        Invoke-OneClashDotNet @('restore','tools/TunnelHost','-r','win-x64','--locked-mode','-p:NuGetAudit=false')
        return
    }
    if ($FastCheck -or $Test -or $FullCheck -or $Screens) {
        . (Join-Path $PSScriptRoot 'MihomoIdentity.ps1')
        $inputs=Get-OneClashEvidenceSource $project
        $buildArgs=@('-c','Release','-p:RestoreLockedMode=true')
        if($Offline){
            if(!(Test-Path -LiteralPath $env:NUGET_PACKAGES)){'No local NuGet package cache.';exit 2}
            $buildArgs+=@('--source',$env:NUGET_PACKAGES,'-p:NuGetAudit=false')
        }
        # The worker compiles a smaller source set and must never depend on the WPF client.
        Invoke-OneClashDotNet (@('build','tools/TunnelHost','-r','win-x64',"-p:Version=$version")+$buildArgs)
        Invoke-OneClashDotNet (@('build','tests')+$buildArgs)
        Write-OneClashEvidenceBinding $project $inputs
        if($FastCheck){
            Set-Content -LiteralPath $report -Encoding utf8 -Value 'Mihomo x64 · local regression · no installed network takeover'
            Invoke-OneClashTests @('--fast')
            Invoke-OneClashTests @('--profile-contracts')
            Invoke-OneClashTests @('--evidence-self-test')
            return
        }
        if ($Test -or $FullCheck) {
            Set-Content -LiteralPath $report -Encoding utf8 -Value @(
                "OneClash x64 · $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss zzz') · SDK $(dotnet.exe --version)"
                'Real Mihomo with loopback upstreams. WinINet read-only. Simulated proxy writes.'
                'TUN tests use real named pipes and a loopback adapter substitute. No SCM installation, elevation, routes or DNS changes.'
                'Startup command and migration checks run without changing the registry.'
            )
            Invoke-OneClashTests @()
            if ($FullCheck) {
                & (Join-Path $project 'tests\NrptModel.ps1') | Tee-Object -FilePath $report -Append
                & (Join-Path $project 'tests\DnsEvidence.ps1') | Tee-Object -FilePath $report -Append
                Invoke-OneClashTests @('--overlap')
                Invoke-OneClashTests @('--ui','--load')
                Invoke-OneClashTests @('--upstream')
            } else { Invoke-OneClashTests @('--ui') }
        }
        if ($Screens) {
            & (Join-Path $project 'tests\bin\Release\net10.0-windows\OneClash.Tests.exe') --render
            if ($LASTEXITCODE -ne 0) { throw 'Screenshot generation failed.' }
        }
    }
    $stage=New-OneClashBuildStage
    Initialize-OneClashWizard
    Publish-OneClash 'win-x64'
    if ($Arm64) {
        & (Join-Path $PSScriptRoot 'Build-Mihomo.ps1') -Target win-arm64 -BootstrapSdk:$BootstrapSdk
        Publish-OneClash 'win-arm64'
    }
    & (Join-Path $PSScriptRoot 'Package.ps1') -SourceArchive:$SourceArchive -Arm64:$Arm64 -LegacyWindows:$LegacyWindows
} finally {
    Pop-Location
    foreach ($key in $variables) { [Environment]::SetEnvironmentVariable($key, $prior[$key]) }
    if($stage){Remove-OneClashBuildStage $stage}
}
