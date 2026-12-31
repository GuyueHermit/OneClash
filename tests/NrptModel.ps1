# Standalone on Windows PowerShell 5.1 or pwsh. No DNS, SCM, registry or network I/O.
$ErrorActionPreference='Stop'
$source=[IO.File]::ReadAllText((Join-Path $PSScriptRoot '..\src\Engine\NrptStore.cs'))
$scriptText=($source -split '"""')[1]
$issues=$null
$ast=[Management.Automation.Language.Parser]::ParseInput($scriptText,[ref]$null,[ref]$issues)
if($issues){throw $issues}
# Only exercise the two pure comparison functions with mock CIM properties.
$defs=$ast.FindAll({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -in 'Snapshot','MatchesTarget'},$true)
if($defs.Count -ne 2){throw 'Missing comparison functions'}
foreach($def in $defs){
    foreach($call in $def.FindAll({param($n) $n -is [Management.Automation.Language.CommandAst]},$true)){
        if($call.GetCommandName() -notin 'ConvertTo-Json','Sort-Object'){throw 'Unexpected comparison dependency'}
    }
    . ([scriptblock]::Create($def.Extent.Text))
}
$ip=[ipaddress]'192.0.2.17'
$zone='.oc-1234567890abcdef1234567890abcdef.example.com'
$record=[pscustomobject]@{
    Namespace=@($zone);NameServers=@($ip)
    CimInstanceProperties=@(
        [pscustomobject]@{Name='Comment';Value='unique'}
        [pscustomobject]@{Name='DnsSecEnabled';Value=$false}
    )
}
if(!(MatchesTarget $record)){throw 'Owner mismatch'}
$before=Snapshot $record
$record.CimInstanceProperties[1].Value=$true
if((Snapshot $record) -ceq $before){throw 'External edit missed'}
$record.NameServers+=@([ipaddress]'192.0.2.18')
if(MatchesTarget $record){throw 'Extra server accepted'}
$record.NameServers=$ip
$record.Namespace='.'
if(MatchesTarget $record){throw 'Scope changed'}
$zone='.'
if(!(MatchesTarget $record)){throw 'Scalar scope mismatch'}
$record.Namespace=@('.','.example.com')
if(MatchesTarget $record){throw 'Extra scope accepted'}
'PASS 6 offline NRPT comparisons'
