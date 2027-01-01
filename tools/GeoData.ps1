#requires -Version 7.2
# Build inputs are immutable. "latest" must never change a published client's data.
[CmdletBinding()]
param([switch]$PackWindows,[switch]$Offline)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$vendor=Join-Path (Split-Path -Parent $PSScriptRoot) 'vendor'
$manifest=Get-Content -LiteralPath "$vendor\geodata.json" -Raw | ConvertFrom-Json -AsHashtable
$revision=$manifest.revision
if($revision -cnotmatch '^[a-f0-9]{40}$' -or $manifest.files.Count -ne 4){throw 'Invalid GEO manifest'}
$dir=Join-Path $vendor 'geodata'
[void][IO.Directory]::CreateDirectory($dir)
foreach($name in 'geoip.metadb','GeoIP.dat','GeoSite.dat','ASN.mmdb'){
    $expected=$manifest.files[$name]
    if($expected -cnotmatch '^[a-f0-9]{64}$'){throw "Invalid GEO digest for $name"}
    $dest=Join-Path $dir $name
    if([IO.File]::Exists($dest) -and (Get-FileHash -LiteralPath $dest).Hash -eq $expected){continue}
    if($Offline){"Offline GEO input missing or corrupted: $name";exit 2}
    $upstream=if($name -ceq 'ASN.mmdb'){'GeoLite2-ASN.mmdb'}else{$name.ToLowerInvariant()}
    $url="https://raw.githubusercontent.com/MetaCubeX/meta-rules-dat/$revision/$upstream"
    $part=$dest+'.'+[Guid]::NewGuid().ToString('N')+'.part'
    try{
        & curl.exe --fail --location --silent --show-error --retry 3 --proto '=https' --proto-redir '=https' --connect-timeout 20 --max-time 180 --output $part $url
        if($LASTEXITCODE -ne 0 -or (Get-FileHash -LiteralPath $part).Hash -ne $expected){throw "GEO data download or SHA-256 verification failed for $name"}
        [IO.File]::Move($part,$dest,$true)
    }finally{if([IO.File]::Exists($part)){[IO.File]::Delete($part)}}
}
if($PackWindows){
    # Precompress once so that the desktop and the isolated service embed
    # byte-identical seeds. Verify the uncompressed digest even when reusing one.
    function Test-OneClashSeed([string]$File,[string]$Digest){
        if(![IO.File]::Exists($File)){return $false}
        $source=[IO.File]::OpenRead($File)
        try{
            $reader=[IO.Compression.BrotliStream]::new($source,[IO.Compression.CompressionMode]::Decompress)
            try{return (Get-FileHash -InputStream $reader -Algorithm SHA256).Hash -eq $Digest}
            finally{$reader.Dispose()}
        }catch [IO.InvalidDataException], [InvalidOperationException]{return $false}
        finally{$source.Dispose()}
    }
    foreach($name in 'geoip.metadb','GeoIP.dat','GeoSite.dat','ASN.mmdb'){
        $raw=Join-Path $dir $name
        $packed=$raw+'.br'
        if(Test-OneClashSeed $packed $manifest.files[$name]){continue}
        $tmp=$packed+'.'+[Guid]::NewGuid().ToString('N')+'.part'
        try{
            $target=[IO.File]::Open($tmp,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
            try{
                $encoder=[IO.Compression.BrotliStream]::new($target,[IO.Compression.CompressionLevel]::SmallestSize)
                try{
                    $source=[IO.File]::OpenRead($raw)
                    try{$source.CopyTo($encoder)}finally{$source.Dispose()}
                }finally{$encoder.Dispose()}
            }finally{$target.Dispose()}
            if(!(Test-OneClashSeed $tmp $manifest.files[$name])){throw "Packed GEO verification failed for $name"}
            [IO.File]::Move($tmp,$packed,$true)
        }finally{if([IO.File]::Exists($tmp)){[IO.File]::Delete($tmp)}}
    }
}
Write-Host "GEO data verified · $($manifest.snapshot) · $revision"
