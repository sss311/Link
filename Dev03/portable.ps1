$ErrorActionPreference="Stop"
Push-Location $PSScriptRoot
try{
 $dir=New-Item -ItemType Directory -Path ("obj/pack-"+[guid]::NewGuid().ToString("N"))
 $app=New-Item -ItemType Directory -Path "$dir/app"
 $docs=New-Item -ItemType Directory -Path "$app/docs"
 $v="../v04"
 foreach($name in 'Link.exe','link-cli.exe','Link-体验.exe','WebView2Loader.dll','Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.WinForms.dll','NOTICE.txt','LICENSE.txt'){Copy-Item "$v/$name" $app}
 Copy-Item link-dev.exe,README.md $app
 Copy-Item skills $app -Recurse
 Copy-Item FirstRun.md "$app/AGENTS.md"
 Copy-Item AgentGuide.md "$docs/Agent-CLI.md"
 Copy-Item "$v/使用说明.md" "$docs/Link-0.4.md"
 Copy-Item 使用说明.md "$docs/Link-Dev-0.3.md"
 Copy-Item 验收记录.md $docs
 $manifest=Get-ChildItem $app -File -Recurse|Sort-Object FullName|ForEach-Object { (Get-FileHash $_.FullName).Hash+"  "+$_.FullName.Substring($app.FullName.Length+1) }
 Set-Content "$app/SHA256.txt" $manifest -Encoding utf8
 $src=New-Item -ItemType Directory -Path "$dir/source"
 foreach($d in "Dev03","v04"){
   $to=New-Item -ItemType Directory -Path "$src/$d"
   Get-ChildItem "../$d" -File | Where-Object Extension -in '.cs','.md','.py','.ps1','.dll','.html','.txt','.csv','.docx','.xlsx'|Copy-Item -Destination $to
 }
 Copy-Item skills "$src/Dev03" -Recurse
 foreach($part in 'app','source'){
    $out=if($part -eq 'app'){'Portable'}else{'Source'}
    $zip="../Link-0.4-Dev-0.3.1-preview-$out.zip"
    Compress-Archive -Path "$dir/$part/*" -DestinationPath $zip -Force
    Expand-Archive -LiteralPath $zip -DestinationPath "$dir/check-$part"
    $files=Get-ChildItem "$dir/$part" -Recurse -File
    if($files.Count -ne (Get-ChildItem "$dir/check-$part" -Recurse -File).Count){throw 'count'}
    foreach($item in $files){
      $rel=$item.FullName.Substring("$dir/$part/".Length)
      if($rel -match '\.(dpapi|pair|pem|key|sqlite3)$' -or (Get-FileHash $item.FullName).Hash -ne (Get-FileHash "$dir/check-$part/$rel").Hash){throw $rel}
    }
    Get-FileHash $zip|Format-List
 }
}finally{Pop-Location}
