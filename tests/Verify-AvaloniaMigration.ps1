param(
    [string]$Launcher = (Join-Path $PSScriptRoot '..\build\Loosey Launcher.exe'),
    [string]$ExistingLibrary,
    [string]$PortraitSample,
    [switch]$ModsOnly,
    [switch]$WebOnly,
    [switch]$TransfersOnly,
    [switch]$ArchivesOnly,
    [switch]$LibrariesOnly,
    [switch]$HomeRowOnly,
    [switch]$RawgOnly,
    [switch]$ProfileLinksOnly,
    [switch]$AppearanceOnly,
    [switch]$WindowsAppsOnly,
    [switch]$ArtworkOnly,
    [switch]$AudioOnly,
    [switch]$CollectionRulesOnly,
    [switch]$QbittorrentOnly,
    [switch]$NotificationsOnly,
    [switch]$SocialOnly,
    [string]$CaptureOriginal
)

$ErrorActionPreference = 'Stop'
if ($CaptureOriginal -and !$SocialOnly) { throw '-CaptureOriginal requires -SocialOnly.' }
$reports = New-Item -ItemType Directory -Path (Join-Path $PSScriptRoot '..\.build-work\smoke') -Force
$run = Join-Path $reports.FullName ([Guid]::NewGuid().ToString('N'))
$fixture = Join-Path $run 'legacy-library'
$custom = Join-Path $fixture 'artwork\custom'
New-Item -ItemType Directory -Path $custom -Force | Out-Null
$exe = (Resolve-Path -LiteralPath $Launcher).Path
$artworkId = '94144886e22a4c8f8b32b5a782a4b7bc'
Copy-Item -LiteralPath (Join-Path $PSScriptRoot '..\assets\welcome.jpg') -Destination (Join-Path $custom "$artworkId.img")
$audioSamples = New-Item -ItemType Directory -Path (Join-Path $fixture 'theme-audio-samples')
Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'fixtures\theme-audio') -File | ForEach-Object {
    Copy-Item -LiteralPath $_.FullName -Destination $audioSamples.FullName
}
$portraits = (New-Item -ItemType Directory -Path (Join-Path $fixture 'artwork\portraits')).FullName
if (!$PortraitSample) { $PortraitSample = Join-Path $PSScriptRoot '..\assets\welcome.jpg' }
Copy-Item -LiteralPath $PortraitSample -Destination (Join-Path $portraits '2380050.jpg')
$samples = (New-Item -ItemType Directory -Path (Join-Path $run 'portrait-samples')).FullName
foreach ($appId in @(620, 1623730, 3489700)) {
    $sample = Join-Path (Split-Path -Parent $PortraitSample) "$appId.jpg"
    if (!(Test-Path -LiteralPath $sample)) { $sample = $PortraitSample }
    Copy-Item -LiteralPath $sample -Destination (Join-Path $samples "$appId.jpg")
}
New-Item -ItemType File -Path (Join-Path $fixture 'New Discovery.exe'), (Join-Path $fixture 'Ignored.exe') | Out-Null
$lastPlayed = [DateTimeOffset]::UtcNow.AddDays(-7).ToUnixTimeMilliseconds()
$legacy = @{
    UsageNoticeAccepted = $true
    Preferences = @{ InterfaceFont = 'Segoe UI'; StartMinimised = $true; CloseToTray = $true; CloseWhenGameLaunched = $true; UpdateFeedUrl = 'https://example.net/releases/latest.json' }
    Folder = $fixture
    Collections = @(@{ Id = 'retro'; Name = 'Retro' }, @{ Id = 'racing'; Name = 'Driving'; GenreFilters = @('Racing') })
    IgnoredPaths = @((Join-Path $fixture 'Ignored.exe'))
    Games = @(
        @{ Id = 'manual'; Title = 'Legacy Game'; Path = (Join-Path $fixture 'Legacy.exe'); Arguments = '--windowed'; SteamId = 2380050; PlaySeconds = 4199; LastPlayedUtc = "/Date($lastPlayed)/"; CollectionIds = @('retro'); CustomArtworkId = $artworkId; ArtworkPosition = @{ X = 0.71; Y = 0.39; Zoom = 2.4 }; Genres = @('Racing', 'Simulation'); ManualGenres = $true },
        @{ Id = 'prezoom'; Title = 'Before Zoom'; Path = (Join-Path $fixture 'Before.exe'); ArtworkPosition = @{ X = 0.67; Y = 0.29 } }
    )
}
if ($CaptureOriginal) {
    $source = Get-Item -LiteralPath $CaptureOriginal
    if ($source.PSIsContainer -or $source.Extension -ine '.png') { throw 'Use the PNG original from the game capture fixture.' }
    Copy-Item -LiteralPath $source.FullName -Destination (Join-Path $run 'capture-original.png')
    $legacy.Games[0].Title = 'Orbit Range'
}
Set-Content -LiteralPath (Join-Path $fixture 'library.json') -Value (ConvertTo-Json -InputObject $legacy -Depth 8) -Encoding Ascii

