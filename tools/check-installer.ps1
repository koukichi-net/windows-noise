# CI で、インストール、起動、上書き、アンインストールを確かめる。
# 既存のアプリと設定を消すので、手元の Windows では実行しないこと。
param([Parameter(Mandatory)] [string] $Setup)
$ErrorActionPreference = 'Stop'
if (-not $env:CI) { throw 'This script removes the installed app. Run it only in CI.' }

$folder = Join-Path $env:LOCALAPPDATA 'Programs\WindowsNoise'
$app = Join-Path $folder 'WindowsNoise.exe'
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'Windows Noise.lnk'

function Invoke-Setup([string] $file, [int] $expected = 0) {
    $process = Start-Process $file '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -PassThru -Wait
    if (($process.ExitCode -eq 0) -ne ($expected -eq 0)) { throw "$file ended with code $($process.ExitCode)" }
}

Invoke-Setup $Setup
if (-not (Test-Path $app)) { throw 'The app was not installed' }
if (-not (Test-Path $shortcut)) { throw 'The Start menu shortcut was not created' }
& "$PSScriptRoot/check-start.ps1" -App $app

# 上書きすると、前の版にしかないファイルは残らない。
Set-Content (Join-Path $folder 'old.dll') 'x'
Invoke-Setup $Setup
if (Test-Path (Join-Path $folder 'old.dll')) { throw 'A file of the previous version was left behind' }

# 動いている間は入れ替えない。
$process = Start-Process $app -PassThru
Start-Sleep 8
Invoke-Setup $Setup 1
if ($process.HasExited) { throw 'The running app was closed' }
$process.Kill(); $process.WaitForExit()

Invoke-Setup (Join-Path $folder 'unins000.exe')
foreach ($i in 1..20) { if (-not (Test-Path $folder)) { break }; Start-Sleep -Milliseconds 500 }
if (Test-Path $folder) { Get-ChildItem $folder -Recurse | Write-Host; throw 'Files were left after uninstalling' }
if (Test-Path $shortcut) { throw 'The shortcut was left after uninstalling' }
if (-not (Test-Path (Join-Path $env:LOCALAPPDATA 'WindowsNoise'))) { throw 'The settings were deleted without asking' }
Write-Host 'Install, start, update and uninstall succeeded.'
