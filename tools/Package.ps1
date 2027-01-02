#requires -Version 7.2
[CmdletBinding()]
param([switch]$SourceArchive,[switch]$Arm64,[switch]$LegacyWindows,[switch]$CheckSourceList)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$project = Split-Path -Parent $PSScriptRoot
$version = ([xml](Get-Content -LiteralPath (Join-Path $project 'src\OneClash.csproj') -Raw)).Project.PropertyGroup.Version
$output = Join-Path $project "artifacts\$version"
$files = @("OneClash-$version-win-x64-setup.exe")
if ($Arm64) { $files += "OneClash-$version-win-arm64-setup.exe" }
if ($LegacyWindows) {
    $files += "OneClash-$version-win-x64-compat.zip"
    if ($Arm64) { $files += "OneClash-$version-win-arm64-compat.zip" }
}
if ($SourceArchive -or $CheckSourceList) {
    $name = "OneClash-$version-source.zip"
    $archive = Join-Path $output $name
    $temp = $archive + '.' + [Guid]::NewGuid().ToString('N') + '.part'
    $entries = @('README.md','THIRD-PARTY.md','.gitattributes','.gitignore','global.json','assets/Sketches.xml','assets/mark.png','assets/mark_idle.png','assets/mark_linking.png','assets/OneClash.ico','assets/Idle.ico','assets/Linking.ico','assets/morning.png','assets/night.png','assets/masters/Breeze.png','assets/mascot.png')
    $entries += 'assets/fonts/KNMaiyuan-Regular.ttf','assets/fonts/OFL-Fredoka.txt','assets/fonts/OFL-Maiyuan.txt','assets/fonts/latin.ttf'
    $entries += 'assets/masters/OneClash.png','assets/masters/Idle.png','assets/masters/Linking.png'
    if (Test-Path -LiteralPath (Join-Path $project 'assets\art')) {
        foreach ($file in (Get-ChildItem -LiteralPath (Join-Path $project 'assets\art') -File -Filter '*.png')) {
            $entries += 'assets/art/' + $file.Name
        }
    }
    $entries += 'vendor/geodata.json','vendor/update-key.txt','tests/OneVPN.example.yaml','tools/OneClash-Check.cmd','docs/windows-startup.md','tests/mobile/Loopback.cs','tests/mobile/UiScenario.json'
    $entries += 'vendor/mihomo.json','tests/fixtures/previous.json'
    foreach($extra in '.github/workflows/windows-release-check.yml'){
        if(Test-Path -LiteralPath (Join-Path $project $extra)){$entries+=$extra}
    }
    foreach ($folder in @('src','tests','tools','vendor','android','docs')) {
        if (!(Test-Path -LiteralPath (Join-Path $project $folder))) { continue }
        foreach ($file in (Get-ChildItem -LiteralPath (Join-Path $project $folder) -File -Recurse)) {
            $entry = [IO.Path]::GetRelativePath($project,$file.FullName).Replace('\','/')
            if ($entry -match '/(bin|obj)/') { continue }
            if ($entry -match '^(android|tests/mobile)/.+\.(c|java|xml|aidl)$' -or
                $entry -match '^tests/fixtures/onevpn/(recommended\.yaml|full\.yaml|reference\.py|README\.md)$' -or
                $entry -match '^docs/mihomo-lab/[-a-z0-9.]+\.(json|jsonl|md)$' -or
                $entry -match '^docs/mihomo-lab/installed-(android|switch|history)/((before|factory|a|b|restart-b|back-a|builtin|resumed|after|frozen|component|result)\.json|events\.jsonl)$' -or
                $entry -match '^android/vpn/(main\.go|go\.(mod|sum))$' -or
                $entry -match '^tests/peer/main\.go$' -or
                $entry -match '^docs/ui/(before|after|study)/[a-z0-9-]+\.png$' -or
                $entry -match '^docs/[^/]+\.md$' -or
                $entry -match '^docs/(desktop|phone|tablet|nodes|tray|status)\.png$' -or
                $entry -match '^(src|tests|tools)/.+(\.cs|\.csproj|\.xaml|\.ps1|\.manifest|\.props|\.nsi|\.lock\.json)$' -or
                $entry -match '^vendor/(LICENSE|NOTICES)-[^/]+\.txt$') { $entries += $entry }
        }
    }
    # A Git checkout must match the explicit source list. An unpacked source
    # archive can be rebuilt without Git, using the same allowlist above.
    $paths=[Collections.Generic.SortedSet[string]]::new([StringComparer]::Ordinal)
    foreach($relative in $entries){[void]$paths.Add($relative)}
    if(Test-Path -LiteralPath (Join-Path $project '.git')){
        [string[]]$tracked=git -C $project -c core.quotepath=false ls-files --cached
        if($LASTEXITCODE -or !$paths.SetEquals($tracked)){
            $delta=Compare-Object -ReferenceObject $tracked -DifferenceObject @($paths) -CaseSensitive |
                Select-Object -First 3 -ExpandProperty InputObject
            throw "The source allowlist differs from the Git index. Check missing or untracked inputs: $($delta -join ', ')"
        }
    }
    foreach($relative in $paths){
        if($relative -cnotmatch '^[a-zA-Z0-9_./+-]+$' -or $relative.StartsWith('/') -or $relative.Split('/') -contains '..'){
            throw 'Unexpected source archive path.'
        }
        for($item=Join-Path $project $relative;$item -and $item -ne $project;$item=[IO.Path]::GetDirectoryName($item)){
            if([IO.File]::GetAttributes($item) -band [IO.FileAttributes]::ReparsePoint){throw 'Refusing linked source input.'}
        }
    }
    if($CheckSourceList){
        "Verified $($paths.Count) source paths before packaging."
        return
    }
    # Fix the entry order, time and file mode. Re-open the completed ZIP and
    # compare every member against the local file before replacing a good copy.
    $created=$false
    try{
        $zip=[IO.Compression.ZipFile]::Open($temp,[IO.Compression.ZipArchiveMode]::Create)
        $created=$true
        try{
            foreach($relative in $paths){
                $entry=$zip.CreateEntry("OneClash/$relative",[IO.Compression.CompressionLevel]::Optimal)
                $entry.LastWriteTime=[DateTimeOffset]::new(2000,1,1,0,0,0,[TimeSpan]::Zero)
                $entry.ExternalAttributes=0
                $inputFile=[IO.File]::OpenRead((Join-Path $project $relative))
                try{
                    $dest=$entry.Open()
                    try{$inputFile.CopyTo($dest)}finally{$dest.Dispose()}
                }finally{$inputFile.Dispose()}
            }
        }finally{$zip.Dispose()}
        $zip=[IO.Compression.ZipFile]::OpenRead($temp)
        try{
            if($zip.Entries.Count -ne $paths.Count){throw 'Source archive member count changed.'}
            $i=0
            foreach($relative in $paths){
                $entry=$zip.Entries[$i++]
                $file=Get-Item -LiteralPath (Join-Path $project $relative) -Force
                if($entry.FullName -cne "OneClash/$relative" -or $entry.Length -ne $file.Length){
                    throw "Source archive mismatch for $relative"
                }
                $stream=$entry.Open()
                try{$digest=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream))}
                finally{$stream.Dispose()}
                if($digest -cne (Get-FileHash -LiteralPath $file.FullName).Hash){throw "Source archive data changed for $relative"}
            }
        }finally{$zip.Dispose()}
        [IO.File]::Move($temp,$archive,$true)
        $created=$false
        "Verified $($paths.Count) source files against local SHA-256 digests."
    }finally{if($created -and [IO.File]::Exists($temp)){[IO.File]::Delete($temp)}}
    $files += $name
    $pin=Get-Content "$project\vendor\mihomo.json" -Raw|ConvertFrom-Json
    $coreSource = "mihomo-$($pin.Tag)-source.zip"
    $upstream=Join-Path $project "artifacts\$coreSource"
    if((Get-FileHash -LiteralPath $upstream).Hash -ne $pin.SourceSha256){
        throw 'Unexpected upstream source archive.'
    }
    [IO.File]::Copy($upstream,(Join-Path $output $coreSource),$true)
    $files += $coreSource
}
$hashes = foreach ($entry in $files) {
    $digest = (Get-FileHash -LiteralPath (Join-Path $output $entry) -Algorithm SHA256).Hash.ToLowerInvariant()
    "$digest  $entry"
}
$hashes | Set-Content -LiteralPath (Join-Path $output 'SHA256SUMS.txt') -Encoding ascii
$hashes
