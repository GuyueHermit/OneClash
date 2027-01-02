#requires -Version 7.2
# Compile a per-user setup. The only payload sources are clean publish trees.
function Initialize-OneClashWizard {
    $zip=Join-Path $cache 'nsis-3.13.zip'
    $digest='BA63DFFC4410EE89193E1CB5A41989991BD77C61068DA17E3156D136B7B0B3D8'
    if(!(Test-Path -LiteralPath $zip)){
        foreach($mirror in 'netix.dl','downloads','phoenixnap.dl','master.dl'){
            try{
                Get-VerifiedAsset "https://$mirror.sourceforge.net/project/nsis/NSIS%203/3.13/nsis-3.13.zip" $zip $digest
                break
            }catch{Write-Verbose "$mirror unavailable"}
        }
    }
    if(!(Test-Path -LiteralPath $zip) -or (Get-FileHash -LiteralPath $zip).Hash -ne $digest){
        throw 'Missing or unverified NSIS 3.13 distribution'
    }
    # Do not trust a stale extracted tool just because the archive is pinned.
    $toolDir=Join-Path $stage 'wizard'
    [IO.Compression.ZipFile]::ExtractToDirectory($zip,$toolDir)
    $script:wizard=Join-Path $toolDir 'nsis-3.13\makensis.exe'
    $script:wizardArt=Join-Path $stage 'setup-art'
    Invoke-OneClashDotNet @('run','--project','tools/Art','-c','Release','--','--setup',$wizardArt)
    foreach($icon in 'OneClash.ico','Idle.ico'){
        [IO.File]::Copy((Join-Path $project "assets\$icon"),(Join-Path $wizardArt $icon),$true)
    }
}

function Get-OneClashInstallOrder([string]$Payload,[string[]]$Names){
    # Keep the runtime files adjacent to the independent service, in the
    # order recorded by the SDK. NSIS can then reuse the same LZMA window.
    # Only paths from the validated payload may appear in generated NSIS.
    $deps=Get-Content -LiteralPath "$Payload\OneClash.deps.json" -Raw | ConvertFrom-Json -AsHashtable
    $libs=$deps.targets[$deps.runtimeTarget.name]
    $packs=@($libs.Keys | Where-Object {$_ -clike 'runtimepack.Microsoft.NETCore.App.Runtime.win-*'})
    if($packs.Count -ne 1){throw 'Expected a single .NET runtime pack'}
    $rest=[Collections.Generic.HashSet[string]]::new($Names,[StringComparer]::Ordinal)
    foreach($name in @('OneClash.dll','OneClash.TunnelHost.exe')+@($libs[$packs[0]].runtime.Keys)){
        if($rest.Remove($name)){$name}
    }
    foreach($name in $Names){if($rest.Remove($name)){$name}}
}

