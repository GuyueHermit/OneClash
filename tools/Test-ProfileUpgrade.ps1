#requires -Version 7.2
# Pass trusted, already-built roots in order, either a supported pair or the
# historical four-stage sequence. Only the test driver is compiled here.
[CmdletBinding()]
param([Parameter(Mandatory)][ValidateCount(2,4)][string[]]$Root,[string]$ReleaseManifest,[switch]$InstalledImages)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'BuildScratch.ps1')
$project=Split-Path -Parent $PSScriptRoot
if($Root.Count -eq 3){throw 'Supply two or four source roots.'}
$pair=$Root.Count -eq 2
if($ReleaseManifest){
    if(!$pair){throw 'Release verification requires an old/new pair.'}
    $ReleaseManifest=(Resolve-Path -LiteralPath $ReleaseManifest).ProviderPath
}
$dotnet=Join-Path $project '.cache\dotnet\dotnet.exe'
if(!(Test-Path -LiteralPath $dotnet)){$dotnet=(Get-Command dotnet.exe -CommandType Application|Select-Object -First 1).Source}
$inputDirs=foreach($item in $Root){
    if($InstalledImages){
        $image=(Resolve-Path -LiteralPath $item).ProviderPath
        $release=(Get-Item -LiteralPath "$image\OneClash.dll").VersionInfo.FileVersion
        if(!(Test-Path -LiteralPath "$image\OneClash.install") -or
            [IO.File]::ReadAllText("$image\OneClash.install")+'.0' -cne $release){
            throw 'An installed image and matching marker are required.'
        }
        $image
    }else{(Resolve-Path -LiteralPath (Join-Path $item 'tests\bin\Release\net10.0-windows')).ProviderPath}
}
$versions=foreach($dir in $inputDirs){
    $v=(Get-Item -LiteralPath "$dir\OneClash.dll").VersionInfo.FileVersion
    if($v -cnotmatch '^(\d+\.\d+\.\d+)\.0$'){throw 'Unexpected application file version.'}
    $Matches[1]
}
$sequence=$versions -join ','
if($sequence -cnotin '1.5.0,1.6.0','1.5.0,1.7.0','1.6.0,1.7.0',
    '1.5.0,1.7.1','1.6.0,1.7.1','1.7.0,1.7.1','1.3.6,1.3.7,1.4.0,1.5.0',
    '1.5.0,1.8.0','1.6.0,1.8.0','1.7.0,1.8.0','1.7.1,1.8.0',
    '1.5.0,1.8.1','1.6.0,1.8.1','1.7.0,1.8.1','1.7.1,1.8.1','1.8.0,1.8.1',
    '1.5.0,1.8.2','1.6.0,1.8.2','1.7.0,1.8.2','1.7.1,1.8.2','1.8.0,1.8.2','1.8.1,1.8.2',
    '1.5.0,2.0.0','1.6.0,2.0.0','1.7.0,2.0.0','1.7.1,2.0.0','1.8.0,2.0.0','1.8.1,2.0.0','1.8.2,2.0.0',
    '1.7.1,2.0.1','1.8.2,2.0.1','1.7.1,2.0.2','1.8.2,2.0.2','2.0.1,2.0.2','2.0.2,2.0.3','2.0.2,2.0.4','2.0.3,2.0.4','2.0.4,2.0.5'){
    throw "Unsupported upgrade sequence $sequence"
}
$server="#nullable enable`nusing System; using System.Threading; using System.Threading.Tasks; using System.Linq;`n"
$server+=(Get-Content -LiteralPath "$project\tests\LocalServer.cs" -Raw).Replace('internal sealed class LocalServer','public sealed class LocalServer')
Add-Type -TypeDefinition $server
$template=@'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0-windows</TargetFramework>
    <UseWPF>true</UseWPF>
    <PlatformTarget>x64</PlatformTarget>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <NuGetAudit>false</NuGetAudit>
  </PropertyGroup>
  <ItemGroup>
    <Reference Include="OneClash" HintPath="lib/OneClash.dll" />
    <Reference Include="YamlDotNet" HintPath="lib/YamlDotNet.dll" />
    <Reference Include="System.ServiceProcess.ServiceController" HintPath="lib/System.ServiceProcess.ServiceController.dll" />
  </ItemGroup>
