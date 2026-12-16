param([switch]$Test)
$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try {
 $build=New-Item -ItemType Directory -Path obj -Force
 $core=if(Test-Path core){'core'}else{'../v04'}
 foreach($f in 'Identity.cs','Devices.cs','Store.cs','Lan.cs'){
   $s=Get-Content "$core/$f" -Raw -Encoding UTF8
   $s=$s.Replace('Port=53471','Port=53473').Replace('Port=53625','Port=53627').Replace('Local\LinkDesk-','Local\LinkDev-').Replace('"live.json"','"dev-live.json"')
   $s=$s.Replace('Path.Combine(Root,p.Device)','Path.Combine(Root,"Dev",p.Device)').Replace('Path.Combine(Base,Demo?"体验收件箱":"收件箱")','Path.Combine(Home(),"Dev","peers")')
   $s=$s.Replace('p.Claim=p.Box+".pair";','p.Claim=Path.Combine(Root,p.Device+".pair");')
   Set-Content "obj\$f" -Value $s -Encoding utf8BOM
 }
 $argsList=@('/nologo','/platform:x64','/optimize+','/r:System.Security.dll','/r:System.Web.Extensions.dll','/r:System.Web.dll','/main:Link','obj\Identity.cs','obj\Devices.cs','obj\Store.cs','obj\Lan.cs','Ledger.cs','Jobs.cs','Sync.cs','Dev.cs')
 $c="$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
 & $c /out:link-dev.exe @argsList
 if($LASTEXITCODE){throw 'compile failed'}
 if($Test){
   & $c /define:TEST /out:obj\check-dev.exe @argsList
   if($LASTEXITCODE){throw 'test compile failed'}
 }
}finally{Pop-Location}

