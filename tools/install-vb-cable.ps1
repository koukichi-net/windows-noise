# CI のランナーに VB-CABLE を入れる。開発用の PC では公式のインストーラーを使うこと。
# VB-CABLE は VB-Audio のドネーションウェア(www.vb-cable.com)。
$ErrorActionPreference = 'Stop'
if (-not $env:CI) { throw 'このスクリプトは CI 専用です。' }

$directory = Join-Path $env:RUNNER_TEMP 'vbcable'
$zip = "$directory.zip"
Invoke-WebRequest 'https://download.vb-audio.com/Download_CABLE/VBCABLE_Driver_Pack45.zip' -OutFile $zip
Expand-Archive $zip $directory -Force

# ドライバーの発行元の確認画面が出ないよう、署名が正しいカタログの証明書を信頼する発行元に入れる。
foreach ($catalog in Get-ChildItem $directory -Filter *.cat) {
    $signature = Get-AuthenticodeSignature $catalog.FullName
    Write-Host "$($catalog.Name): $($signature.Status) $($signature.SignerCertificate.Subject)"
    if ($signature.Status -ne 'Valid') { continue }
    $store = [System.Security.Cryptography.X509Certificates.X509Store]::new('TrustedPublisher', 'LocalMachine')
    $store.Open('ReadWrite')
    $store.Add($signature.SignerCertificate)
    $store.Close()
}

Set-Service AudioEndpointBuilder -StartupType Automatic
Set-Service Audiosrv -StartupType Automatic
Start-Service AudioEndpointBuilder, Audiosrv
$process = Start-Process (Join-Path $directory 'VBCABLE_Setup_x64.exe') '-i', '-h' -PassThru
if (-not $process.WaitForExit(120000)) { $process.Kill(); Write-Warning 'インストーラーが時間内に終わりませんでした。' }

# デスクトップアプリのマイクの使用を許可する。
$consent = 'SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone'
foreach ($key in "HKLM:\$consent", "HKCU:\$consent", "HKCU:\$consent\NonPackaged") {
    New-Item $key -Force | Out-Null
    Set-ItemProperty $key Value Allow
}

for ($i = 0; $i -lt 30; $i++) {
    $devices = Get-PnpDevice -Class AudioEndpoint -Status OK -ErrorAction SilentlyContinue
    if ($devices.FriendlyName -match 'CABLE') { break }
    Start-Sleep 1
}
$devices | Format-Table FriendlyName, Status
