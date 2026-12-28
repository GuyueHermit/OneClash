#requires -Version 7.2
[CmdletBinding()]
param(
    [switch]$BootstrapSdk,
    [switch]$Test,
    [switch]$FullCheck,
    [switch]$Screens,
    [switch]$Standalone,
    [switch]$Arm64,
    [switch]$SourceArchive
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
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
    if ($status -ne 0) { throw "Tests failed, exit $status" }
}
function Publish-OneClash([bool]$Portable) {
    $target = if ($Portable) { 'self-contained' } else { 'win-x64' }
    $folder = Join-Path $output $target
    $options = @('publish','src','-c','Release','-r','win-x64','--self-contained',$Portable.ToString().ToLowerInvariant(),
        '-p:PublishSingleFile=true','-p:DebugType=none','-p:RestoreLockedMode=true','-o',$folder)
    if ($Portable) { $options += @('-p:IncludeNativeLibrariesForSelfExtract=true','-p:EnableCompressionInSingleFile=true') }
    Invoke-OneClashDotNet $options
    $file = Join-Path $folder 'OneClash.exe'
    $process = Start-Process -FilePath $file -WorkingDirectory $folder -ArgumentList '--check-engine' -Wait -PassThru -WindowStyle Hidden
    if ($process.ExitCode -ne 0) { throw "Self-check failed for $file. Exit $($process.ExitCode)" }
    $message = "PASS $target/OneClash.exe --check-engine ($((Get-Item -LiteralPath $file).Length) bytes)"
    if ($Test -or $FullCheck) { Add-Content -LiteralPath $report -Encoding utf8 -Value $message }
    $message
}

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
    Get-VerifiedAsset 'https://github.com/MetaCubeX/mihomo/releases/download/v1.19.36/mihomo-windows-amd64-v1-v1.19.36.zip' (Join-Path $project 'vendor\mihomo.zip') 'A8D1ED596CF647BCC6075A4B277C75B5A11335E4C8D894EFC3D663C412F99DA1'
    if ($Test -or $FullCheck -or $Screens) {
        Invoke-OneClashDotNet @('build','tests','-c','Release','-p:RestoreLockedMode=true')
        if ($Test -or $FullCheck) {
            Set-Content -LiteralPath $report -Encoding utf8 -Value @(
                "OneClash x64 · $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss zzz') · SDK $(dotnet.exe --version)"
                'Real Mihomo with loopback upstreams. WinINet read-only. Simulated proxy writes.'
                'TUN tests use real named pipes and a loopback adapter substitute. No SCM installation, elevation, routes or DNS changes.'
                'Startup command and migration checks run without changing the registry.'
            )
            Invoke-OneClashTests @()
            if ($FullCheck) {
                Invoke-OneClashTests @('--ui','--load')
                Invoke-OneClashTests @('--upstream')
            } else { Invoke-OneClashTests @('--ui') }
        }
        if ($Screens) {
            & (Join-Path $project 'tests\bin\Release\net10.0-windows\OneClash.Tests.exe') --render
            if ($LASTEXITCODE -ne 0) { throw 'Screenshot generation failed.' }
        }
    }
    Publish-OneClash $false
    if ($Standalone) { Publish-OneClash $true }
    if ($Arm64) {
        Get-VerifiedAsset 'https://github.com/MetaCubeX/mihomo/releases/download/v1.19.36/mihomo-windows-arm64-v1.19.36.zip' (Join-Path $project 'vendor\mihomo-arm64.zip') '814bfafc43d5d5ddc51b7cf9d8c97f8a083a84b8ba9aab1a002d6ca4a69a96ed'
        $arm = Join-Path $output 'win-arm64'
        Invoke-OneClashDotNet @('publish','src','-c','Release','-r','win-arm64','--self-contained','true',
            '-p:PublishSingleFile=true','-p:DebugType=none','-p:RestoreLockedMode=true','-p:IncludeNativeLibrariesForSelfExtract=true',
            '-p:EnableCompressionInSingleFile=true','-o',$arm)
        $stream = [IO.File]::OpenRead((Join-Path $arm 'OneClash.exe'))
        try {
            $reader = [IO.BinaryReader]::new($stream)
            $stream.Position = 60
            $stream.Position = $reader.ReadUInt32()
            if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne 0xaa64) { throw 'Wrong ARM64 PE header' }
        } finally { $stream.Dispose() }
        if ($Test -or $FullCheck) { Add-Content -LiteralPath $report -Value 'PASS Windows ARM64 cross-publish and PE architecture check (not executed on ARM hardware)' }
    }
    & (Join-Path $PSScriptRoot 'Package.ps1') -SourceArchive:$SourceArchive -Standalone:$Standalone -Arm64:$Arm64
} finally {
    Pop-Location
    foreach ($key in $variables) { [Environment]::SetEnvironmentVariable($key, $prior[$key]) }
}