</Project>
'@
$work=New-OneClashBuildStage
$servers=@()
Push-Location -LiteralPath $work
try{
    [IO.File]::WriteAllText("$work\probe.id",[IO.Path]::GetFileName($work))
    [IO.File]::WriteAllLines("$work\versions.txt",[string[]]$versions)
    for($i=0;$i -lt 3;$i++){$servers+=[OneClash.Tests.LocalServer]::new()}
    $expected=@()
    for($i=0;$i -lt $versions.Count;$i++){
        $version=$versions[$i]
        $source=$inputDirs[$i]
        $sub=Join-Path $work $version
        $null=New-Item -ItemType Directory -Path "$sub\lib"
        foreach($file in 'OneClash.dll','YamlDotNet.dll','System.ServiceProcess.ServiceController.dll'){
            Copy-Item -LiteralPath "$source\$file" -Destination "$sub\lib"
        }
        $hash=(Get-FileHash -LiteralPath "$source\OneClash.dll").Hash
        Copy-Item -LiteralPath "$PSScriptRoot\Upgrade\Probe.cs" -Destination $sub
        $proj="$sub\OneClash.Tests.csproj"
        [IO.File]::WriteAllText($proj,$template)
        $flags=if($i -eq $versions.Count-1){'FINAL'}elseif($pair -or $i -eq 2){'HAS_USAGE'}else{'PRE_USAGE'}
        $checkHost=$i -eq 0 -and $versions[-1] -in '2.0.0','2.0.1','2.0.2','2.0.3','2.0.4','2.0.5' -and $version -in '1.7.1','1.8.2','2.0.1','2.0.2','2.0.3','2.0.4'
        if($checkHost){$flags+='%3BLEGACY_HOST_CHECK'}
        if($pair){$flags+='%3BPAIR'}
        if([version]$version -ge [version]'1.7.0'){$flags+='%3BHAS_AUTO_PORT'}
        if([version]$version -ge [version]'1.8.0'){$flags+='%3BHAS_DNS_POLICY'}
        if([version]$version -ge [version]'2.0.0'){$flags+='%3BV2'}
        & $dotnet build $proj -c Release --nologo -v:q -p:UseSharedCompilation=false "-p:DefineConstants=$flags" "-p:RestoreSources=$sub\lib"
        if($LASTEXITCODE){throw "Driver compilation failed for $version"}
        $out="$sub\bin\Release\net10.0-windows"
        if((Get-FileHash -LiteralPath "$out\OneClash.dll").Hash -cne $hash){throw 'Wrong application DLL.'}
        "Testing $version $hash"
        if($checkHost){
            & $dotnet "$out\OneClash.Tests.dll" $version new-host
            if($LASTEXITCODE){throw 'Old service dispatch check failed.'}
        }
        & $dotnet "$out\OneClash.Tests.dll" $version $servers[0].Port $servers[1].Port $servers[2].Port
        if($LASTEXITCODE){throw "Cold start failed in $version"}
        $expected+="$version/chunk/1048576"
        if([version]$version -ge [version]'2.0.0'){$expected+="$version-active/paced-payload/chunk/1048576"}
        if(!$servers[0].Seen.IsEmpty -or !$servers[2].Seen.IsEmpty -or
            ($servers[1].Seen.ToArray() -join ',') -cne ($expected -join ',')){throw "Unexpected route in $version"}
    }
    "PASS upgrade with unmodified application DLLs, A=0 B=$($servers[1].Seen.Count) direct=0"
    if($ReleaseManifest){
        $old=$versions[0]
        & $dotnet "$work\$old\bin\Release\net10.0-windows\OneClash.Tests.dll" $old 'feed' $ReleaseManifest
        if($LASTEXITCODE){throw 'The original desktop updater rejected the feed.'}
    }
    if(!$pair){
        foreach($v in '1.3.6','1.5.0'){
            & $dotnet "$work\$v\bin\Release\net10.0-windows\OneClash.Tests.dll" $v $servers[0].Port $servers[1].Port $servers[2].Port upgrade
            if($LASTEXITCODE){throw "Direct upgrade failed in $v"}
            $expected+="upgrade-$v/chunk/1048576"
        }
        if(!$servers[0].Seen.IsEmpty -or !$servers[2].Seen.IsEmpty -or
            ($servers[1].Seen.ToArray() -join ',') -cne ($expected -join ',')){throw 'Direct upgrade route mismatch.'}
        "PASS 1.3.6 to 1.5.0 without intermediate versions, A=0 B=2 direct=0"
    }
    & $dotnet "$out\OneClash.Tests.dll" $version $servers[0].Port $servers[1].Port $servers[2].Port pipes
    if($LASTEXITCODE){throw 'Cross-version broker test failed.'}
    $expectedA=$versions|ForEach-Object {"pipe-$_-a/chunk/1048576"}
    $expected+=$versions|ForEach-Object {"pipe-$_-b/chunk/1048576"}
    if(!$servers[2].Seen.IsEmpty -or ($servers[0].Seen.ToArray() -join ',') -cne ($expectedA -join ',') -or
        ($servers[1].Seen.ToArray() -join ',') -cne ($expected -join ',')){throw 'Cross-version route mismatch.'}
    "PASS $($versions.Count) isolated broker versions, A=$($versions.Count) B=$($versions.Count) direct=0"
}finally{
    foreach($server in $servers){$server.Dispose()}
    Pop-Location
    Remove-OneClashBuildStage -Path $work
}
