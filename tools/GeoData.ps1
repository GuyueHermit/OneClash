#requires -Version 7.2
# Build inputs are immutable. "latest" must never change a published client's data.
[CmdletBinding()]
param()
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
    $upstream=if($name -ceq 'ASN.mmdb'){'GeoLite2-ASN.mmdb'}else{$name.ToLowerInvariant()}
    $url="https://raw.githubusercontent.com/MetaCubeX/meta-rules-dat/$revision/$upstream"
    $part=$dest+'.'+[Guid]::NewGuid().ToString('N')+'.part'
    try{
        & curl.exe --fail --location --silent --show-error --retry 3 --proto '=https' --proto-redir '=https' --connect-timeout 20 --max-time 180 --output $part $url
        if($LASTEXITCODE -ne 0 -or (Get-FileHash -LiteralPath $part).Hash -ne $expected){throw "GEO data download or SHA-256 verification failed for $name"}
        [IO.File]::Move($part,$dest,$true)
    }finally{if([IO.File]::Exists($part)){[IO.File]::Delete($part)}}
}
Write-Host "GEO data verified · $($manifest.snapshot) · $revision"
