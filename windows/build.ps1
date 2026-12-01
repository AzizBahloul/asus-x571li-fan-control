# SPDX-License-Identifier: GPL-2.0-only
$ErrorActionPreference = 'Stop'
$project = $PSScriptRoot
$publish = Join-Path $project 'bin\win-x64\publish'
$dist = Join-Path $project 'dist'
$installer = Join-Path $dist 'ASUS-X571LI-Fan-Control-Setup-x64.exe'
New-Item -Path $dist -ItemType Directory -Force | Out-Null
dotnet publish (Join-Path $project 'AsusX571Fan.csproj') -c Release -r win-x64 --self-contained true -o $publish
if ($LASTEXITCODE -ne 0) { throw 'Windows build failed.' }

$assets = Get-Content (Join-Path $project 'obj\project.assets.json') -Raw | ConvertFrom-Json
$cache = $assets.packageFolders.PSObject.Properties.Name | Select-Object -First 1
$runtime = Get-Content (Join-Path $publish 'AsusX571Fan.runtimeconfig.json') -Raw | ConvertFrom-Json
$core = ($runtime.runtimeOptions.includedFrameworks | Where-Object Name -eq 'Microsoft.NETCore.App').Version
$desktop = ($runtime.runtimeOptions.includedFrameworks | Where-Object Name -eq 'Microsoft.WindowsDesktop.App').Version
Copy-Item (Join-Path $cache "microsoft.netcore.app.runtime.win-x64\$core\LICENSE.TXT") (Join-Path $publish 'DOTNET-LICENSE.txt')
Copy-Item (Join-Path $cache "microsoft.netcore.app.runtime.win-x64\$core\THIRD-PARTY-NOTICES.TXT") (Join-Path $publish 'DOTNET-THIRD-PARTY-NOTICES.txt')
Copy-Item (Join-Path $cache "microsoft.windowsdesktop.app.runtime.win-x64\$desktop\LICENSE") (Join-Path $publish 'DOTNET-DESKTOP-LICENSE.txt')

$nsis = Get-Command makensis.exe -ErrorAction SilentlyContinue
$compiler = if ($nsis) { $nsis.Source } else { "${env:ProgramFiles(x86)}\NSIS\makensis.exe" }
& $compiler "/DPAYLOAD_DIR=$publish" "/DOUTPUT_FILE=$installer" (Join-Path $project 'setup.nsi')
if ($LASTEXITCODE -ne 0) { throw 'Setup build failed.' }
$hash = (Get-FileHash $installer -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  $(Split-Path $installer -Leaf)" | Set-Content (Join-Path $dist 'SHA256SUMS.txt') -Encoding ascii
Write-Output $installer
