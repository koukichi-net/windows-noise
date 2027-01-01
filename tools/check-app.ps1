# CI でアプリを起動し、各画面の画像を撮り、負荷を測る。VB-CABLE が入っていることが前提。
# 既存の設定を上書きするので、手元の Windows では実行しないこと。
param(
    [Parameter(Mandatory)] [string] $App,
    [Parameter(Mandatory)] [string] $OutDir
)
$ErrorActionPreference = 'Stop'
if (-not $env:CI) { throw 'This script overwrites the app settings. Run it only in CI.' }

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing, System.Windows.Forms
Add-Type -Namespace Native -Name Window -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int height, uint flags);
[DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
[DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
public struct RECT { public int L, T, R, B; }
'@
$null = New-Item -ItemType Directory -Force $OutDir
$data = Join-Path $env:LOCALAPPDATA 'WindowsNoise'
$uia = [System.Windows.Automation.AutomationElement]
$scope = [System.Windows.Automation.TreeScope]

function Write-Settings([hashtable] $settings) {
    $null = New-Item -ItemType Directory -Force $data
    $settings.closeToTray = $false
    $settings | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $data 'settings.json') -Encoding utf8
}

function Start-App {
    $process = Start-Process $App -PassThru
    foreach ($i in 1..60) {
        Start-Sleep -Milliseconds 500
        $process.Refresh()
        if ($process.HasExited) { throw "The app exited with code $($process.ExitCode)" }
        if ($process.MainWindowHandle -ne 0) { break }
    }
    if ($process.MainWindowHandle -eq 0) { throw 'The main window did not appear' }
    Start-Sleep 3
    $process
}

function Stop-App($process) {
    if ($process.HasExited) { throw "The app exited with code $($process.ExitCode)" }
    $null = $process.CloseMainWindow()
    if (-not $process.WaitForExit(15000)) { $process.Kill(); throw 'The app did not close' }
    if ($process.ExitCode -ne 0) { throw "The app closed with code $($process.ExitCode)" }
}

function Find($root, [string] $name) {
    $condition = New-Object System.Windows.Automation.PropertyCondition($uia::NameProperty, $name)
    foreach ($i in 1..10) {
        $element = $root.FindFirst($scope::Descendants, $condition)
        if ($element) { return $element }
        Start-Sleep -Milliseconds 300
    }
    throw "Element not found: $name"
}

function Save-Window($handle, [string] $name) {
    Start-Sleep -Milliseconds 800
    $r = New-Object Native.Window+RECT
    $null = [Native.Window]::GetWindowRect($handle, [ref] $r)
    $bitmap = New-Object System.Drawing.Bitmap(($r.R - $r.L), ($r.B - $r.T))
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $graphics.CopyFromScreen($r.L, $r.T, 0, 0, $bitmap.Size)
    $bitmap.Save((Join-Path $OutDir "$name.png"))
    $graphics.Dispose(); $bitmap.Dispose()
}

function Select-Page($root, [string] $name) {
    $item = Find $root $name
    $item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
}

# 縦にスクロールできる領域を最後まで送る。
function Move-ToEnd($root) {
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        $uia::IsScrollPatternAvailableProperty, $true)
    $moved = $false
    foreach ($element in $root.FindAll($scope::Descendants, $condition)) {
        $pattern = $element.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
        if ($pattern.Current.VerticallyScrollable) { $pattern.SetScrollPercent(-1, 100); $moved = $true }
    }
    $moved
}

