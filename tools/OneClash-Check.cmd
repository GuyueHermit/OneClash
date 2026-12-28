@echo off
setlocal DisableDelayedExpansion
set "ONECLASH_CHECK_DIR=%~dp0"
pushd "%SystemRoot%\System32" || exit /b 1
chcp 65001 >nul
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -NonInteractive -Command ^
 "$ErrorActionPreference='Stop';" ^
 "Write-Host 'OneClash  |  Windows 启动检查' -ForegroundColor Cyan;" ^
 "Write-Host '只读检查，不启动 EXE、不联网、不读取订阅。建议将本文件和下载的 EXE 放在同一目录。';" ^
 "$cpu=$env:PROCESSOR_ARCHITEW6432; if(!$cpu){$cpu=$env:PROCESSOR_ARCHITECTURE};" ^
 "$build=(Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').CurrentBuild;" ^
 "Write-Host ('Windows 版本号 ' + $build + '    处理器 ' + $cpu);" ^
 "$dir=$env:ONECLASH_CHECK_DIR;" ^
 "$known=@{'OneClash-1.2.3-win-x64-standalone.exe'='652e8c3585d45c27547fdac470e39e6e6b643c02aff91a49582da0e820899a8b'};" ^
 "$bins=@(Get-ChildItem -LiteralPath $dir -Filter 'OneClash*.exe' -File -ErrorAction SilentlyContinue | Where-Object {$_.Name -match '^OneClash(-[0-9.]+-win-(x64|arm64)(-standalone|-setup)?)?( \([0-9]+\))?\.exe$'} | Sort-Object LastWriteTime -Descending | Select-Object -First 4);" ^
 "if(!$bins.Count){Write-Host '同目录未发现 OneClash EXE，跳过文件比对。'};" ^
 "foreach($f in $bins){" ^
 " $name=$f.Name -replace ' \([0-9]+\)(?=\.exe$)','';$result='请按发布页的 SHA256SUMS.txt 核对';" ^
 " if($cpu -eq 'AMD64' -and $name -like '*arm64*'){Write-Host '此电脑请选 x64 版本。'};" ^
 " if($cpu -eq 'ARM64'){Write-Host '此电脑建议选用 Windows ARM64 版本。'};" ^
 " if($known.ContainsKey($name)){" ^
 "  try{" ^
 "   if($f.Length -gt 314572800 -or ($f.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'unrecognized file'};" ^
 "   $hash=[Security.Cryptography.SHA256]::Create();$stream=$null;" ^
 "   try{$stream=[IO.File]::OpenRead($f.FullName);$value=[BitConverter]::ToString($hash.ComputeHash($stream)).Replace('-','')}finally{if($stream){$stream.Dispose()};$hash.Dispose()};" ^
 "   if($value -eq $known[$name]){$result='与官方包一致'}else{$result='文件不匹配，请勿运行，重新下载后核对'}" ^
 "  }catch{$result='无法读取文件'}" ^
 " };Write-Host ($name+'   '+$f.Length+' B   '+$result)" ^
 "};" ^
 "$count=@(Get-Process -Name 'OneClash*' -ErrorAction SilentlyContinue | Where-Object {$_.ProcessName -match '^OneClash($|-[0-9])'}).Count;" ^
 "Write-Host ('当前同名进程数 ' + $count);" ^
 "try{" ^
 " $tmp=$env:DOTNET_BUNDLE_EXTRACT_BASE_DIR; if(!$tmp){$tmp=Join-Path ([IO.Path]::GetTempPath()) '.net'};" ^
 " if($tmp -match '^([a-zA-Z]:[\\/])'){" ^
 "  if(Test-Path -LiteralPath $tmp -PathType Leaf){Write-Host '解包目录与同名文件冲突，请使用新版安装包。' -ForegroundColor Yellow}" ^
 "  elseif($tmp.Length -ge 245){Write-Host '解包路径过长，请使用新版安装包。'}" ^
 "  else{Write-Host ('解包路径长度 ' + $tmp.Length + ' 字符，仅检查路径，不测试写入。')}" ^
 " }else{Write-Host '使用自定义或远程解包路径，已跳过。'}" ^
 "}catch{Write-Host '解包路径无法读取。'};" ^
 "$log=Join-Path $env:LOCALAPPDATA 'OneClash\startup.log';" ^
 "if(Test-Path -LiteralPath $log -PathType Leaf){" ^
 " $last=Get-Content -LiteralPath $log -TotalCount 1 -ErrorAction SilentlyContinue;" ^
 " if($last -match '^[0-9T:.Z-]+ OneClash/[0-9.]+ win-(x64|arm64)(-standalone|-compat|-setup)? Windows/[0-9]+ [a-z]+ (ok|[a-z0-9_]+/0x[0-9a-f]{8})$'){Write-Host ('上次启动（UTC） '+$last)}" ^
 "};" ^
 "Write-Host '最近 48 小时内匹配 OneClash 的 Windows 事件（每项最多 4 条）';" ^
 "function Show-Events($label,$channel,$ids){" ^
 " try{" ^
 "  $events=@(Get-WinEvent -FilterHashtable @{LogName=$channel;Id=$ids;StartTime=(Get-Date).AddHours(-48)} -MaxEvents 1500 -ErrorAction Stop | Where-Object {$_.ToXml() -match '(?i)\bOneClash(?:-[0-9.]+-win-(?:x64|arm64)(?:-standalone|-setup)?)?(?: \(\d+\))?(?:\.exe\b|\\[^<\\]*\\?[^<\\]*_cor3\.dll\b)'} | Select-Object -First 4);" ^
 "  if(!$events.Count){Write-Host ($label+'  未找到相关记录')};" ^
 "  foreach($event in $events){" ^
 "   $detail=switch($event.Id){3077{'应用控制阻止了文件'}3076{'仅审核'}8004{'AppLocker 阻止了文件'}8003{'仅审核'}1116{'检测记录'}1117{'处理记录'}1026{'.NET 异常'}1000{'应用错误'}1002{'程序未响应'}default{'相关事件'}};" ^
 "   $code='';if($event.ToXml() -match 'ExceptionCode.>([0-9a-f]{8})<'){$code=' 0x'+$Matches[1]};" ^
 "   Write-Host ($label+'  '+$event.TimeCreated.ToString('MM-dd HH:mm:ss')+'  ID '+$event.Id+'  '+$detail+$code)" ^
 "  }" ^
 " }catch{if($_.FullyQualifiedErrorId -like 'NoMatchingEventsFound*'){Write-Host ($label+'  未找到相关记录')}else{Write-Host ($label+'  无法读取此日志')}} " ^
 "};" ^
 "Show-Events '应用控制' 'Microsoft-Windows-CodeIntegrity/Operational' @(3033,3076,3077);" ^
 "Show-Events '应用限制' 'Microsoft-Windows-AppLocker/EXE and DLL' @(8003,8004);" ^
 "Show-Events 'Defender' 'Microsoft-Windows-Windows Defender/Operational' @(1116,1117,1121,1123);" ^
 "Show-Events '应用程序' 'Application' @(33,1000,1001,1002,1026);" ^
 "Write-Host '如出现阻止记录，请保留安全设置，核实发布者或联系设备管理员。没有记录不能排除拦截。';" ^
 "Write-Host '可分享以上摘要。请勿发送订阅链接、用户名或完整事件日志。' -ForegroundColor Cyan;"
set "result=%errorlevel%"
popd
pause
exit /b %result%
