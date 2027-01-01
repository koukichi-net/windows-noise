# dotnet publish の出力からインストーラーを作る。Inno Setup 6 が必要。
param(
    [Parameter(Mandatory)] [string] $Source,
    [Parameter(Mandatory)] [string] $OutDir
)
$ErrorActionPreference = 'Stop'
$iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
if (-not (Test-Path $iscc)) {
    if (-not $env:CI) { throw 'Inno Setup 6 を入れてください(https://jrsoftware.org/isinfo.php)。' }
    choco install innosetup --no-progress -y
}
$root = Split-Path $PSScriptRoot
$version = ([xml](Get-Content "$root/Directory.Build.props")).Project.PropertyGroup.Version
$null = New-Item -ItemType Directory -Force $OutDir
& $iscc /Qp "/DAppVersion=$version" "/DSource=$(Resolve-Path $Source)" "/O$(Resolve-Path $OutDir)" "$root/installer/WindowsNoise.iss"
if ($LASTEXITCODE -ne 0) { throw 'The installer could not be built' }
Get-ChildItem $OutDir | Format-Table Name, Length
