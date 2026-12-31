#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Payload,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$Cache
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
. "$PSScriptRoot\BuildScratch.ps1"
$project=Split-Path -Parent $PSScriptRoot
$stage=New-OneClashBuildStage
$out=[IO.Directory]::CreateDirectory([IO.Path]::GetFullPath($OutputDirectory)).FullName
$original=@{}
function Get-BinaryHashes {
    $result=[ordered]@{}
    foreach($name in 'OneClash.exe','OneClash.dll','OneClash.TunnelHost.exe'){
        $result[$name]=(Get-FileHash -LiteralPath (Join-Path $Payload $name)).Hash
    }
    return $result
}
try {
    $frozen=Get-BinaryHashes
    $driver=[IO.Directory]::CreateDirectory("$stage\driver").FullName
    $bin="$project\tests\bin\Release\net10.0-windows"
    foreach($name in 'OneClash.Tests.exe','OneClash.Tests.dll','OneClash.Tests.runtimeconfig.json','OneClash.Tests.deps.json','OneVPN.example.yaml'){
        [IO.File]::Copy("$bin\$name","$driver\$name")
    }
    foreach($name in 'OneClash.dll','YamlDotNet.dll','System.ServiceProcess.ServiceController.dll'){
        [IO.File]::Copy("$Payload\$name","$driver\$name")
    }
    if(!$Cache){$Cache="$stage\archives"}
    & "$PSScriptRoot\Test-Engines.ps1" -DriverDirectory $driver -OutputDirectory $out -DesktopOnly -Cache $Cache
    $installs=@(& "$driver\OneClash.Tests.exe" --engine-install $Cache)
    if($LASTEXITCODE -or $installs[-1] -notmatch '^PASS [0-9]+ independent installation checks$'){throw 'Installation checks failed.'}
    $installs|Set-Content -LiteralPath "$out\installs.txt" -Encoding utf8NoBOM
    Write-Output $installs[-1]
    foreach($key in 'GOROOT','GOCACHE','GOPATH'){
        $original[$key]=[Environment]::GetEnvironmentVariable($key)
    }
    $env:GOROOT="$project\.cache\mihomo\go"
    $env:GOCACHE="$project\.cache\mihomo\go-cache"
    $env:GOPATH="$project\.cache\mihomo\go-path"
    $id=& "$project\docs\engine-api\v1\Build-Example.ps1" -OutputDirectory "$stage\example" -Go "$env:GOROOT\bin\go.exe"
    $result=@(& "$driver\OneClash.Tests.exe" --extension "$stage\example")
    if($LASTEXITCODE -or $result[-1] -notmatch '^PASS [0-9]+ extension checks$'){throw 'Post-build adapter exercise failed.'}
    $result|Set-Content -LiteralPath "$out\extension.txt" -Encoding utf8NoBOM
    $after=Get-BinaryHashes
    $digest=(Get-FileHash "$driver\OneClash.dll").Hash
    if($digest -ne $frozen['OneClash.dll'] -or ($after|ConvertTo-Json) -ne ($frozen|ConvertTo-Json)){
        throw 'Published files changed'
    }
    [ordered]@{platform='win-x64';extensionId=$id;before=$frozen;after=$after;loadedAssembly=$digest;
        scope='Test driver loads a copy of the published application DLL. SCM, elevation and installed UI not exercised.'} |
        ConvertTo-Json -Depth 4 | Set-Content -LiteralPath "$out\frozen.json" -Encoding utf8NoBOM
    Write-Output $result[-1]
}finally{
    foreach($key in $original.Keys){[Environment]::SetEnvironmentVariable($key,$original[$key])}
    Remove-OneClashBuildStage $stage
}
