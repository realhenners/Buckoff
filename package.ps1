# Builds everything a release needs into dist: the installer, and a zip for people who don't want to install.
param([ValidateSet('Release', 'Debug')][string]$Configuration = 'Release')
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$version = ([xml](Get-Content Buckoff.csproj)).SelectSingleNode('//Version').InnerText
$name = "Buckoff-$version"
$app = "$PSScriptRoot\dist\$name"

function Build { dotnet @args -v q --nologo; if ($LASTEXITCODE) { throw "dotnet $($args[0]) failed." } }

if (Test-Path dist) { Remove-Item dist -Recurse -Force }
Build publish Buckoff.csproj -c Release -r win-x64 --self-contained true "-p:PublishDir=$app\"
Build build installer\Installer.csproj -c $Configuration "-p:Version=$version" "-p:OutDir=$PSScriptRoot\dist\uninstaller\"
Copy-Item dist\uninstaller\Uninstall.exe $app
# .NET is included, so its licences have to be too.
$dotnet = Split-Path (Get-Command dotnet).Source
Copy-Item "$dotnet\LICENSE.txt" "$app\DOTNET-LICENSE.txt"
Copy-Item "$dotnet\ThirdPartyNotices.txt" "$app\DOTNET-ThirdPartyNotices.txt"

Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($app, "$PSScriptRoot\dist\payload.zip", 'Optimal', $false)
Build build installer\Installer.csproj -c $Configuration "-p:Version=$version" "-p:Payload=$PSScriptRoot\dist\payload.zip" "-p:OutDir=$PSScriptRoot\dist\installer\"
Copy-Item dist\installer\Buckoff-Setup.exe "dist\Buckoff-Setup-$version.exe"

# Run without installing, so it has no use for the uninstaller.
Remove-Item "$app\Uninstall.exe"
[IO.Compression.ZipFile]::CreateFromDirectory($app, "$PSScriptRoot\dist\$name-portable.zip", 'Optimal', $true)
Remove-Item dist\uninstaller, dist\installer, dist\payload.zip, $app -Recurse -Force
Get-ChildItem dist | ForEach-Object { "$($_.Name)  $([math]::Round($_.Length / 1MB)) MB" }
