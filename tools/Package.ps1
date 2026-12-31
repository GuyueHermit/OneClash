#requires -Version 7.2
[CmdletBinding()]
param([switch]$SourceArchive,[switch]$Arm64,[switch]$LegacyWindows)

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
if ($SourceArchive) {
    $name = "OneClash-$version-source.zip"
    $archive = Join-Path $output $name
    $temp = $archive + '.' + [Guid]::NewGuid().ToString('N') + '.part'
    $entries = @('README.md','THIRD-PARTY.md','.gitignore','global.json','assets/Sketches.xml','assets/mark.png','assets/mark_idle.png','assets/mark_linking.png','assets/OneClash.ico','assets/Idle.ico','assets/Linking.ico','assets/morning.png','assets/night.png','assets/masters/Breeze.png','assets/mascot.png')
    $entries += 'assets/fonts/OFL-Rounded.txt','assets/fonts/OFL-Nunito.txt','assets/fonts/KNMaiyuan-Regular.ttf','assets/fonts/OFL-Fredoka.txt','assets/fonts/OFL-Maiyuan.txt','assets/fonts/latin.ttf','assets/fonts/title.ttf','assets/fonts/controls.ttf','assets/fonts/labels.txt','assets/fonts/brand.ttf','tools/Subset-Fonts.py'
    $entries += 'assets/masters/OneClash.png','assets/masters/Idle.png','assets/masters/Linking.png'
    $entries += 'vendor/geodata.json','vendor/update-key.txt','tests/OneVPN.example.yaml','tests/mihomo/udp_test.go','tools/OneClash-Check.cmd','docs/windows-startup.md','tests/mobile/Loopback.cs','tests/mobile/UiScenario.json'
    $entries += 'vendor/engines.json','vendor/android-plugins.json'
    foreach ($folder in @('src','tests','tools','vendor','android','docs')) {
        if (!(Test-Path -LiteralPath (Join-Path $project $folder))) { continue }
        foreach ($file in (Get-ChildItem -LiteralPath (Join-Path $project $folder) -File -Recurse)) {
            $entry = [IO.Path]::GetRelativePath($project,$file.FullName).Replace('\','/')
            if ($entry -match '/(bin|obj)/') { continue }
            if ($entry -match '^(android|tests/mobile)/.+\.(c|java|xml|aidl)$' -or
                $entry -match '^(tools|tests)/mihomo/[^/]+\.go$' -or
                $entry -match '^docs/ui/(before|after|study)/[a-z0-9-]+\.png$' -or
                $entry -match '^docs/[^/]+\.md$' -or
                $entry -match '^docs/engine-api/v1/(README\.md|manifest\.schema\.json|adapter\.go|engine\.go|Build-Example\.ps1)$' -or
                $entry -match '^docs/engine-validation/(android|desktop|profiles|packages|frozen)\.json$' -or
                $entry -match '^docs/(desktop|phone|tablet|nodes|tray|status)\.png$' -or
                $entry -match '^(src|tests|tools)/.+(\.cs|\.csproj|\.xaml|\.ps1|\.manifest|\.props|\.nsi|\.lock\.json)$' -or
                $entry -match '^vendor/(LICENSE|NOTICES)-[^/]+\.txt$') { $entries += $entry }
        }
    }
    $zip = [IO.Compression.ZipFile]::Open($temp,[IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($entry in ($entries | Sort-Object -Unique)) {
            $file = Join-Path $project $entry
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$file,"OneClash/$entry",[IO.Compression.CompressionLevel]::Optimal) | Out-Null
        }
    } finally { $zip.Dispose() }
    [IO.File]::Move($temp,$archive,$true)
    $files += $name
    $coreSource = 'mihomo-v1.19.36-source.zip'
    $upstream=Join-Path $project "artifacts\$coreSource"
    if((Get-FileHash -LiteralPath $upstream).Hash -ne 'fad45cd58fb5f1633daada332d7441a2f8235f7ae0183261ca80acadd2297f1c'){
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
