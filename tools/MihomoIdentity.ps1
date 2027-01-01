# A run can only claim the source tree that produced the host and driver.
# Binding is for test reproducibility. It is not a publisher signature.
function Get-OneClashEvidenceSource([string]$Project) {
    if(!(Test-Path -LiteralPath "$Project\.git") -or !(Get-Command git.exe -ErrorAction SilentlyContinue)){return $null}
    $commit=git -C $Project rev-parse --verify HEAD
    if($LASTEXITCODE -or $commit -cnotmatch '^[a-f0-9]{40}$'){throw 'Cannot identify test revision.'}
    [string[]]$paths=git -C $Project -c core.quotepath=false ls-files -co --exclude-standard -- src android tests tools vendor assets .github/workflows global.json
    if($LASTEXITCODE -or !$paths.Count){throw 'Cannot enumerate verification inputs.'}
    [Array]::Sort($paths,[StringComparer]::Ordinal)
    $sha=[Security.Cryptography.IncrementalHash]::CreateHash('SHA256')
    try{
        foreach($relative in $paths){
            if($relative -cmatch '^"|(^|/)\.\.(/|$)' -or [IO.Path]::IsPathRooted($relative)){throw 'Invalid verification path.'}
            $path=Join-Path $Project $relative
            if(!(Test-Path -LiteralPath $path -PathType Leaf)){continue}
            for($p=$path;$p -and $p -ne $Project;$p=[IO.Path]::GetDirectoryName($p)){
                if([IO.File]::GetAttributes($p) -band [IO.FileAttributes]::ReparsePoint){throw 'Linked input in verification tree'}
            }
            $sha.AppendData([Text.Encoding]::UTF8.GetBytes($relative+[char]0))
            $sha.AppendData([Convert]::FromHexString((Get-FileHash -LiteralPath $path).Hash))
        }
        return [ordered]@{commit=$commit;changes=[Convert]::ToHexString($sha.GetHashAndReset()).ToLowerInvariant()}
    }finally{$sha.Dispose()}
}
function Get-OneClashEvidenceBinding([string]$Project,$Source) {
    $output=Join-Path $Project 'tests\bin\Release\net10.0-windows'
    $files=[ordered]@{}
    foreach($name in 'OneClash.Tests.exe','OneClash.Tests.dll','OneClash.dll','OneClash.Tests.runtimeconfig.json','OneClash.Tests.deps.json','fixtures\previous.json'){
        $file=Join-Path $output $name
        if([IO.File]::GetAttributes($file) -band [IO.FileAttributes]::ReparsePoint){throw 'Linked verification binary.'}
        $files[$name]=(Get-FileHash -LiteralPath $file).Hash.ToLowerInvariant()
    }
    return ([ordered]@{source=$Source;files=$files}|ConvertTo-Json -Depth 4 -Compress)
}
function Write-OneClashEvidenceBinding([string]$Project,$Before) {
    if(!$Before){return}
    $source=Get-OneClashEvidenceSource $Project
    if(!$source -or $source.commit -cne $Before.commit -or $source.changes -cne $Before.changes){throw 'Sources changed during compilation. Rebuild before collecting evidence.'}
    $path=Join-Path $Project 'tests\bin\Release\net10.0-windows\binding.json'
    if((Test-Path -LiteralPath $path) -and ([IO.File]::GetAttributes($path) -band [IO.FileAttributes]::ReparsePoint)){throw 'Linked verification binding.'}
    [IO.File]::WriteAllText($path,(Get-OneClashEvidenceBinding $Project $source))
}
