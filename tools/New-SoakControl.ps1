#requires -Version 7.2
# Export a disposable v1.3.6 control with the same numbered traffic schedule.
# The application, native bridge and Mihomo build remain at the pinned commit.
[CmdletBinding()]
param([ValidateSet('Windows','Android','All')][string]$ReuseToolchain)
$ErrorActionPreference='Stop'
$project=Split-Path -Parent $PSScriptRoot
. "$PSScriptRoot\BuildScratch.ps1"
$commit='ec873f7d20bbde8be757826a515ec4aecd7a498f'
if((git -C $project rev-parse 'v1.3.6^{commit}') -cne $commit){throw 'The local v1.3.6 tag is missing or differs.'}
$work=New-OneClashBuildStage
function Read-SoakSource([string]$Path){
    [IO.File]::ReadAllText($Path).Replace("`r`n","`n")
}
function Set-SoakFile([string]$Path,[string]$Content){
    [IO.File]::WriteAllText($Path,$Content,[Text.UTF8Encoding]::new($false))
}
# Optional copies, never links. Read only the named archives and verify
# against the immutable 1.3.6 scripts. The builders verify again on use.
function Copy-SoakAsset([string]$Name,[string]$Script,[string]$Algorithm='SHA256'){
    $from=$project
    foreach($part in $Name.Split('\')){
        $from=Join-Path $from $part
        if(!(Test-Path -LiteralPath $from)){return}
        if((Get-Item -LiteralPath $from -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){
            throw "Unexpected link at $from"
        }
    }
    $hash=(Get-FileHash -LiteralPath $from -Algorithm $Algorithm).Hash
    $source=Read-SoakSource "$work\tools\$Script"
    if(!$source.Contains("'$hash'",[StringComparison]::OrdinalIgnoreCase)){throw "Wrong control asset: $Name"}
    $target=Join-Path $work $Name
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
    [IO.File]::Copy($from,$target)
}
try{
    $zip=Join-Path $work 'original.zip'
    git -C $project archive --format=zip --output=$zip $commit
    if($LASTEXITCODE){throw 'Unable to export v1.3.6.'}
    [IO.Compression.ZipFile]::ExtractToDirectory($zip,$work)
    Remove-Item -LiteralPath $zip
    if($ReuseToolchain){
        Copy-SoakAsset '.cache\mihomo\go.zip' 'Build-Mihomo.ps1'
        if($ReuseToolchain -in 'All','Windows'){
            Copy-SoakAsset '.cache\sdk.zip' 'Build.ps1' 'SHA512'
            Copy-SoakAsset '.cache\nsis-3.13.zip' 'Setup\Compile.ps1'
        }
        if($ReuseToolchain -in 'All','Android'){
            foreach($name in 'platform','build-tools','ndk'){
                Copy-SoakAsset ".cache\android\$name.zip" 'Build-Android.ps1' 'SHA1'
            }
            Copy-SoakAsset '.cache\android\jdk.zip' 'Build-Android.ps1'
            Copy-SoakAsset '.cache\android\snakeyaml-2.7.jar' 'Build-Android.ps1'
        }
    }
    $base="$work\tests"
    $now="$project\tests"
    $program=Read-SoakSource "$base\Program.cs"
    $marker='            if(args is ["--geo"])'
    if(!$program.Contains($marker)){throw 'Missing desktop entry point.'}
    $entry='            if(args is ["--soak",var seconds]){Soak(vault,int.Parse(seconds)).GetAwaiter().GetResult();return 0;}'
    $entry+=[char]10+'            if(args is ["--health-pin"]){HealthPin(vault).GetAwaiter().GetResult();return 0;}'
    Set-SoakFile "$base\Program.cs" $program.Replace($marker,$entry+[char]10+$marker)
    # Only the candidate knows how to refuse an old TUN helper. Keep the
    # actual endpoint checks intact when running on 1.3.6 itself.
    $health=Read-SoakSource "$now\HealthPin.cs"
    $start=$health.IndexOf('            // A legacy core')
    $stop=$health.IndexOf('            var vault=')
    if($start -lt 0 -or $stop -le $start){throw 'Unexpected legacy application checks.'}
    $health=$health.Remove($start,$stop-$start).Replace(',legacyAccepted=0','')
    $start=$health.IndexOf('        Console.WriteLine($"legacy automatic pins')
    $stop=$health.IndexOf('        Expect(unsafeRoutes==0,')
    if($start -lt 0 -or $stop -le $start){throw 'Unexpected legacy result checks.'}
    Set-SoakFile "$base\HealthPin.cs" $health.Remove($start,$stop-$start)
    Copy-Item -LiteralPath "$now\LocalServer.cs" -Destination "$base\LocalServer.cs"
    $route=Read-SoakSource "$now\RouteWindow.cs"
    $route=$route.Substring(0,$route.IndexOf('    static async Task CheckRouteWindow('))+'}'
    Set-SoakFile "$base\RouteWindow.cs" $route
    $soak=Read-SoakSource "$now\Soak.cs"
    $soak=$soak.Replace('var ledger=app.Usage.Read(DateTimeOffset.Now,true).Total;','').Replace('down,up,ledger,peak','down,up,peak')
    Set-SoakFile "$base\Soak.cs" $soak

    $base="$base\mobile"
    $now="$now\mobile"
    foreach($file in 'Loopback.cs','Fixture.java','AndroidManifest.xml'){
        Copy-Item -LiteralPath "$now\$file" -Destination "$base\$file"
    }
    $java=Read-SoakSource "$base\MobileChecks.java"
    $marker='            if(app.failed)throw new IllegalStateException();'
    if(!$java.Contains($marker)){throw 'Missing mobile entry point.'}
    $entry='            int seconds=getIntent().getIntExtra("soak",0); if(seconds>0){new MobileSoak(new MobileRegression(this,app)).run(seconds);return;}'
    Set-SoakFile "$base\MobileChecks.java" $java.Replace($marker,$marker+[char]10+$entry)
    $helpers=Read-SoakSource "$now\MobileRegression.java"
    $java=$helpers.Substring(0,$helpers.IndexOf('    int[] counts()'))
    $java=$java.Replace('Tunnel.connect(app,app.ticket())','new Intent(app,Tunnel.class).setAction(Tunnel.START)')
    $java+=$helpers.Substring($helpers.IndexOf('    static Object field')).Split('    static long measureOldApi',[StringSplitOptions]::None)[0]+'}'
    Set-SoakFile "$base\MobileRegression.java" $java
    $soak=Read-SoakSource "$now\MobileSoak.java"
    $soak=$soak.Replace('return app.usage.read(java.time.LocalDate.now(),true).total.down;','return 0;').Replace('.put("ledger",total()-ledgerStart)','')
    Set-SoakFile "$base\MobileSoak.java" $soak

    $build=Read-SoakSource "$work\tools\Build-Android.ps1"
    $marker='if($EmulatorCheck){$sources+="$project\tests\mobile\MobileChecks.java"}'
    if(!$build.Contains($marker)){throw 'Missing mobile build hook.'}
    $extra='if($EmulatorCheck){$sources+=@("MobileChecks","MobileRegression","MobileSoak")|ForEach-Object {"$project\tests\mobile\$_.java"}}'
    Set-SoakFile "$work\tools\Build-Android.ps1" $build.Replace($marker,$extra)
    $runner=Read-SoakSource "$PSScriptRoot\Test-Android.ps1"
    $marker='$project=Split-Path -Parent $PSScriptRoot'
    $limit='if(!$SoakSeconds -or $Regression -or $PrepareProtection){throw "Control only supports -SoakSeconds."}'
    Set-SoakFile "$work\tools\Test-Android.ps1" $runner.Replace($marker,$limit+[char]10+$marker)
    $work
}catch{
    Remove-OneClashBuildStage $work
    throw
}
