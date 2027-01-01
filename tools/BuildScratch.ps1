#requires -Version 7.2
# A build owns one fresh directory. Never clean a shared SDK or a previous build here.
function New-OneClashBuildStage {
    $parent=Join-Path (Split-Path -Parent $PSScriptRoot) '.cache'
    [void][IO.Directory]::CreateDirectory($parent)
    if((Get-Item -LiteralPath $parent -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){
        throw 'The build cache must be a local directory, not a link.'
    }
    $path=Join-Path $parent ('stage-'+[Guid]::NewGuid().ToString('N'))
    (New-Item -ItemType Directory -Path $path -ErrorAction Stop).FullName
}

function Remove-OneClashBuildStage([Parameter(Mandatory)][string]$Path){
    $parent=Join-Path (Split-Path -Parent $PSScriptRoot) '.cache'
    $full=(Resolve-Path -LiteralPath $Path -ErrorAction Stop).ProviderPath
    if($full -cne $Path -or [IO.Path]::GetDirectoryName($full) -cne $parent -or
        [IO.Path]::GetFileName($full) -cnotmatch '^stage-[0-9a-f]{32}$'){
        throw 'Unexpected build stage path.'
    }
    foreach($dir in $parent,$full){
        $item=Get-Item -LiteralPath $dir -Force -ErrorAction Stop
        if(!$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)){
            throw 'Refusing to clean a linked build directory.'
        }
    }
    if(Get-ChildItem -LiteralPath $full -Recurse -Force -Attributes ReparsePoint -ErrorAction Stop | Select-Object -First 1){
        throw 'Unexpected link in build stage.'
    }
    Remove-Item -LiteralPath $full -Recurse -Force -ErrorAction Stop
}

function Get-OneClashDevelopmentKeys {
    if($env:ONECLASH_DEV_KEYS){
        if(![IO.Path]::IsPathFullyQualified($env:ONECLASH_DEV_KEYS)){throw 'Use an absolute test signing directory.'}
        return [IO.Path]::GetFullPath($env:ONECLASH_DEV_KEYS)
    }
    # Do not silently replace an existing developer's signing identity.
    $legacy=Join-Path (Split-Path -Parent $PSScriptRoot) '.cache\android'
    if((Test-Path -LiteralPath "$legacy\OneClash.p12") -or (Test-Path -LiteralPath "$legacy\android-password.dpapi")){
        return $legacy
    }
    Join-Path $env:LOCALAPPDATA 'OneClash-Development'
}
