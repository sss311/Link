$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try{
  $win=New-Item -Force -ItemType Directory -Path obj\extension
  $src=New-Item -Force -ItemType Directory -Path obj\source
  $core=New-Item -Force -ItemType Directory -Path obj\source\core
  Copy-Item -Path link-dev.exe,使用说明.md,验收记录.md -Destination $win -Force
  Copy-Item -Path AgentGuide.md -Destination "$win\AGENTS.md" -Force
  Copy-Item -Path skills -Destination $win -Recurse -Force
  Copy-Item -Path *.cs,*.ps1,*.md,*.py -Destination $src -Force
  Copy-Item -Path skills -Destination $src -Recurse -Force
  $origin=if(Test-Path .\core){'.\core'}else{'..\v04'}
  foreach($name in 'Identity.cs','Devices.cs','Lan.cs','Store.cs'){Copy-Item -LiteralPath "$origin\$name" -Destination $core -Force}
  Add-Type -AssemblyName System.IO.Compression.FileSystem
  function Write-DevPackage($dir,$path){
    $dest=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot $path))
    $tmp=Join-Path $PSScriptRoot ('obj\'+[guid]::NewGuid().ToString('N')+'.zip')
    [IO.Compression.ZipFile]::CreateFromDirectory($dir.FullName,$tmp)
    $z=[IO.Compression.ZipFile]::OpenRead($tmp)
    try{
      foreach($item in $z.Entries){
        if(!$item.Name){continue}
        if($item.FullName -match '\.(dpapi|key|pair|sqlite3|pem|tmp)$'){throw 'unexpected file'}
        $stream=$item.Open()
        try{if((Get-FileHash -InputStream $stream).Hash -ne (Get-FileHash -LiteralPath (Join-Path $dir.FullName $item.FullName)).Hash){throw 'hash mismatch'}}
        finally{$stream.Dispose()}
        $item.FullName
      }
    }finally{$z.Dispose()}
    Copy-Item -LiteralPath $tmp -Destination $dest -Force
    Remove-Item -LiteralPath $tmp
    Get-FileHash $dest|Format-List
  }
  Write-DevPackage $win '..\Link-Dev-0.3.1-preview.zip'
  Write-DevPackage $src '..\Link-Dev-Source-0.3.1-preview.zip'
}finally{Pop-Location}
