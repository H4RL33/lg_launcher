param(
    [string]$Launcher = (Join-Path $PSScriptRoot '..\build\Loosey Launcher.exe')
)

$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'This fixture requires an interactive Windows desktop with Windows Graphics Capture.' }

$exe = (Resolve-Path -LiteralPath $Launcher).Path
$reports = Join-Path $PSScriptRoot '..\.build-work\capture-smoke'
$run = (New-Item -ItemType Directory -Path (Join-Path $reports ([Guid]::NewGuid().ToString('N'))) -Force).FullName
$profile = (New-Item -ItemType Directory -Path (Join-Path $run 'profile')).FullName
$fixture = @{ UsageNoticeAccepted = $true }
Set-Content -LiteralPath (Join-Path $profile 'library.json') -Value (ConvertTo-Json -InputObject $fixture) -Encoding utf8

$report = Join-Path $run 'capture-report.txt'
$arguments = @('--verify-capture', ('"' + $profile + '"'), ('"' + $report + '"'))
$process = Start-Process -FilePath $exe -ArgumentList $arguments -PassThru
try {
    if (!$process.WaitForExit(60000)) {
        $process.Kill()
        $process.WaitForExit()
        throw "Capture smoke timed out. $run"
    }
    if (Test-Path -LiteralPath "$report.error.txt") { Get-Content -LiteralPath "$report.error.txt" }
    if ($process.ExitCode -ne 0 -or !(Test-Path -LiteralPath $report)) {
        throw "Capture smoke failed. $run"
    }
    Get-Content -LiteralPath $report
    Write-Output "Loosey Overlay capture verification passed. $run"
}
finally {
    $process.Dispose()
}
