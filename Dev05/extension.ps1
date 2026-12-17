param([Parameter(Mandatory)][ValidateSet('install','remove')][string]$Action,
      [Parameter(Mandatory)][string]$Directory)
$ErrorActionPreference='Stop'
$root=(Get-Item -LiteralPath $Directory).FullName
if(!(Test-Path -LiteralPath "$root/link-cli.exe")){throw 'Select a Link installation'}
if($root -eq $PSScriptRoot){throw 'Extract the extension separately'}
$files=@('link-dev.exe','link-dev-host.exe','Dev\AGENTS.md','Dev\使用说明.md','Dev\skills\link-worker\SKILL.md','Dev\skills\link-worker\agents\openai.yaml')
foreach($f in $files){
    $path=Join-Path $root $f
    while($path -and $path -ne $root){
        if((Test-Path -LiteralPath $path) -and ((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)){throw "Link in path: $path"}
        $path=Split-Path $path
    }
}
if($Action -eq 'install'){
    if(Test-Path -LiteralPath "$root/link-dev.exe"){throw 'Remove the existing extension first'}
    foreach($f in $files){
        if(Test-Path -LiteralPath "$root/$f"){throw "Would overwrite $f"}
        if(!(Test-Path -LiteralPath "$PSScriptRoot/$f")){throw "Missing $f"}
    }
    foreach($f in $files){
        $dst=Join-Path $root $f
        [IO.Directory]::CreateDirectory((Split-Path $dst))|Out-Null
        [IO.File]::Copy((Join-Path $PSScriptRoot $f),$dst,$false)
    }
    'Installed. No task registered. No new grant.'
}else{
    foreach($f in $files){
        if((Get-FileHash -LiteralPath "$PSScriptRoot/$f").Hash -ne (Get-FileHash -LiteralPath "$root/$f").Hash){throw "Different version or local edits: $f"}
    }
    $exe=Join-Path $root 'link-dev.exe'
    $status=& $exe autostart status|ConvertFrom-Json
    if($LASTEXITCODE){throw 'Check task scheduler'}
    if($status.ready){& $exe stop;if($LASTEXITCODE){throw 'Stop failed'}}
    & $exe autostart disable
    if($LASTEXITCODE){throw 'Unable to unregister'}
    & $exe detach
    if($LASTEXITCODE){throw 'Cannot detach. Check pending jobs or listener. Restart manually to drain.'}
    foreach($f in $files){Remove-Item -LiteralPath (Join-Path $root $f)}
    'Removed. Local history retained, task grants cleared.'
}
