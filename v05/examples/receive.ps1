param([Parameter(Mandatory)][string]$Source)
$ErrorActionPreference='Stop'
$cli=Join-Path $PSScriptRoot '../link-cli.exe'
& $cli subscribe --consumer viewer --from $Source --pattern '*.json' --start all
if($LASTEXITCODE){exit $LASTEXITCODE}
$out=& $cli claim --consumer viewer --timeout 10
if($LASTEXITCODE){exit $LASTEXITCODE}
$file=$out|ConvertFrom-Json
if((Get-FileHash -LiteralPath $file.path).Hash -ne $file.sha256){throw 'File changed'}
$file|Select-Object device,id,name,size
& $cli ack --consumer viewer --lease $file.lease
exit $LASTEXITCODE
