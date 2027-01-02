#requires -Version 7.2
[CmdletBinding()]
param(
    [switch]$BootstrapSdk,
    [switch]$Release,
    [switch]$EmulatorCheck,
    [switch]$PreviousFactory,
    [switch]$Unsigned,
    [ValidateSet('arm64-v8a','armeabi-v7a','x86_64','universal')][string[]]$Abi=@('arm64-v8a','armeabi-v7a','x86_64','universal')
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$project=Split-Path -Parent $PSScriptRoot
$version=([xml](Get-Content -LiteralPath (Join-Path $project 'src\OneClash.csproj') -Raw)).Project.PropertyGroup.Version
$parts=$version.Split('.')
$code=1000000*[int]$parts[0]+1000*[int]$parts[1]+[int]$parts[2]
$root=Join-Path $project 'android'
$ca=Join-Path $project '.cache\android'
if($EmulatorCheck -and $Release){throw 'Emulator tests are development-only.'}
if($Unsigned -and ($Release -or $EmulatorCheck)){throw 'Unsigned packaging is for an offline identity check only.'}
$kind=if($Unsigned){'android-unsigned'}elseif($Release){'android'}elseif($EmulatorCheck){'android-tests'}else{'android-debug'}
$dest=Join-Path $project "artifacts\$version\$kind"
. (Join-Path $PSScriptRoot 'BuildScratch.ps1')
if($PreviousFactory -and (!$EmulatorCheck -or $Release -or $Unsigned -or $Abi.Count -ne 1 -or $Abi[0] -cne 'x86_64')){
    throw 'The historical host is restricted to a testOnly x86_64 sandbox.'
}
$lock=if($PreviousFactory){'tests\fixtures\previous.json'}else{'vendor\mihomo.json'}
$pin=Get-Content -LiteralPath "$project\$lock" -Raw | ConvertFrom-Json
if($pin.Tag -cnotmatch '^v[0-9]+\.[0-9]+\.[0-9]+$'){throw 'Invalid factory version.'}
$flavor='MetaCubeX 官方原版'
[void][IO.Directory]::CreateDirectory($ca)
# Compile both variants so an app theme can override Android night mode.
function Export-OneClashSketches([string]$Source,[string]$Build){
    $sheet=([xml][IO.File]::ReadAllText($Source)).sketches
    $letters=[IO.File]::ReadAllText((Join-Path (Split-Path -Parent $Source) 'fonts\labels.txt')) -replace '\s',''
    if($letters -cnotmatch '^[\u4e00-\u9fff]+$'){throw "Invalid controls alphabet"}
    $cases=[Collections.Generic.List[string]]::new()
    foreach($icon in $sheet.icon){
        $name=$icon.GetAttribute('name')
        if($name -cnotmatch '^[a-z][a-z0-9_]*$'){throw 'Bad drawing name'}
        $cases.Add("            case ""$name"": return dark ? R.drawable.ink_night_$name : R.drawable.ink_day_$name;")
        foreach($theme in 'day','night'){
            $colors=@{}
            foreach($ink in $sheet.color){$colors[$ink.GetAttribute('name')]=$ink.GetAttribute($theme)}
            $layers=foreach($p in $icon.p){
                $stroke=$p.GetAttribute('s')
                if(!$stroke){$stroke='ink'}
                $width=$p.GetAttribute('w')
                if(!$width){$width='1.65'}
                $fill=if($p.HasAttribute('f')){$colors[$p.GetAttribute('f')]}else{'#00000000'}
                $pen=$colors[$stroke]
                if(!$pen -or !$fill){throw "Unknown ink in $name"}
                '<path android:strokeLineCap="round" android:strokeLineJoin="round" android:fillColor="{0}" android:strokeColor="{1}" android:strokeWidth="{2}" android:pathData="{3}" />' -f $fill,$pen,$width,$p.GetAttribute('d')
            }
            $path=Join-Path $Build "res\drawable\ink_${theme}_$name.xml"
            $head='<vector xmlns:android="http://schemas.android.com/apk/res/android" android:width="24dp" android:height="24dp" android:viewportWidth="24" android:viewportHeight="24">'
            [IO.File]::WriteAllText($path,$head+($layers -join [char]10)+'</vector>')
        }
    }
    $tokens=foreach($tone in $sheet.interface.tone){
        $name=$tone.GetAttribute('name')
        $day=$tone.GetAttribute('day');$night=$tone.GetAttribute('night')
        if($name -cnotmatch '^[A-Z][A-Za-z]+$' -or $day -cnotmatch '^#[0-9A-F]{6}$' -or $night -cnotmatch '^#[0-9A-F]{6}$'){
            throw 'Bad theme value'
        }
        '            case "{0}": return dark ? 0xff{1} : 0xff{2};' -f $name,$night.Substring(1),$day.Substring(1)
    }
    $artCases=[Collections.Generic.List[string]]::new()
    $actions=foreach($glyph in $sheet.interface.action){
        $name=$glyph.GetAttribute('name')
        if($name -cnotmatch '^[a-z][a-z0-9_]*$'){throw 'Bad action name'}
        $art=$glyph.GetAttribute('art')
        if($art){
            if($art -cnotin $sheet.icon.name){throw "Missing $name sketch"}
            $artCases.Add(('            case "{0}": return get("{1}",dark);' -f $name,$art))
        }
        $width=$glyph.GetAttribute('w')
        if($width -cnotmatch '^[1-3](\.[0-9]+)?$'){throw "Bad nib for $name"}
        $pen='<path android:strokeLineCap="round" android:strokeLineJoin="round" android:fillColor="#00000000" android:strokeColor="#FF000000" android:strokeWidth="{1}" android:pathData="{0}" />' -f $glyph.GetAttribute('d'),$width
        [IO.File]::WriteAllText("$Build\res\drawable\action_$name.xml",$head+$pen+'</vector>')
        '            case "{0}": return R.drawable.action_{0};' -f $name
        if($name -ceq 'star'){
            [IO.File]::WriteAllText("$Build\res\drawable\action_starred.xml",$head+$pen.Replace('#00000000','#FF000000')+'</vector>')
            '            case "starred": return R.drawable.action_starred;'
        }
    }
    [void][IO.Directory]::CreateDirectory("$Build\java\app\oneclash")
    [IO.File]::WriteAllText("$Build\java\app\oneclash\Ink.java",@"
package app.oneclash;
final class Ink {
    // Avoid mixing a subset and the system fallback within one control.
    static boolean hasLabel(String text){
        if(text==null||text.isEmpty()||text.length()>10)return false;
        for(int i=0;i<text.length();i++)if("$letters".indexOf(text.charAt(i))<0)return false;
        return true;
    }
    static int tone(String name,boolean dark){
        switch(name){
$($tokens -join [char]10)
            default: throw new IllegalArgumentException(name);
        }
    }
    static int actionArt(String name,boolean dark){
        switch(name){
$($artCases -join [char]10)
            case "starred": return get("starred",dark);
            default: return 0;
        }
    }
    static int action(String name){
        switch(name){
$($actions -join [char]10)
            default: return 0;
        }
    }
    static int get(String name,boolean dark){
        switch(name){
$($cases -join [char]10)
            default: return 0;
        }
    }
}
"@)
}
function Invoke-AndroidTool([string]$Tool,[string[]]$Arguments) {
    & $Tool @Arguments
    if($LASTEXITCODE -ne 0){throw "Android build failed at $([IO.Path]::GetFileName($Tool)), exit $LASTEXITCODE"}
}
function Get-AndroidDependency([string]$url,[string]$target,[string]$digest){
    $hash=if($digest.Length -eq 40){'SHA1'}else{'SHA256'}
    $download=!(Test-Path -LiteralPath $target)
    $path=if($download){"$target.part"}else{$target}
    if($download){
        if($PreviousFactory){throw 'Preload verified Android tools and libraries before the historical replay.'}
        Invoke-AndroidTool 'curl.exe' @('-fLsS','--retry','3','--proto','=https','--proto-redir','=https','--output',$path,$url)
    }
    if((Get-FileHash -LiteralPath $path -Algorithm $hash).Hash -ne $digest){throw "Wrong checksum on $path"}
    if($download){[IO.File]::Move($path,$target)}
}
$dependencies=@(
    @('jdk','https://github.com/adoptium/temurin21-binaries/releases/download/jdk-21.0.13.1%2B2/OpenJDK21U-jdk_x64_windows_hotspot_21.0.13.1_2.zip','bbebea1469996b276683c9299c227b294f85c847039c82633218186a4ad4fbf2','jdk'),
    @('build-tools','https://dl.google.com/android/repository/build-tools_r36_windows.zip','f16ccffd34de8790dede813a6c7d8e2c11a27b50','sdk\build-tools'),
    @('platform','https://dl.google.com/android/repository/platform-36_r02.zip','2c1a80dd4d9f7d0e6dd336ec603d9b5c55a6f576','sdk\platforms'),
    @('ndk','https://dl.google.com/android/repository/android-ndk-r30-windows.zip','9bf167a1985fa7d4a036186b78f702eab9179408','ndk')
)
$variants=[ordered]@{
    'arm64-v8a' = 'aarch64-linux-android28'
    'armeabi-v7a' = 'armv7a-linux-androideabi28'
    'x86_64' = 'x86_64-linux-android28'
}
if($BootstrapSdk){
    foreach($dep in $dependencies){
        $archive=Join-Path $ca ($dep[0]+'.zip')
        Get-AndroidDependency $dep[1] $archive $dep[2]
        if(!(Test-Path -LiteralPath "$ca\$($dep[0]).ok")){
            [IO.Compression.ZipFile]::ExtractToDirectory($archive,(Join-Path $ca $dep[3]),$true)
            Set-Content -LiteralPath "$ca\$($dep[0]).ok" -Value $dep[2]
        }
    }
}
$bt=Join-Path $ca 'sdk\build-tools\android-16'
$android=Join-Path $ca 'sdk\platforms\android-36\android.jar'
$clang=Join-Path $ca 'ndk\android-ndk-r30\toolchains\llvm\prebuilt\windows-x86_64\bin\clang.exe'
if(!(Test-Path -LiteralPath $clang)){throw 'Run with -BootstrapSdk first.'}
$java=Join-Path (Get-ChildItem "$ca\jdk" -Directory|Select-Object -First 1).FullName 'bin'
$yaml=Join-Path $ca 'snakeyaml-2.7.jar'
Get-AndroidDependency 'https://repo.maven.apache.org/maven2/org/yaml/snakeyaml/2.7/snakeyaml-2.7.jar' $yaml '2E194EBA45A67DEE19A4E272F4A04B18DE8054E9F598B094382F6DAE0B0E4B5E'
if(!$Unsigned){
$keys=if($Release){Join-Path $env:LOCALAPPDATA 'OneClash-Publisher'}else{Get-OneClashDevelopmentKeys}
if(!$Release){[void][IO.Directory]::CreateDirectory($keys)}
$store=Join-Path $keys 'OneClash.p12'
$secret=Join-Path $keys 'android-password.dpapi'
if($Release -and (!(Test-Path -LiteralPath $store) -or !(Test-Path -LiteralPath $secret))){throw 'No release signing identity. Omit -Release for a development build.'}
if(!(Test-Path -LiteralPath $secret)){
    if(Test-Path -LiteralPath $store){throw 'Development keystore password is missing.'}
    [IO.File]::WriteAllBytes($secret,[Security.Cryptography.ProtectedData]::Protect([Security.Cryptography.RandomNumberGenerator]::GetBytes(36),$null,'CurrentUser'))
}
}
$build=New-OneClashBuildStage
try{
    foreach ($dir in @($dest,"$build\classes","$build\res\drawable-nodpi","$build\common","$build\dex")){
        [void][IO.Directory]::CreateDirectory($dir)
    }
    Copy-Item -Path "$root\res\*" -Destination "$build\res" -Recurse -Force
    Export-OneClashSketches "$project\assets\Sketches.xml" $build
    foreach($file in @('mark.png','mark_idle.png','mark_linking.png','morning.png','night.png')){Copy-Item -LiteralPath "$project\assets\$file" -Destination "$build\res\drawable-nodpi"}
    [void][IO.Directory]::CreateDirectory("$build\res\font")
    foreach($file in 'brand.ttf','title.ttf','controls.ttf'){
        Copy-Item -LiteralPath "$project\assets\fonts\$file" -Destination "$build\res\font"
    }
    foreach($file in 'OFL-Rounded.txt','OFL-Nunito.txt'){
        Copy-Item -LiteralPath "$project\assets\fonts\$file" -Destination "$build\common"
    }
    & (Join-Path $PSScriptRoot 'GeoData.ps1') -Offline:$PreviousFactory
    if($PreviousFactory -and $LASTEXITCODE -eq 2){throw 'Preload the verified GEO files before the historical replay.'}
    foreach($name in 'geoip.metadb','GeoIP.dat','GeoSite.dat','ASN.mmdb'){
        Copy-Item -LiteralPath "$project\vendor\geodata\$name" -Destination "$build\common"
    }
    Copy-Item -LiteralPath "$project\$lock" -Destination "$build\common\official.json"
    foreach($file in @('update-key.txt','LICENSE-mihomo.txt','LICENSE-gVisor.txt','NOTICES-AndroidVPN.txt','LICENSE-SnakeYAML.txt','NOTICES-geodata.txt','geodata.json')){
        Copy-Item -LiteralPath "$project\vendor\$file" -Destination "$build\common"
    }
    if($EmulatorCheck){
        Copy-Item -LiteralPath "$project\tests\OneVPN.example.yaml","$project\tests\mobile\UiScenario.json" -Destination "$build\common"
    }
    Invoke-AndroidTool "$bt\aapt2.exe" @('compile','--dir',"$build\res",'-o',"$build\res.zip")
    $manifest=if($EmulatorCheck){"$project\tests\mobile\Checks.xml"}else{"$root\AndroidManifest.xml"}
    if(!$Unsigned -and !$Release -and !$EmulatorCheck){
        $dev=[IO.File]::ReadAllText($manifest).Replace('android:name=".','android:name="app.oneclash.').Replace('package="app.oneclash"','package="app.oneclash.dev"')
        $dev=$dev.Replace('app.oneclash.kernel.','app.oneclash.dev.kernel.')
        $manifest="$build\AndroidManifest.xml";[IO.File]::WriteAllText($manifest,$dev)
    }
    # Android only executes software in platform-installed locations. These
    # three no-code, no-permission templates let the device install a verified
    # upstream ELF without involving another distributor or a signing service.
    $namespace=if($EmulatorCheck){'app.oneclash.sandbox'}elseif($Release -or $Unsigned){'app.oneclash'}else{'app.oneclash.dev'}
    foreach($slot in 'a','b','c'){
        $name="$namespace.kernel.$slot"
        $xml=[IO.File]::ReadAllText("$root\kernel\AndroidManifest.xml").Replace('app.oneclash.kernel.a',$name).Replace('OneClash A',('OneClash '+$slot.ToUpperInvariant()))
        [void][IO.Directory]::CreateDirectory("$build\kernel")
        [IO.File]::WriteAllText("$build\kernel\AndroidManifest.xml",$xml)
        Invoke-AndroidTool "$bt\aapt2.exe" @('link','-I',$android,'--manifest',"$build\kernel\AndroidManifest.xml",'-o',"$build\$slot.apk")
        $template=[IO.Compression.ZipFile]::OpenRead("$build\$slot.apk")
        try{[IO.Compression.ZipFileExtensions]::ExtractToFile($template.GetEntry('AndroidManifest.xml'),"$build\common\kernel-$slot.bin")}finally{$template.Dispose()}
    }
    Invoke-AndroidTool "$bt\aapt2.exe" @('link','-I',$android,'--manifest',$manifest,'--custom-package','app.oneclash','--java',"$build\java",
        '--version-code',"$code",'--version-name',$version,'--min-sdk-version','28','--target-sdk-version','36',
        '-A',"$build\common",'-o',"$build\base.apk","$build\res.zip")
    $generation=@"
package app.oneclash;
final class FactoryBuild {
    static final boolean EMULATOR_TEST=$([bool]$EmulatorCheck -eq $true ? 'true' : 'false');
    static $($EmulatorCheck ? 'volatile' : 'final') String TUN_STACK="gvisor";
    static void labTrust(org.json.JSONObject plan)throws Exception{$($EmulatorCheck ? 'MobileProfiles.bindTrust(plan);' : '')}
    static final String TAG="$($pin.Tag)", FLAVOR="$flavor";
}
"@
    [IO.File]::WriteAllText("$build\java\app\oneclash\FactoryBuild.java",$generation)
    $sources=@(Get-ChildItem -LiteralPath "$root\src","$build\java" -Recurse -File -Filter '*.java' | ForEach-Object FullName)
    if($EmulatorCheck){
        $sources+=@(Get-ChildItem -LiteralPath "$project\tests\mobile" -File -Filter '*.java' |
            Where-Object Name -ne 'Fixture.java' | ForEach-Object FullName)
    }
    Invoke-AndroidTool "$java\javac.exe" (@('-encoding','UTF-8','-source','8','-target','8','-Xlint:-options','-bootclasspath',"$android;$bt\core-lambda-stubs.jar",
        '-classpath',$yaml,'-d',"$build\classes")+$sources)
    Invoke-AndroidTool "$java\jar.exe" @('cf',"$build\app.jar",'-C',"$build\classes",'.')
    Invoke-AndroidTool "$java\java.exe" @('-cp',"$bt\lib\d8.jar",'com.android.tools.r8.D8','--release','--min-api','28','--lib',$android,
        '--output',"$build\dex","$build\app.jar",$yaml)
    foreach($target in $variants.Keys){
        if(($Abi -notcontains 'universal') -and ($Abi -notcontains $target)){continue}
        $data=$variants[$target]
        $lib=Join-Path $build "lib\$target"
        [void][IO.Directory]::CreateDirectory($lib)
        Invoke-AndroidTool $clang @("--target=$data",'-fPIC','-Oz','-shared','-Werror','-Wall','-Wl,-s,-z,max-page-size=16384,-z,relro,-z,now',
            '-o',"$lib\libbridge.so","$root\native\bridge.c")
        & "$PSScriptRoot\Build-Mihomo.ps1" -Target $target -BootstrapSdk:$BootstrapSdk -PreviousFactory:$PreviousFactory -Offline:$PreviousFactory
        Copy-Item -LiteralPath "$project\.cache\mihomo\core-$($pin.Tag)-$target" -Destination "$lib\libmihomo.so"
        & "$PSScriptRoot\Build-VpnAdapter.ps1" -Target $target -Output "$lib\libvpn.so"
    }
    if(!$Unsigned){
    $env:OC_APKSIGN=[Convert]::ToBase64String([Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($secret),$null,'CurrentUser'))
    if(!$Release -and !(Test-Path -LiteralPath $store)){
        Invoke-AndroidTool "$java\keytool.exe" @('-genkeypair','-alias','oneclash','-keyalg','RSA','-keysize','3072','-validity','10000',
            '-storetype','PKCS12','-keystore',$store,'-storepass:env','OC_APKSIGN','-keypass:env','OC_APKSIGN','-dname','CN=OneClash Local','-noprompt')
    }
    }
    $hostSigner=''
    foreach($arch in $Abi){
        $apk=Join-Path $dest "OneClash-$version-android-$arch.apk"
        $package=Join-Path $build "$arch.apk"
        $manifestData=[ordered]@{format=1;id='mihomo';version=$pin.Tag;build=$flavor;variants=[ordered]@{}}
        [IO.File]::Copy("$build\base.apk",$package)
        $z=[IO.Compression.ZipFile]::Open($package,[IO.Compression.ZipArchiveMode]::Update)
        try {
            foreach($dex in (Get-ChildItem -LiteralPath "$build\dex" -Filter '*.dex')){
                [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($z,$dex.FullName,$dex.Name,[IO.Compression.CompressionLevel]::SmallestSize)
            }
            foreach($target in $variants.Keys){
                if($arch -ne 'universal' -and $arch -ne $target){continue}
                $manifestData.variants[$target]=[ordered]@{}
                foreach($so in @('libmihomo.so','libbridge.so','libvpn.so')){
                    $manifestData.variants[$target][$so]=(Get-FileHash -LiteralPath "$build\lib\$target\$so").Hash.ToLowerInvariant()
                    [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($z,"$build\lib\$target\$so","lib/$target/$so",[IO.Compression.CompressionLevel]::SmallestSize)
                }
            }
            $metadata=$manifestData|ConvertTo-Json -Depth 6 -Compress
            $stream=$z.CreateEntry("assets/engine.json").Open()
            try{$stream.Write([Text.Encoding]::UTF8.GetBytes($metadata))}finally{$stream.Dispose()}
        }finally{$z.Dispose()}
        Invoke-AndroidTool "$bt\zipalign.exe" @('-P','16','-f','4',$package,"$build\$arch-aligned.apk")
        if($Unsigned){[IO.File]::Copy("$build\$arch-aligned.apk",$apk,$true)}
        else{
        Invoke-AndroidTool "$java\java.exe" @('-jar',"$bt\lib\apksigner.jar",'sign','--ks',$store,'--ks-key-alias','oneclash',
            '--ks-pass','env:OC_APKSIGN','--key-pass','env:OC_APKSIGN','--v4-signing-enabled','false','--out',$apk,"$build\$arch-aligned.apk")
        $proof=Invoke-AndroidTool "$java\java.exe" @('-jar',"$bt\lib\apksigner.jar",'verify','--verbose','--print-certs',$apk)
        $proof
        if(($proof -join [char]10) -cnotmatch 'Signer #1 certificate SHA-256 digest: ([a-f0-9]{64})' -or
            ($proof -match 'Signer #2')){throw 'Unexpected Android host signing identity.'}
        $cert=$Matches[1]
        if(($hostSigner -and $cert -cne $hostSigner) -or ($Release -and $cert -cne '9b61162d659a3110f9039d02af8b30d345ee44719f9aad26b66bee0b5d928f5f')){throw 'Unexpected Android signing identity.'}
        $hostSigner=$cert
        }
        Invoke-AndroidTool "$bt\zipalign.exe" @('-c','-P','16','4',$apk)
        $archive=[IO.Compression.ZipFile]::OpenRead($apk)
        try{
            $reader=[IO.StreamReader]::new($archive.GetEntry("assets/engine.json").Open())
            try{if($reader.ReadToEnd() -cne $metadata){throw 'Unexpected Android engine metadata'}}finally{$reader.Dispose()}
            foreach($target in $manifestData.variants.Keys){
                foreach($so in $manifestData.variants[$target].Keys){
                    $stream=$archive.GetEntry("lib/$target/$so").Open()
                    try{if((Get-FileHash -InputStream $stream).Hash -ne $manifestData.variants[$target][$so]){throw "Invalid engine binary $target/$so"}}
                    finally{$stream.Dispose()}
                }
            }
            $pins=(Get-Content "$project\vendor\geodata.json" -Raw|ConvertFrom-Json -AsHashtable).files
            foreach($entry in $pins.Keys){
                $stream=$archive.GetEntry("assets/$entry").Open()
                try{if((Get-FileHash -InputStream $stream).Hash -ne $pins[$entry]){throw "Invalid APK GEO asset $entry"}}
                finally{$stream.Dispose()}
            }
        }finally{$archive.Dispose()}
        "$arch verified · $((Get-Item -LiteralPath $apk).Length) bytes · $((Get-FileHash -LiteralPath $apk).Hash)"
    }
}
finally{
    $env:OC_APKSIGN=$null
    Remove-OneClashBuildStage $build
}
