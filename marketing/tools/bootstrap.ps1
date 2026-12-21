param(
    [switch]$RecreateApprovalKey
)
$ErrorActionPreference = 'Stop'
$root = Join-Path $env:LOCALAPPDATA 'Rawrter/Marketing'
$user = "$env:USERNAME"
$dirs = @('credentials','backups','reports','aggregates','drafts','approvals','logs','samples')
New-Item -ItemType Directory -Force -Path $root | Out-Null
foreach ($dir in $dirs) { New-Item -ItemType Directory -Force -Path (Join-Path $root $dir) | Out-Null }

# Доступ только текущему пользователю; наследование от родительской папки отключено.
& icacls.exe $root /inheritance:r /grant:r "${user}:(OI)(CI)F" | Out-Null
Get-ChildItem -LiteralPath $root -Force | ForEach-Object {
    & icacls.exe $_.FullName /reset | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "icacls /reset failed: $($_.FullName)" }
}

$keyFile = Join-Path $root 'credentials/ORR_MARKETING_APPROVAL_KEY.dpapi'
if ($RecreateApprovalKey -or -not (Test-Path -LiteralPath $keyFile)) {
    $bytes = New-Object byte[] 32
    [System.Security.Cryptography.RandomNumberGenerator]::Fill($bytes)
    $value = [Convert]::ToHexString($bytes)
    $env:ORR_MARKETING_APPROVAL_KEY = $value
    & pwsh -NoProfile -File (Join-Path $PSScriptRoot 'store_credential.ps1') -Name ORR_MARKETING_APPROVAL_KEY -FromEnv | Out-Null
    Remove-Item Env:ORR_MARKETING_APPROVAL_KEY -ErrorAction SilentlyContinue
    Remove-Variable value, bytes
}

$venvPython = Join-Path $root 'venv/Scripts/python.exe'
if (-not (Test-Path -LiteralPath $venvPython)) {
    python -m venv (Join-Path $root 'venv')
}
& $venvPython -m pip install --disable-pip-version-check -q -r (Join-Path $PSScriptRoot 'requirements.txt')

Write-Output "Состояние маркетинга готово: $root"