function Measure-Cpu($process, [string] $label, [double] $limit) {
    $process.Refresh(); $before = $process.TotalProcessorTime; $clock = [Diagnostics.Stopwatch]::StartNew()
    Start-Sleep 20
    $process.Refresh(); $percent = ($process.TotalProcessorTime - $before).TotalSeconds / $clock.Elapsed.TotalSeconds * 100
    $line = '{0}: CPU {1:0.00} % of one core (limit {2} %), private memory {3:0} MB, working set {4:0} MB' -f `
        $label, $percent, $limit, ($process.PrivateMemorySize64 / 1MB), ($process.WorkingSet64 / 1MB)
    Write-Host $line
    Add-Content (Join-Path $OutDir 'load.txt') $line
    if ($percent -gt $limit) { throw "$label uses too much CPU" }
}

function Show-Log { Get-ChildItem (Join-Path $data 'logs') -ErrorAction SilentlyContinue | Get-Content | Write-Host }

try {
    # 初回の手引き(日本語、ダーク)
    Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue
    Write-Settings @{ language = 'ja-JP'; theme = 'Dark' }
    $process = Start-App
    Save-Window $process.MainWindowHandle 'guide-ja-dark'
    Stop-App $process

    # 各画面
    $sets = @(
        @{ tag = 'ja-dark'; language = 'ja-JP'; theme = 'Dark'; w = 1020; h = 740; pages = @('ホーム', '詳細調整', 'デバイス', '設定'); test = 'テスト送信(3 秒)' },
        @{ tag = 'en-light'; language = 'en-US'; theme = 'Light'; w = 1020; h = 740; pages = @('Home', 'Advanced', 'Devices', 'Settings'); test = 'Test transmission (3 s)' },
        @{ tag = 'ja-narrow'; language = 'ja-JP'; theme = 'Light'; w = 480; h = 740; pages = @(); test = 'テスト送信(3 秒)' }
    )
    foreach ($set in $sets) {
        Write-Settings @{
            language = $set.language; theme = $set.theme; guideShown = $true; autoStart = $true
            preset = 'vehicle'; parameters = @{ keying = 'PttHold' }
        }
        $process = Start-App
        $handle = $process.MainWindowHandle
        $null = [Native.Window]::SetWindowPos($handle, [IntPtr]::Zero, 0, 0, $set.w, $set.h, 0x40)
        Start-Sleep 1
        $root = $uia::FromHandle($handle)
        foreach ($page in $set.pages) {
            Select-Page $root $page
            $name = "$($set.tag)-$([array]::IndexOf($set.pages, $page))"
            Save-Window $handle $name
            if (Move-ToEnd $root) { Save-Window $handle "$name-end" }
        }
        if ($set.pages) { Select-Page $root $set.pages[0]; Start-Sleep 1 }
        (Find $root $set.test).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Start-Sleep 1
        Save-Window $handle "$($set.tag)-transmitting"
        Stop-App $process
    }

    # 最小化してトレイに入れたときの負荷。待機中と、ずっと送信しているとき。
    foreach ($case in @(@{ label = 'idle, in tray'; keying = 'PttHold'; limit = 1 }, @{ label = 'transmitting, in tray'; keying = 'Always'; limit = 3 })) {
        Write-Settings @{ language = 'en-US'; guideShown = $true; autoStart = $true; parameters = @{ keying = $case.keying } }
        $process = Start-App
        $handle = $process.MainWindowHandle
        $uia::FromHandle($handle).GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).SetWindowVisualState('Minimized')
        Start-Sleep 15
        if ([Native.Window]::IsWindowVisible($handle)) { throw 'The window was not hidden when minimized' }
        Measure-Cpu $process $case.label $case.limit

        # 2 つ目を起動すると、最初のウィンドウが戻り、2 つ目は終わる。
        $second = Start-Process $App -PassThru
        if (-not $second.WaitForExit(15000)) { $second.Kill(); throw 'The second instance kept running' }
        Start-Sleep 2
        if (-not [Native.Window]::IsWindowVisible($handle)) { throw 'The window did not come back' }
        Stop-App $process
    }

    # 他局の声のフレーズを、起動のたびに全部読み込めていること。
    $phrases = @(Get-ChildItem (Join-Path (Split-Path $App) 'phrases') -Filter *.wav).Count
    $loads = @(Get-ChildItem (Join-Path $data 'logs') | Select-String 'phrases' | ForEach-Object Line)
    if ($phrases -eq 0 -or -not $loads -or ($loads -notmatch " Phrases: $phrases$")) { throw 'The phrases were not loaded' }
}
finally {
    Show-Log
}
