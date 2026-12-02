$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$bundle = Join-Path $root 'dist\AudioPanel11'
$archive = Join-Path $root 'dist\AudioPanel11-2.6.1-portable-Windows11-x64.zip'

New-Item -ItemType Directory -Force -Path (Join-Path $root 'dist'), $bundle | Out-Null

dotnet publish (Join-Path $root 'src\AudioPanel11.csproj') `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:DebugType=None `
    -o $bundle

New-Item -ItemType Directory -Force -Path (Join-Path $bundle 'tools'), (Join-Path $bundle 'drivers') | Out-Null
Copy-Item (Join-Path $root 'third_party\SoundVolumeView-2.53\*') (Join-Path $bundle 'tools') -Recurse -Force
Copy-Item (Join-Path $root 'drivers\VBCABLE_Driver_Pack45.zip') (Join-Path $bundle 'drivers') -Force
Copy-Item (Join-Path $root 'README.md') $bundle -Force
Copy-Item (Join-Path $root 'THIRD-PARTY-NOTICES.md') $bundle -Force
Copy-Item (Join-Path $root 'docs\Manual-CloudTalk.pdf') $bundle -Force

Compress-Archive -Path $bundle -DestinationPath $archive -CompressionLevel Optimal -Force
Write-Host "Portable package created: $archive"
