param([switch]$Test)
$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try{
Add-Type -AssemblyName System.IO.Compression.FileSystem
$dir=(New-Item -ItemType Directory -Path ("obj/build-"+[guid]::NewGuid().ToString('N')) -Force).FullName
$catalog="$dir/hashes.txt"
$csc="$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
function Build-LinkInstaller($output,$flags,$zip){
    $opts=@('/nologo','/platform:x64','/target:winexe','/optimize+','/r:System.IO.Compression.dll','/r:Microsoft.CSharp.dll','/r:System.Web.Extensions.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll',"/out:$output","/res:$catalog,catalog",'Main.cs','Detect.cs','Ledger.cs','Install.cs')
    if($flags){$opts+="/define:$flags"}
    if($zip){$opts+="/res:$zip,payload"}
    & $csc @opts
    if($LASTEXITCODE){throw 'compile failed'}
}
function Write-LinkHash($name,$sha,$version){
    "$name|$sha|$version"|Add-Content $catalog -Encoding utf8
}
Get-Content catalog.txt | Set-Content $catalog -Encoding utf8
foreach($type in 'Link','Link-Dev'){
    $app="$dir/$type"
    Expand-Archive ../Link-Windows-0.5.1-preview.zip $app
    $ordinary=Get-Content "$app/使用说明.md" -Raw
    $ordinary=$ordinary.Replace('适用全新安装或旧独立文件版原目录升级。旧整合版需要先处理原扩展，不可直接将本包叠加到旧整合版目录充当纯文件版。安装器与 ZIP 二选一。','本版使用安装助手 0.6.2，双击安装器选择原目录更新，或选择独立空目录安装。').Replace('Link-体验.exe 使用独立的离线样本。','')
    Set-Content "$app/使用说明.md" $ordinary -Encoding utf8BOM
    Write-LinkHash '使用说明.md' (Get-FileHash "$app/使用说明.md").Hash '0.5'
    if($type -eq 'Link-Dev'){
        Expand-Archive ../Link-Dev-0.5.2-preview.zip "$dir/ext"
        Copy-Item ../Dev05/link-dev.exe,../Dev05/link-dev-host.exe "$dir/ext" -Force
        Copy-Item ../Dev05/使用说明.md "$dir/ext/Dev" -Force
        Copy-Item "$dir/ext/link-dev.exe","$dir/ext/link-dev-host.exe","$dir/ext/Dev" $app -Recurse
        foreach($exe in "link-dev.exe","link-dev-host.exe"){Write-LinkHash $exe (Get-FileHash "$app/$exe").Hash "0.5.2"}
        $guide="$app/Dev/使用说明.md"
        $body=Get-Content $guide -Raw
        $body=$body.Substring(0,$body.IndexOf('## 安装和卸载'))+"## 安装和卸载\n\n完整安装器已包含文件版和 Dev 组件。升级保留原目录。切换到普通版或卸载前请结清文件和任务并退出所有程序。扩展文档和 Skill 均位于 Dev 子目录。\n\n".Replace('\n',"$([Environment]::NewLine)")+ $body.Substring($body.IndexOf('Dev 复用配对身份'))
        $body=$body.Replace("skills/link-worker/SKILL.md","Dev/skills/link-worker/SKILL.md")
        Set-Content $guide $body -Encoding utf8BOM
    }
    if(Test-Path "$app/Dev/使用说明.md"){Write-LinkHash 'Dev\使用说明.md' (Get-FileHash "$app/Dev/使用说明.md").Hash '0.5'}
}
Build-LinkInstaller "$dir/Link-Maintenance.exe" 'MAINT' $null
foreach($type in 'Link','Link-Dev'){
    $app="$dir/$type"
    Copy-Item "$dir/Link-Maintenance.exe" $app
    $files=Get-ChildItem $app -Recurse -File|Where-Object Name -ne SHA256.txt|Sort-Object FullName
    $lines=foreach($f in $files){
        $rel=$f.FullName.Substring($app.Length+1)
        $sha=(Get-FileHash -LiteralPath $f.FullName).Hash
        $version=if($rel -like 'link-dev*.exe'){'0.5.2'}else{'0.5.1'}
        Write-LinkHash $rel $sha $version
        "$sha  $rel"
    }
    Set-Content "$app/SHA256.txt" $lines -Encoding utf8
    Write-LinkHash 'SHA256.txt' (Get-FileHash "$app/SHA256.txt").Hash '0.5'
    [IO.Compression.ZipFile]::CreateFromDirectory($app,"$app.zip")
}
# Both editions recognise both manifests, but only embed their own files.
foreach($type in 'Link','Link-Dev'){
    $flags=if($type -eq 'Link-Dev'){'DEV'}else{'FILES'}
    $path="../$type-Setup-0.6.2-preview.exe"
    Build-LinkInstaller $path $flags "$dir/$type.zip"
    if($Test){Build-LinkInstaller "obj/$type-fault.exe" "$flags,TEST" "$dir/$type.zip"}
    Get-FileHash $path|Format-List
}
Get-ChildItem ../Link*-Setup-0.6*-preview.exe | Sort-Object Name | ForEach-Object {
    (Get-FileHash $_.FullName).Hash+'  '+$_.Name
} | Set-Content SHA256.txt -Encoding utf8
}finally{Pop-Location}
