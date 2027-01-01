# CI で、設定がまだない状態からアプリを起動できるかを確かめる。
# 既存の設定を消すので、手元の Windows では実行しないこと。
param([Parameter(Mandatory)] [string] $App)
$ErrorActionPreference = 'Stop'
if (-not $env:CI) { throw 'This script deletes the app settings. Run it only in CI.' }

$data = Join-Path $env:LOCALAPPDATA 'WindowsNoise'
Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue
$started = Get-Date
$process = Start-Process $App -PassThru
foreach ($i in 1..40) {
    Start-Sleep -Milliseconds 500
    $process.Refresh()
    if ($process.HasExited -or $process.MainWindowHandle -ne 0) { break }
}
if (-not $process.HasExited) { Start-Sleep 5; $process.Refresh() }
$failure = if ($process.HasExited) { 'The app exited with code 0x{0:X8}' -f $process.ExitCode }
    elseif ($process.MainWindowHandle -eq 0) { 'The main window did not appear' }
    elseif (-not $process.Responding) { 'The app is not responding' }
    elseif (Get-ChildItem (Join-Path $data 'logs') -ErrorAction SilentlyContinue | Select-String 'Unhandled' -Quiet) { 'The app reported an error' }
Write-Host "Window: $($process.MainWindowHandle) '$($process.MainWindowTitle)'"
if (-not $failure) {
    # エラーの表示だけの画面と区別するため、アプリの画面の部品があるかも調べる。
    Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'Navigation')
    if (-not $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)) { $failure = 'The navigation was not shown' }
}
if (-not $process.HasExited) { $process.Kill(); $process.WaitForExit() }
if ($failure) {
    Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = $started } -ErrorAction SilentlyContinue |
        Where-Object ProviderName -In '.NET Runtime', 'Application Error', 'Windows Error Reporting' |
        ForEach-Object { Write-Host "$($_.ProviderName): $($_.Message)" }
    Get-ChildItem (Join-Path $data 'logs') -ErrorAction SilentlyContinue | Get-Content | Write-Host
    throw $failure
}
