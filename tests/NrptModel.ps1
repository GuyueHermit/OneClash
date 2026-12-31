# Standalone on Windows PowerShell 5.1 or pwsh. No DNS, SCM, registry or network I/O.
$ErrorActionPreference='Stop'
$source=[IO.File]::ReadAllText((Join-Path $PSScriptRoot '..\src\Engine\NrptStore.cs'))
$scriptText=($source -split '"""')[1]
$issues=$null
$ast=[Management.Automation.Language.Parser]::ParseInput($scriptText,[ref]$null,[ref]$issues)
if($issues){throw $issues}
# Exercise only the pure comparison functions with mock CIM properties.
$defs=$ast.FindAll({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -in 'Snapshot','MatchesTarget','MatchesOwner','MatchesReceipt'},$true)
if($defs.Count -ne 4){throw 'Missing comparison functions'}
foreach($def in $defs){
    foreach($call in $def.FindAll({param($n) $n -is [Management.Automation.Language.CommandAst]},$true)){
        if($call.GetCommandName() -notin 'ConvertTo-Json','Sort-Object','Snapshot','MatchesTarget'){throw 'Unexpected comparison dependency'}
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
$r=[pscustomobject]@{Token=[guid]::NewGuid().ToString();Session=[guid]::NewGuid().ToString();Rule=$null;Snapshot=$null}
$tag='OneClash/'+$r.Token
$record.Namespace=@('.')
$item=[pscustomobject]@{Name=[guid]::NewGuid().ToString('B');Comment=$tag;DisplayName=$tag;Namespace=$record.Namespace
    NameServers=$ip;CimInstanceProperties=$record.CimInstanceProperties}
if(MatchesOwner $item){throw 'A tag alone is not proof'}
$proof=@($r.Token,$r.Session,$item.Name,(Snapshot $item))
if(!(MatchesReceipt $proof)){throw 'Valid receipt ignored after interrupted journal commit'}
if(MatchesReceipt $proof[0..2]){throw 'Truncated receipt accepted'}
foreach($i in 0,1,2,3){
    $broken=$proof.Clone()
    $broken[$i]=@('wrong','wrong','bad-id','')[$i]
    if(MatchesReceipt $broken){throw "Broken receipt field $i"}
}
$r.Rule=$proof[2]
$r.Snapshot=$proof[3]
if(!(MatchesOwner $item)){throw 'Recovered proof rejected'}
foreach($k in 'Name','Comment','DisplayName'){
    $saved=$item.$k
    $item.$k='changed'
    if(MatchesOwner $item){throw "Unexpected $k accepted"}
    $item.$k=$saved
}
$item.CimInstanceProperties[1].Value=$false
if(MatchesOwner $item){throw 'Changed CIM properties accepted'}
$proof[3]='foreign'
if(MatchesReceipt $proof){throw 'Disagreement between two protected records'}
'PASS 19 offline NRPT comparisons'
