#requires -Version 7.2
# Shared by the installer size check and the isolated cross-version rehearsal.
function Confirm-PlainPath([string]$Name){
    $path=[IO.Path]::GetFullPath($Name)
    if($path.StartsWith('\\')){throw 'Local paths only.'}
    for($item=$path;$item;$item=[IO.Path]::GetDirectoryName($item)){
        if((Test-Path -LiteralPath $item) -and ([IO.File]::GetAttributes($item) -band [IO.FileAttributes]::ReparsePoint)){
            throw 'No links in measurement paths.'
        }
    }
    return $path
}
function Write-OneClashLabReport([string]$Output,$Observation){
    $data=($Observation|ConvertTo-Json -Depth 12).Replace([string][char]13,'')+[char]10
    $result=[IO.File]::Open($Output,'CreateNew','Write','None')
    try{$result.Write([Text.Encoding]::UTF8.GetBytes($data));$result.Flush($true)}finally{$result.Dispose()}
}
function Invoke-OneClashSetupCheck {
    param([string]$Setup,[string]$ExpectedSha256,[string]$Stage,[switch]$Capture)
    $Setup=Confirm-PlainPath $Setup
    $Stage=Confirm-PlainPath $Stage
    if([IO.Path]::GetFileName($Setup) -cnotmatch '^OneClash-(1\.7\.1|1\.8\.2|2\.0\.0|2\.0\.1|2\.0\.2|2\.0\.3|2\.0\.4|2\.0\.5)-win-x64-setup\.exe$'){
        throw 'This local verifier only accepts known versions with a silent self-check.'
    }
    $version=$Matches[1]
    if(!('OneClash.SetupLab.Meter' -as [type])){Add-Type -Path "$PSScriptRoot\Footprint.cs","$PSScriptRoot\..\..\tests\InstalledSizes.cs"}
    $file=Join-Path $stage ([IO.Path]::GetFileName($Setup))
    [IO.File]::Copy($Setup,$file,$false)
    $temp=[IO.Directory]::CreateDirectory("$stage\scratch").FullName
    $guard=[IO.File]::Open($file,'Open','Read','Read')
    try{
        $digest=(Get-FileHash -InputStream $guard).Hash.ToLowerInvariant()
        if($digest -ne $ExpectedSha256){throw 'Incorrect installer SHA-256.'}
        $identity=[Diagnostics.FileVersionInfo]::GetVersionInfo($file)
        if($identity.FileVersion -cne "$version.0" -or $identity.ProductName -cne 'OneClash' -or
           $identity.FileDescription -cne 'OneClash · Windows x64 安装程序'){throw 'Unexpected installer identity.'}
        $meter=[OneClash.SetupLab.Meter]::new()
        $setupSize=[OneClash.SetupLab.Meter]::MeasureFile($file)
        $snapshot=if($Capture){Join-Path $stage 'image'}else{''}
        $meter.Run($file,$temp,$version,$snapshot)
        if($Capture -and !$meter.Copied){throw 'No consistent payload snapshot.'}
        $left=@(Get-ChildItem -LiteralPath $temp -Force).Count
        $code=if($meter.ExitCode -or $meter.LeftoverChecks -or $left){1}
            elseif($meter.FullSamples -lt 2 -or !$meter.CheckSamples -or !$meter.Check.Logical -or
                $meter.Peak.Logical -lt $meter.Payload.Logical){2}else{0}
        $observation=[ordered]@{scope='x64-verify-setup';version=$version;sha256=$digest;setup=$setupSize
            volume=[IO.DriveInfo]::new([IO.Path]::GetPathRoot($stage)).DriveFormat;observed=$meter
            temporaryEntriesAfter=$left;code=$code}
        return $observation
    }finally{$guard.Dispose()}
}
function Get-OneClashSetupBaseline([string]$Setup){
    $Setup=Confirm-PlainPath $Setup
    $name=[IO.Path]::GetFileName($Setup)
    if($name -cnotmatch '^OneClash-(1\.7\.1|1\.8\.2|2\.0\.1|2\.0\.2|2\.0\.3|2\.0\.4)-win-x64-setup\.exe$'){throw 'Unexpected baseline.'}
    $expected=$Matches[1]
    $manifest=Confirm-PlainPath (Join-Path ([IO.Path]::GetDirectoryName($Setup)) 'OneClash-update.json')
    if((Get-Item -LiteralPath $manifest).Length -gt 65536){throw 'Unexpected update feed size.'}
    $doc=Get-Content -LiteralPath $manifest -Raw|ConvertFrom-Json
    $bytes=[Convert]::FromBase64String($doc.payload)
    $rsa=[Security.Cryptography.RSA]::Create()
    try{
        $read=0
        $key=[Convert]::FromBase64String([IO.File]::ReadAllText("$PSScriptRoot\..\..\vendor\update-key.txt"))
        $rsa.ImportSubjectPublicKeyInfo($key,[ref]$read)
        if($read -ne $key.Length -or !$rsa.VerifyData($bytes,[Convert]::FromBase64String($doc.signature),
            [Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)){
            throw 'The existing update manifest signature does not match the project key.'
        }
    }finally{$rsa.Dispose()}
    $feed=[Text.Encoding]::UTF8.GetString($bytes)|ConvertFrom-Json
    $entries=@($feed.files|Where-Object name -ceq $name)
    if($feed.version -cne $expected -or $entries.Count -ne 1 -or $entries[0].size -ne (Get-Item -LiteralPath $Setup).Length -or
        $entries[0].sha256 -cnotmatch '^[0-9a-f]{64}$'){throw 'Baseline entry mismatch.'}
    return $entries[0].sha256
}
