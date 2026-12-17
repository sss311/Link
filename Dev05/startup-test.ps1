$ErrorActionPreference="Stop"
$test=New-Item -ItemType Directory (Join-Path $PSScriptRoot ("obj\登录 测试-"+[guid]::NewGuid().ToString("N")))
$cli=Join-Path $test.FullName "link-dev.exe"
$exe=Join-Path $test.FullName "link-dev-host.exe"
Copy-Item "$PSScriptRoot/obj/check-dev.exe" $cli
Copy-Item "$PSScriptRoot/obj/check-host.exe" $exe
function Invoke-LinkTestCli {
    $json=& $cli @args
    if($LASTEXITCODE){throw "$json"}
    $json|ConvertFrom-Json
}
function Find-LinkTestHost {Get-Process link-dev-host -ErrorAction SilentlyContinue|Where-Object Path -eq $exe}
Invoke-LinkTestCli fixture dial|Out-Null
$before=Invoke-LinkTestCli autostart status
if($before.enabled){throw 'collision'}
try{
    $enabled=Invoke-LinkTestCli autostart enable
    if(!$enabled.enabled){throw "not enabled"}
    Invoke-LinkTestCli autostart enable |Out-Null
    $task=Get-ScheduledTask -TaskName $enabled.task
    if($task.Actions.Execute -ne $exe -or $task.Principal.RunLevel -ne 'Limited' -or $task.Settings.ExecutionTimeLimit -ne 'PT0S'){throw 'definition'}
    "PASS task $($enabled.task) user, path, unlimited, idempotent"
    Invoke-LinkTestCli start|Out-Null
    Invoke-LinkTestCli start|Out-Null
    $p=@(Find-LinkTestHost)
    if($p.Count -ne 1 -or $p[0].MainWindowHandle -ne 0){throw "instance count"}
    "PASS one invisible host $($p[0].Id)"
    function Find-LinkDaemon {Get-CimInstance Win32_Process -Filter "Name='link-dev.exe'"|Where-Object {$_.ExecutablePath -eq $cli -and $_.ParentProcessId -eq $p[0].Id}}
    $daemon=Find-LinkDaemon
    if(!$daemon){throw 'missing child'}
    $proc=Get-Process -Id $daemon.ProcessId
    if($proc.Path -ne $cli -or $proc.MainWindowHandle -ne 0){throw 'child mismatch'}
    $proc.Kill();$proc.WaitForExit()
    $t=[Diagnostics.Stopwatch]::StartNew()
    while($t.Elapsed.TotalSeconds -lt 35 -and !(Find-LinkDaemon)){Start-Sleep -Seconds 1}
    $next=Get-Process -Id (Find-LinkDaemon).ProcessId
    if(!$next -or $next.Id -eq $proc.Id -or $next.MainWindowHandle -ne 0){throw 'no restart'}
    Start-Sleep -Seconds 3
    if(!(Invoke-LinkTestCli doctor).background){throw 'missing heartbeat'}
    "PASS recovered $($next.Id) after $($t.Elapsed.TotalSeconds) seconds"
    Invoke-LinkTestCli stop|Out-Null
    Start-Sleep -Seconds 67
    if(Find-LinkTestHost){throw 'restarted after stop'}
    "PASS explicit stop"
    $events=(Invoke-LinkTestCli logs --tail 8).lines
    if(!($events -match 'COMMUNICATION_CRASH_RETRY')){throw 'missing crash log'}
    $events
}finally{
    & $cli stop
    & $cli autostart disable
    if((Invoke-LinkTestCli autostart status).enabled){throw 'cleanup failed'}
    "PASS cleanup"
}