function Test-Library([string]$Data, [string]$Mode, [string]$Preview) {
    $before = (Get-FileHash -LiteralPath (Join-Path $Data 'library.json')).Hash
    $timeoutSeconds = if ($Mode -eq '--verify-migration') { 240 } else { 45 }
    $report = "$Preview.error.txt"
    Write-Output "Running $Mode (timeout: ${timeoutSeconds}s)."
    $process = Start-Process -FilePath $exe -ArgumentList @($Mode, ('"' + $Data + '"'), ('"' + $Preview + '"')) -PassThru -WindowStyle Hidden
    if (!$process.WaitForExit($timeoutSeconds * 1000)) {
        if (!$process.HasExited) { $process.Kill(); $process.WaitForExit() }
        if (Test-Path -LiteralPath $report) { Get-Content -LiteralPath $report }
        $captures = @(Get-ChildItem -LiteralPath (Split-Path -Parent $Preview) -Filter '*.png' -File |
            Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 5 -ExpandProperty Name)
        throw "Avalonia $Mode timed out after ${timeoutSeconds}s. Recent captures: $($captures -join ', ')."
    }
    if ($process.ExitCode -ne 0) {
        if (Test-Path -LiteralPath $report) { Get-Content -LiteralPath $report }
        throw "Avalonia $Mode exited with $($process.ExitCode)."
    }
    if (!(Test-Path -LiteralPath $Preview)) { throw 'The Avalonia launcher did not render a screenshot.' }
    if ($Mode -eq '--verify-existing' -and $before -ne (Get-FileHash -LiteralPath (Join-Path $Data 'library.json')).Hash) {
        throw 'Opening the legacy data changed the library file.'
    }
}

if ($WindowsAppsOnly) {
    Test-Library $fixture '--verify-windows-apps' (Join-Path $run 'windows-apps.png')
    Write-Output "Windows app verification passed. $run"
    return
}

if ($AppearanceOnly) {
    Test-Library $fixture '--verify-appearance' (Join-Path $run 'appearance.png')
    Write-Output "Appearance verification passed. $run"
    return
}

if ($ProfileLinksOnly) {
    Test-Library $fixture '--verify-profile-links' (Join-Path $run 'profile-links.png')
    Write-Output "Profile community links verification passed. $run"
    return
}

if ($RawgOnly) {
    Test-Library $fixture '--verify-rawg' (Join-Path $run 'rawg.png')
    Write-Output "RAWG metadata verification passed. $run"
    return
}

if ($HomeRowOnly) {
    Test-Library $fixture '--verify-home-row' (Join-Path $run 'home-first-row.png')
    Write-Output "Home first row verification passed. $run"
    return
}

if ($AudioOnly) {
    Test-Library $fixture '--verify-audio' (Join-Path $run 'volume.png')
    Write-Output "Audio controls verification passed. $run"
    return
}

if ($CollectionRulesOnly) {
    Test-Library $fixture '--verify-collection-rules' (Join-Path $run 'scale-rules.png')
    Write-Output "Collection rule verification passed. $run"
    return
}

