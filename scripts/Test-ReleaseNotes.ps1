[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Tag,

    [string]$Path = (Join-Path (Split-Path -Parent $PSScriptRoot) 'RELEASE-NOTES.md')
)

$ErrorActionPreference = 'Stop'

if (!(Test-Path -LiteralPath $Path -PathType Leaf)) {
    throw "Check in RELEASE-NOTES.md for $Tag before publishing."
}

$notes = [string](Get-Content -Raw -LiteralPath $Path)
if ([string]::IsNullOrWhiteSpace($notes) -or $notes.Length -gt 64KB) {
    throw 'Release notes must contain text and fit the 65,536-character limit in About.'
}

$visibleNotes = $notes -replace '(?s)<!--.*?-->', ''
$heading = ($visibleNotes -split '\r?\n', 2)[0].TrimEnd()
if ($heading -cne "# Loosey Launcher $Tag") {
    throw "Start RELEASE-NOTES.md with '# Loosey Launcher $Tag'."
}

$changeSections = [regex]::Matches($visibleNotes, '(?ms)^## (?:Added|Changed|Fixed)[ \t]*\r?\n(.*?)(?=^#{1,2} |\z)')
if (!($changeSections | Where-Object { $_.Groups[1].Value -match '(?m)^[-*+][ \t]+\S' })) {
    throw 'Include at least one user-facing bullet under Added, Changed, or Fixed in RELEASE-NOTES.md.'
}
