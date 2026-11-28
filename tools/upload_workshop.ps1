param(
    [string]$SteamUser,
    [string]$SteamCmd = ""
)

$ErrorActionPreference = "Stop"
$Root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$VdfTemplate = Join-Path $Root "workshop\ai_bridge.vdf"
$Vdf = Join-Path $Root "workshop\ai_bridge.local.vdf"
$ContentFolder = (Resolve-Path (Join-Path $Root "workshop\content")).Path
$ReleaseDll = Join-Path $Root "bin\Release\netstandard2.1\AIBridge.dll"
$PackageDll = Join-Path $Root "workshop\content\AIBridge.dll"
$ReleaseManifest = Join-Path $Root "manifest.xml"
$PackageManifest = Join-Path $Root "workshop\content\manifest.xml"
$Preview = Join-Path $Root "workshop\content\preview.png"

if ([string]::IsNullOrWhiteSpace($SteamCmd)) {
    $SteamCmdCommand = Get-Command "steamcmd.exe" -ErrorAction SilentlyContinue
    if ($null -eq $SteamCmdCommand) {
        throw "steamcmd.exe was not found in PATH. Install SteamCMD or pass -SteamCmd with its full path."
    }
    $SteamCmd = $SteamCmdCommand.Source
}

foreach ($Path in @($SteamCmd, $VdfTemplate, $ReleaseDll, $PackageDll, $ReleaseManifest, $PackageManifest, $Preview)) {
    if (-not (Test-Path $Path -PathType Leaf)) { throw "Required file is missing: $Path" }
}
if ((Get-FileHash $ReleaseDll).Hash -ne (Get-FileHash $PackageDll).Hash) {
    throw "Workshop DLL is stale. Rebuild and copy it to workshop/content before uploading."
}
if ((Get-FileHash $ReleaseManifest).Hash -ne (Get-FileHash $PackageManifest).Hash) {
    throw "Workshop manifest is stale. Copy the current manifest.xml before uploading."
}
if ([string]::IsNullOrWhiteSpace($SteamUser)) {
    $SteamUser = Read-Host "Steam username (not your password)"
}
if ([string]::IsNullOrWhiteSpace($SteamUser)) { throw "Steam username is required." }

# Keep machine-specific paths and the assigned Workshop id out of version control.
$PublishedId = "0"
if (Test-Path $Vdf -PathType Leaf) {
    $ExistingVdf = [System.IO.File]::ReadAllText($Vdf)
    $IdMatch = [regex]::Match($ExistingVdf, '"publishedfileid"\s+"(\d+)"')
    if ($IdMatch.Success) { $PublishedId = $IdMatch.Groups[1].Value }
}
$VdfText = [System.IO.File]::ReadAllText($VdfTemplate)
$VdfText = $VdfText.Replace("__CONTENT_FOLDER__", $ContentFolder.Replace("\", "\\"))
$VdfText = $VdfText.Replace("__PREVIEW_FILE__", $Preview.Replace("\", "\\"))
$VdfText = [regex]::Replace($VdfText, '("publishedfileid"\s+")[^"]*(")', "`$1$PublishedId`$2")
[System.IO.File]::WriteAllText($Vdf, $VdfText, [System.Text.UTF8Encoding]::new($false))

Write-Host "Package hashes match. steamcmd will prompt for your password and Steam Guard code." -ForegroundColor Cyan
Write-Host "Credentials are handled only by steamcmd and are not stored by this script."
& $SteamCmd +login $SteamUser +workshop_build_item $Vdf +quit
if ($LASTEXITCODE -ne 0) { throw "steamcmd failed with exit code $LASTEXITCODE. Review the output above." }

Write-Host "Upload command completed. Verify the new publishedfileid in workshop/ai_bridge.local.vdf and the Steam Workshop page." -ForegroundColor Green
Write-Host "Keep the item private until developer verification and the clean-subscription test are complete."
