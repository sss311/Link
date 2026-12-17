param([switch]$Test,[switch]$CoreOnly,[switch]$GuiOnly)
$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try{
$c="$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$files=@('/nologo','/platform:x64','/optimize+','/r:System.Security.dll','/r:System.Web.Extensions.dll','/r:System.Web.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll','Identity.cs','Lan.cs','Store.cs','Transport.cs','Devices.cs','Cli.cs','Consume.cs','Ledger.cs')
if(!$GuiOnly){
& $c /out:link-cli.exe @files
if($LASTEXITCODE){throw 'CLI build failed'}
}
& $c /target:winexe /main:Window /out:Link.exe /r:Microsoft.Web.WebView2.WinForms.dll /r:Microsoft.Web.WebView2.Core.dll /res:Inbox.html,Inbox.html /res:sample.csv,sample.csv /res:sample.xlsx,sample.xlsx /res:sample.docx,sample.docx @files Window.cs
if($LASTEXITCODE){throw 'GUI build failed'}
Copy-Item Link.exe 'Link-体验.exe' -Force
if($Test -or $CoreOnly){
& $c /define:TEST /main:Link /out:check-cli.exe @files
if($LASTEXITCODE){throw "test CLI build failed"}
& $c /define:TEST /main:Test /out:Check.exe @files Check.cs
if($LASTEXITCODE){throw 'test build failed'}
& .\Check.exe
if($LASTEXITCODE){throw 'core tests failed'}
if($CoreOnly){return}
& .\Link.exe --verify | Out-String
Get-Content ui-check.log -First 5
if($LASTEXITCODE){throw 'GUI test failed'}
}
}finally{Pop-Location}
