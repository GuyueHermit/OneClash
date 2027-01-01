#requires -Version 7.2
# Read-only. Compare a verified local publish directory with an optional
# GitHub release API response. No tokens, HTTP requests, uploads or retries.
[CmdletBinding()]
param([string]$Directory,[string]$ReleaseJson,[ValidateRange(0,2100000000)][int]$CoreRevision=0,[ValidateRange(0,2147483647)][int]$MaxMiB=0)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
if(!$Directory -and $CoreRevision){$Directory=Join-Path $root "artifacts\mihomo-r$CoreRevision\publish"}
if(!$Directory){
    $version=([xml](Get-Content -LiteralPath "$root\src\OneClash.csproj" -Raw)).Project.PropertyGroup.Version
    $Directory=Join-Path $root "artifacts\$version\publish"
}
$bundle=Get-Item -LiteralPath $Directory -Force
if(!$bundle.PSIsContainer -or $bundle.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)){throw 'Expected a local release folder'}
$items=@(Get-ChildItem -LiteralPath $bundle.FullName -Force)
foreach($item in $items){
    if($item.PSIsContainer -or $item.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or $item.Length -le 0){
        throw 'Unexpected file type or empty release asset'
    }
}
$manifest=if($CoreRevision){'mihomo.json'}else{'OneClash-update.json'}
$envelope=Get-Content -LiteralPath "$Directory\$manifest" -Raw | ConvertFrom-Json
$bytes=[Convert]::FromBase64String($envelope.payload)
$rsa=[Security.Cryptography.RSA]::Create()
try{
    $read=0
    $key=[Convert]::FromBase64String([IO.File]::ReadAllText("$root\vendor\update-key.txt"))
    $rsa.ImportSubjectPublicKeyInfo($key,[ref]$read)
    if($read -ne $key.Length -or !$rsa.VerifyData($bytes,[Convert]::FromBase64String($envelope.signature),
        [Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)){
        throw 'The update feed signature did not validate'
    }
}finally{$rsa.Dispose()}
$feed=[Text.Encoding]::UTF8.GetString($bytes)|ConvertFrom-Json
if($CoreRevision){
    $tag="mihomo-r$CoreRevision"
    if($feed.kind -cne 'OneClash.Mihomo.Route4.v1' -or $feed.revision -ne $CoreRevision -or
       $feed.tag -cnotmatch '^v\d+\.\d+\.\d+$'){throw 'Wrong core channel or revision'}
    $prefix="OneClash-Mihomo-r$CoreRevision-"
    $packages=@('win-x64.zip','win-arm64.zip','android.apk')|ForEach-Object {$prefix+$_}
    $feed.files=@($feed.files.PSObject.Properties.Value)
    if((Compare-Object $packages @($feed.files.name) -CaseSensitive) -or
        (Compare-Object ($packages+@($manifest)) @($items.Name) -CaseSensitive)){throw 'Incomplete core or extraneous asset'}
    foreach($name in $packages){
        $archive=[IO.Compression.ZipFile]::OpenRead("$Directory\$name")
        try{
            foreach($platform in 'win-x64','win-arm64','arm64-v8a','armeabi-v7a','x86_64'){
                if($platform.StartsWith('win-')){
                    if(!$name.EndsWith("$platform.zip")){continue}
                    if($archive.Entries.Count -ne 1){throw 'Unexpected Windows archive'}
                    $path='mihomo.exe'
                }else{
                    if(!$name.EndsWith('android.apk')){continue}
                    $path="lib/$platform/libmihomo.so"
                }
                if(@($archive.Entries|Where-Object FullName -CEQ $path).Count -ne 1){throw "Missing or duplicate program in $name"}
                $stream=$archive.GetEntry($path).Open()
                try{if((Get-FileHash -InputStream $stream).Hash -ne $feed.binaries.$platform){throw "Invalid program: $platform"}}
                finally{$stream.Dispose()}
            }
        }finally{$archive.Dispose()}
    }
}else{
    if($feed.version -cnotmatch '^\d+\.\d+\.\d+$'){throw 'Invalid version'}
    $tag='v'+$feed.version
    $prefix="OneClash-$($feed.version)-"
    $suffixes=@('win-x64-setup.exe','win-arm64-setup.exe','android-universal.apk','android-arm64-v8a.apk',
        'android-armeabi-v7a.apk','android-x86_64.apk')
    if($feed.files.Count -eq 11){
        $suffixes+=@('win-x64.exe','win-x64-standalone.exe','win-arm64-standalone.exe','win-x64-compat.zip','win-arm64-compat.zip')
    }
    $packages=@($suffixes|ForEach-Object {$prefix+$_})
    if(Compare-Object $packages @($feed.files.name) -CaseSensitive){throw 'Incomplete or unknown package set'}
    $sources=@($items.Name|Where-Object {$_ -cmatch '^mihomo-v\d+\.\d+\.\d+-source\.zip$'})
    $allowed=$packages+$sources+@(($prefix+'source.zip'),'OneClash-update.json','SHA256SUMS.txt','OneClash-Check.cmd','THIRD-PARTY.md')
    if($sources.Count -ne 1 -or (Compare-Object $allowed @($items.Name) -CaseSensitive)){throw 'Incomplete or unexpected local release assets'}
    $sums=@(Get-Content -LiteralPath "$Directory\SHA256SUMS.txt")
    if($sums.Count -ne $items.Count-1){throw 'Unexpected checksum count'}
}
$remote=@{}
if($ReleaseJson){
    $release=Get-Content -LiteralPath $ReleaseJson -Raw|ConvertFrom-Json
    if($release.tag_name -cne $tag -or $release.url -cnotmatch '^https://api\.github\.com/repos/GuyueHermit/OneClash/releases/\d+$'){
        throw 'Metadata is from a different repository or release'
    }
    foreach($asset in $release.assets){$remote.Add($asset.name,$asset)}
}
$seen=@{}
$planned=0L
$total=0L
$pending=0
foreach($item in $items){
    $name=$item.Name
    $hash=(Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    if(!$CoreRevision -and $name -cne 'SHA256SUMS.txt' -and $sums -cnotcontains "$hash  $name"){throw "Local checksum mismatch: $name"}
    if($name -cin $packages){
        $entry=@($feed.files|Where-Object name -CEQ $name)
        if($entry.Count -ne 1 -or $entry[0].sha256 -ine $hash -or $entry[0].size -ne $item.Length){
            throw "Unsigned or mismatched installer: $name"
        }
    }
    $total+=$item.Length
    $label='pending'
    if($remote.ContainsKey($name)){
        $existing=$remote[$name]
        if($existing.name -cne $name -or $existing.state -cne 'uploaded' -or $existing.size -ne $item.Length -or
            $existing.digest -ine "sha256:$hash"){throw "Existing asset differs: $name"}
        $remote.Remove($name)
        $label='verified'
    }else{$pending++;$planned+=$item.Length}
    $alias=if($seen.ContainsKey($hash)){" (same content as $($seen[$hash]))"}else{$seen[$hash]=$name;''}
    '{0,-8} {1,8:N2} MiB  {2}{3}' -f $label,($item.Length/1MB),$name,$alias
}
if($remote.Count){throw 'Release contains unexpected remote assets'}
if($ReleaseJson -and !$release.draft -and $pending){throw 'The published release is missing files. Do not replace it.'}
"$tag  $($items.Count) files ($([Math]::Round($total/1MB,2)) MiB), pending $pending ($([Math]::Round($planned/1MB,2)) MiB / $planned bytes)"
if($MaxMiB -and $planned -gt $MaxMiB*1MB){throw "Pending upload exceeds the $MaxMiB MiB budget"}