if ($ArtworkOnly) {
    Test-Library $fixture '--verify-artwork' (Join-Path $run 'artwork-settings.png')
    Write-Output "Artwork optimization verification passed. $run"
    return
}

if ($LibrariesOnly) {
    Test-Library $fixture '--verify-libraries' (Join-Path $run 'libraries.png')
    Write-Output "Library management verification passed. $run"
    return
}

if ($SocialOnly) {
    Test-Library $fixture '--verify-social' (Join-Path $run 'social.png')
    Write-Output "Social Tools verification passed. $run"
    return
}

if ($TransfersOnly) {
    Test-Library $fixture '--verify-transfers' (Join-Path $run 'transfers.png')
    Test-Library $fixture '--verify-transfer-reopen' (Join-Path $run 'transfer-reopen.png')
    Write-Output "Transfer and relaunch verification passed. $run"
    return
}

if ($ArchivesOnly) {
    Test-Library $fixture '--verify-archives' (Join-Path $run 'archives.png')
    Write-Output "Game archive verification passed. $run"
    return
}

if ($QbittorrentOnly) {
    Test-Library $fixture '--verify-qbittorrent' (Join-Path $run 'qbittorrent.png')
    Write-Output "qBittorrent verification passed. $run"
    return
}

if ($NotificationsOnly) {
    Test-Library $fixture '--verify-notifications' (Join-Path $run 'notifications.png')
    Write-Output "Notification verification passed. $run"
    return
}

if ($WebOnly) {
    Test-Library $fixture '--verify-web' (Join-Path $run 'web.png')
    Write-Output "Web UI verification passed. $run"
    return
}

if ($ModsOnly) {
    Test-Library $fixture '--verify-mods-ui' (Join-Path $run 'mods.png')
    Write-Output "Mods UI verification passed. $run"
    return
}

$readOnlyPreview = Join-Path $run 'legacy-read-only.png'
Test-Library $fixture '--verify-existing' $readOnlyPreview
$preview = Join-Path $run 'legacy.png'
Test-Library $fixture '--verify-migration' $preview
$saved = Get-Content -LiteralPath (Join-Path $fixture 'library.json') -Raw | ConvertFrom-Json
if (!$saved.Preferences.StartMinimised -or !$saved.Preferences.CloseToTray -or !$saved.Preferences.CloseWhenGameLaunched -or
    'Racing' -notin ($saved.Games | Where-Object Id -EQ 'manual').Genres -or
    'Racing' -notin ($saved.Collections | Where-Object Id -EQ 'racing').GenreFilters) {
    throw 'Game genres, a dynamic collection, or app behaviour settings were lost when the library was saved.'
}
if ($saved.Preferences.PSObject.Properties['UpdateFeedUrl']) {
    throw 'The obsolete custom update feed survived the settings save.'
}
Write-Output "Legacy migration and save round-trip passed. $preview"

if (!$saved.Preferences.DisableHardwareRendering) {
    throw 'The software rendering preference was not saved for the next launch.'
}
$softwarePreview = Join-Path $run 'app-behaviour-software.png'
Test-Library $fixture '--verify-existing' $softwarePreview
Write-Output "Software rendering startup passed. $softwarePreview"

if ($ExistingLibrary) {
    $copy = Join-Path $run 'existing-library'
    New-Item -ItemType Directory -Path $copy | Out-Null
    try {
        foreach ($item in @('library.json', 'library.json.bak', 'artwork')) {
            $source = Join-Path $ExistingLibrary $item
            if (Test-Path -LiteralPath $source) { Copy-Item -LiteralPath $source -Destination $copy -Recurse }
        }
        $preview = Join-Path $run 'existing.png'
        Test-Library $copy '--verify-existing' $preview
        Write-Output "Existing library copy opened without a write. $preview"
    } finally {
        $resolvedCopy = (Resolve-Path -LiteralPath $copy).Path
        $resolvedRun = (Resolve-Path -LiteralPath $run).Path
        if ([IO.Path]::GetDirectoryName($resolvedCopy) -eq $resolvedRun) {
            Remove-Item -LiteralPath $resolvedCopy -Recurse -Force
        }
    }
}
