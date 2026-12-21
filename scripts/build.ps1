# Build the self-contained single-file exe: dist\Win11DynamicIsland.exe
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
dotnet publish "$root\src\Win11DynamicIsland\Win11DynamicIsland.csproj" -c Release -r win-x64 -o "$root\dist"
if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE)" }
Copy-Item "$PSScriptRoot\install.cmd" "$root\dist" -Force
Write-Host "Done: $root\dist\Win11DynamicIsland.exe"