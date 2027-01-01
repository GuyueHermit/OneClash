#requires -Version 7.2
# Run one independently trusted x64 OneClash installer in self-test mode.
# No normal installation, SCM registration, user profile or network changes.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Setup,
    [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{64}$')][string]$ExpectedSha256,
    [Parameter(Mandatory)][string]$Output
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
. "$PSScriptRoot\BuildScratch.ps1"
if(!$IsWindows -or [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne 'X64'){
    'Use an x64 Windows lab with a local NTFS volume.';exit 2
}
. "$PSScriptRoot\Setup\Footprint.ps1"
$Output=Confirm-PlainPath $Output
if((Test-Path -LiteralPath $Output) -or ![IO.Directory]::Exists([IO.Path]::GetDirectoryName($Output))){throw 'Select a fresh report path.'}
$stage=New-OneClashBuildStage
try{
    $observation=Invoke-OneClashSetupCheck $Setup $ExpectedSha256 $stage
    Write-OneClashLabReport $Output $observation
    Get-Content -LiteralPath $Output
    exit $observation.code
}finally{Remove-OneClashBuildStage $stage}
