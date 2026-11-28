# Publish shadow-desk.exe for the Shadow PC (self-contained, win-x64).
# Copy the output folder to that desktop and set SHADOW_DESK_TOKEN before launch.
$ErrorActionPreference = "Stop"
$repo = Resolve-Path (Join-Path $PSScriptRoot "..\..")
$out = Join-Path $repo "artifacts\shadow-desk"
dotnet publish (Join-Path $PSScriptRoot "ShadowDesk.csproj") `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -o $out
Write-Host "Published to $out"
Write-Host "On Shadow: set SHADOW_DESK_TOKEN (32+ chars), then run shadow-desk.exe"
Write-Host "It prints http://house-victoria:8091 and does not add a firewall rule."