function New-OneClashInstaller {
    param([Parameter(Mandatory)][string]$Payload,[Parameter(Mandatory)][string]$Target,
        [Parameter(Mandatory)][ValidateSet('x64','ARM64')][string]$Arch,[string]$TestHome='')
    if($TestHome -and ![IO.Path]::GetFullPath($TestHome).StartsWith(
        [IO.Path]::GetFullPath($cache)+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'QA installation must stay in the build cache'}
    [IO.File]::WriteAllText((Join-Path $Payload 'OneClash.install'),$version)
    $files=Get-ChildItem -LiteralPath $Payload -Recurse -File -Force
    $names=foreach($file in $files){
        $rel=[IO.Path]::GetRelativePath($Payload,$file.FullName)
        if($file.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
            $rel -cnotmatch '^(?:zh-Hans\\)?[A-Za-z0-9_.-]+\.dll$|^(?:createdump\.exe|OneClash(?:\.TunnelHost)?\.exe|OneClash\.(?:install|deps\.json|runtimeconfig\.json))$'){
            throw "Unexpected payload file: $rel"
        }
        $rel
    }
    foreach($folder in (Get-ChildItem -LiteralPath $Payload -Recurse -Directory -Force)){
        if($folder.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or [IO.Path]::GetRelativePath($Payload,$folder.FullName) -cne 'zh-Hans'){
            throw 'Unexpected directory in setup payload'
        }
    }
    foreach($item in 'OneClash.exe','OneClash.dll','OneClash.TunnelHost.exe','System.Formats.Asn1.dll','hostfxr.dll','hostpolicy.dll','coreclr.dll','PresentationCore.dll','PresentationFramework.dll'){
        if($names -cnotcontains $item){throw "Missing $item in setup payload"}
    }
    $ordered=@(Get-OneClashInstallOrder $Payload $names)
    if($ordered.Count -ne $names.Count -or (Compare-Object $ordered $names -CaseSensitive)){
        throw 'The installer must include every file exactly once'
    }
    # Emit explicit deletions rather than recursive removal. Leave anything the
    # user has added, profiles, rules and preferences outside the uninstall set.
    $index=$Target+'.nsh'
    $macros=@('!macro CheckTree ROOT','    !insertmacro NoLink "${ROOT}"','    !insertmacro NoLink "${ROOT}\zh-Hans"',
        '    !insertmacro NoLink "${ROOT}\OneClash.install"','!macroend','!macro RemovePayload ROOT','    !insertmacro CheckTree "${ROOT}"')
    foreach($name in @($names)+@('Uninstall.exe','LICENSE-NSIS.txt')){$macros+='    Delete "${ROOT}\'+$name+'"'}
    $macros+='    RMDir "${ROOT}\zh-Hans"','    RMDir "${ROOT}"','!macroend'
    # Preflight only known files. Never enumerate or remove private additions.
    $macros+='!macro CheckRemoval ROOT'
    foreach($name in @($names)+@('Uninstall.exe','LICENSE-NSIS.txt')){
        $macros+='    Push "${ROOT}\'+$name+'"'
        $macros+='    Call un.CheckRemovalFile'
    }
    $macros+='!macroend'
    $macros+='!macro WritePayload'
    foreach($name in $ordered){
        if($name -cnotlike 'zh-Hans\*'){$macros+='    File "${PAYLOAD}\'+$name+'"'}
    }
    $macros+='    SetOutPath "$Stage\zh-Hans"'
    foreach($name in $ordered){
        if($name -clike 'zh-Hans\*'){$macros+='    File "${PAYLOAD}\'+$name+'"'}
    }
    $macros+='    SetOutPath "$Stage"','!macroend'
    $macros+='!macro MeasurePayload'
    foreach($name in @($names)+@('Uninstall.exe','LICENSE-NSIS.txt')){
        $macros+='    Push "$INSTDIR\app\'+$name+'"'
        $macros+='    Call CountInstalledFile'
    }
    $macros+='!macroend'
    [IO.File]::WriteAllLines($index,$macros,[Text.UTF8Encoding]::new($true))
    $size=[Math]::Ceiling(($files|Measure-Object Length -Sum).Sum/1024)
    $options=@('/V2','/WX','/INPUTCHARSET','UTF8',"/DVERSION=$version","/DARCH=$Arch","/DOUTPUT=$Target",
        "/DINDEX=$index","/DPAYLOAD=$Payload","/DART=$wizardArt","/DINSTALLED_KB=$size")
    if($TestHome){$options+="/DQA_HOME=$TestHome"}
    try{
        & $wizard @options (Join-Path $project 'tools\Setup\OneClash.nsi')
        if($LASTEXITCODE -ne 0){throw "Failed to compile setup for $Arch"}
        $info=[Diagnostics.FileVersionInfo]::GetVersionInfo($Target)
        if($info.FileVersion -ne "$version.0" -or $info.FileDescription -cne "OneClash · Windows $Arch 安装程序"){
            throw "Incorrect NSIS metadata: $($info.FileDescription) $($info.FileVersion)"
        }
    }finally{[IO.File]::Delete($index)}
}
