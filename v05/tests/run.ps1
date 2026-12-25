param([switch]$Crash)
$ErrorActionPreference = 'Stop'
$compiler = "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$temp = [IO.Directory]::CreateTempSubdirectory('LinkCheck-').FullName
Push-Location (Split-Path $PSScriptRoot)
try {
    $flags = @('/nologo','/utf8output','/platform:x64','/optimize+','/define:TEST','/codepage:65001',
        '/r:System.Security.dll','/r:System.Web.Extensions.dll','/r:System.Web.dll',
        'Identity.cs','Lan.cs','Store.cs','Transport.cs','Devices.cs','Cli.cs','Consume.cs','Ledger.cs')
    if ($Crash) {
        & $compiler /main:Link "/out:$temp\link-cli.exe" @flags
        if ($LASTEXITCODE) { throw 'Test CLI compilation failed' }
        & $compiler /nologo /platform:x64 "/out:$temp\CrashCheck.exe" CrashCheck.cs
        if ($LASTEXITCODE) { throw 'CrashCheck compilation failed' }
        & "$temp\CrashCheck.exe"
    } else {
        & $compiler /main:Audit "/out:$temp\Audit.exe" @flags tests\Audit.cs
        if ($LASTEXITCODE) { throw 'Audit compilation failed' }
        & "$temp\Audit.exe"
    }
    $result = $LASTEXITCODE
} finally {
    Pop-Location
    # The test manages its own fixtures. Only remove our compiler outputs here.
    foreach ($name in 'Audit.exe','link-cli.exe','CrashCheck.exe') {
        [IO.File]::Delete((Join-Path $temp $name))
    }
    [IO.Directory]::Delete($temp)
}
exit $result
