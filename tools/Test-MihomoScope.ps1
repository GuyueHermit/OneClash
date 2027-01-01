#requires -Version 7.2
[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$issues=[Collections.Generic.List[string]]::new()
$forbidden=@(
  'vendor/engines.json','vendor/android-plugins.json','docs/engine-api',
  'src/Engine/Adapters/External.cs','src/Engine/Adapters/LinkedEndpoint.cs',
  'src/Engine/Adapters/NativeRules.cs','src/Engine/TunJson.cs',
  'tests/ExtensionTest.cs','tests/EngineMatrix.cs'
)
foreach($file in $forbidden){
  if((Test-Path -LiteralPath (Join-Path $root $file) -PathType Leaf) -or ((Test-Path -LiteralPath (Join-Path $root $file) -PathType Container) -and (Get-ChildItem -LiteralPath (Join-Path $root $file) -Force -Recurse -File|Select-Object -First 1))){$issues.Add("Remove obsolete dependency $file")}
}
$checks=[ordered]@{
  'private controller'='X-OneClash-Scope|["''](?:/oneclash(?:/|\?|["''])|oneclash(?:/measure|/download|/usage|\?ready=|\?full=))|OneClash-Route[1-4]\b'
  'multi-engine dependency'='(?i)concord-net|XTLS/Xray-core|SagerNet/sing-box|app\.oneclash\.core\.(concord|singbox|xray)|vendor[\\/]engines\.json|(?:ExtensionManifest|LinkedEndpoint|InspectExtension|CompileExternal)\b'
  'embedded version gate'='(?:==|!=)\s*"v1\.\d+\.\d+"|(?:\.Tag|\.Version)\s*(?:==|!=)\s*ProductInfo\.CoreVersion|(?:CorePackage|EngineStore)\.Bundled\b'
  'version literal at runtime'='(?:\.(?:Equals|equals|startsWith|StartsWith)\s*\(\s*"v\d+\.\d+\.\d+"|"v\d+\.\d+\.\d+"\s*(?:\.equals\(|[!=]=))'
  'legacy probe'='CoreSession\.ProofScope|\.Bundled\b|_guard\b|oneclash/(?:measure|delay|download)'
}
$roots=@('src','android','tools','.github/workflows')|ForEach-Object{Join-Path $root $_}
$files=Get-ChildItem -LiteralPath $roots -File -Recurse |Where-Object {
  $_.Extension -in '.java','.c','.aidl','.cs','.csproj','.props','.xml','.ps1','.yml','.yaml' -and
  $_.FullName -notmatch '[\\/](?:bin|obj|historical)[\\/]' -and $_.Name -notmatch '^(?:Test-|Check-|TestMihomoScope)'
}
foreach($file in $files){
  $relative=[IO.Path]::GetRelativePath($root,$file.FullName)
  $source=[IO.File]::ReadAllText($file.FullName)
  if($relative -match '^(src|android)[\\/]' -and
     $file.Name -match '(?:Latency|Probe|Benchmark|TestRun|Measure|DownloadTest|Transfer|NativeMeter).*?\.(cs|java)$' -and
     $source -match '\b(?:MihomoLock\.Factory|ProductInfo\.Core(?:Version|Sha256)|new\s+CorePackage\s*\(|pkg\.Factory|CoreChoice\.builtIn\(|CoreRuntime\.builtin\(|useBuiltIn\s*=\s*true)'){
      $issues.Add("$relative - probe may not select a factory image implicitly")
  }
  foreach($entry in $checks.GetEnumerator()){
    if([Regex]::IsMatch($source,$entry.Value)){$issues.Add("$relative - $($entry.Key)")}
  }
}
foreach($file in (Get-ChildItem -LiteralPath "$root\tests" -Recurse -File |Where-Object {$_.Extension -in '.cs','.java' -and $_.FullName -notmatch '[\\/](bin|obj)[\\/]'})){
    if([IO.File]::ReadAllText($file.FullName) -match '(?i)(?:Get|GetAsync|GetByteArrayAsync)\s*\(\s*"/?oneclash(?:["/?])|X-OneClash-Scope'){
        $issues.Add("$($file.Name) - a verification path calls the retired controller")
    }
}
$issues|ForEach-Object{Write-Output $_}
if($issues.Count){Write-Output "Scope failures $($issues.Count)";exit 1}
Write-Output "PASS single Mihomo production scope ($($files.Count) files)"
exit 0
