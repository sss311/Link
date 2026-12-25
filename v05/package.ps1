$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try{
$folder=New-Item -ItemType Directory ("obj/pack-"+[guid]::NewGuid().ToString('N'))
$app=New-Item -ItemType Directory "$folder/app"
$dev=New-Item -ItemType Directory "$folder/extension"
$docs=New-Item -ItemType Directory "$dev/Dev"
Copy-Item Link.exe,link-cli.exe,WebView2Loader.dll,Microsoft.Web.WebView2.Core.dll,Microsoft.Web.WebView2.WinForms.dll,NOTICE.txt,LICENSE.txt,使用说明.md,AGENTS.md,AUTOMATION.md $app
New-Item -ItemType Directory "$app/examples"|Out-Null
Copy-Item examples/forward.py,examples/receive.ps1 "$app/examples"
Copy-Item ../Dev05/link-dev.exe,../Dev05/link-dev-host.exe,../Dev05/extension.ps1 $dev
Copy-Item ../Dev05/AgentGuide.md "$docs/AGENTS.md"
Copy-Item ../Dev05/使用说明.md $docs
Copy-Item ../Dev05/skills $docs -Recurse
foreach($pair in @(@($app,'Link-Windows'),@($dev,'Link-Dev'))){
    $base=$pair[0].FullName
    $manifest=Get-ChildItem $base -File -Recurse|Sort-Object FullName|ForEach-Object {
        (Get-FileHash $_.FullName).Hash+'  '+$_.FullName.Substring($base.Length+1)
    }
    Set-Content "$base/SHA256.txt" $manifest -Encoding utf8
    $version=if($pair[1] -eq 'Link-Dev'){'0.5.2'}else{'0.5.1'}
    $out="../$($pair[1])-$version-preview.zip"
    Compress-Archive "$base/*" $out -Force
    $check="$base-verify"
    Expand-Archive $out $check
    foreach($row in $manifest){
        if((Get-FileHash -LiteralPath (Join-Path $check $row.Substring(66))).Hash -ne $row.Substring(0,64)){throw 'hash mismatch'}
    }
    Get-FileHash $out|Format-List
}
}finally{Pop-Location}
