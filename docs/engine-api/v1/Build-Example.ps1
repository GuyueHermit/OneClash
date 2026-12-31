#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$Go='go',
    [ValidateSet('x64','arm64')][string]$Arch='x64'
)
$ErrorActionPreference='Stop'
$out=[IO.Directory]::CreateDirectory([IO.Path]::GetFullPath($OutputDirectory)).FullName
if((Get-Item -LiteralPath $out -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Use a regular directory.'}
$id='ext.'+[Guid]::NewGuid().ToString('N')
$previous=@{}
try {
    foreach($name in 'GOOS','GOARCH','GOTOOLCHAIN','CGO_ENABLED','GOPROXY','GOFLAGS'){
        $previous[$name]=[Environment]::GetEnvironmentVariable($name)
    }
    $env:GOOS='windows';$env:GOTOOLCHAIN='local';$env:CGO_ENABLED='0';$env:GOPROXY='off';$env:GOFLAGS=''
    $env:GOARCH=if($Arch -eq 'x64'){'amd64'}else{'arm64'}
    foreach($version in 'v1.0.0','v1.0.1','v1.0.2'){
        $stage=[IO.Directory]::CreateDirectory((Join-Path $out "$id-$version")).FullName
        $file=Join-Path $out "$version.zip"
        if(Test-Path -LiteralPath $file){throw 'Use an empty output directory.'}
        foreach($name in 'engine','adapter'){
            $ld="-s -w -X main.version=$version"
            if($name -eq 'adapter'){$ld+=" -X main.id=$id";if($version -eq 'v1.0.2'){$ld+=' -X main.fault=order'}}
            & $Go build -trimpath -ldflags $ld -o "$stage\$name.exe" "$PSScriptRoot\$name.go"
            if($LASTEXITCODE){throw 'Example build failed'}
        }
        [ordered]@{Protocol=1;EngineId=$id;Version=$version;AdapterId="$id-rpc";AdapterVersion='v1.0.0';Arch=$Arch;
            Capability='loopback-http-v1';EngineSha256=(Get-FileHash "$stage\engine.exe").Hash.ToLowerInvariant();
            AdapterSha256=(Get-FileHash "$stage\adapter.exe").Hash.ToLowerInvariant()}|ConvertTo-Json|Set-Content -LiteralPath "$stage\manifest.json" -Encoding utf8NoBOM
        [IO.Compression.ZipFile]::CreateFromDirectory($stage,$file)
        foreach($name in 'engine.exe','adapter.exe','manifest.json'){[IO.File]::Delete((Join-Path $stage $name))}
        [IO.Directory]::Delete($stage,$false)
    }
    Write-Output $id
}finally{foreach($key in $previous.Keys){[Environment]::SetEnvironmentVariable($key,$previous[$key])}}
