param(
    [Parameter(Mandatory = $true)][string]$Name,
    [switch]$FromEnv,
    [switch]$Remove
)
$ErrorActionPreference = 'Stop'
if ($Name -notmatch '^[A-Z][A-Z0-9_]{2,63}$') { throw 'Недопустимое имя секрета' }
$root = Join-Path $env:LOCALAPPDATA 'Rawrter/Marketing'
$dir = Join-Path $root 'credentials'
New-Item -ItemType Directory -Force -Path $dir, (Join-Path $root 'backup') | Out-Null
$file = Join-Path $dir "$Name.dpapi"

function Restrict-Path([string]$Path) {
    # Доступ только текущему пользователю; наследие отключено.
    if (Test-Path -LiteralPath $Path -PathType Container) {
        & icacls.exe $Path /inheritance:r /grant:r "$($env:USERNAME):(OI)(CI)F" | Out-Null
    } else {
        & icacls.exe $Path /inheritance:r /grant:r "$($env:USERNAME):F" | Out-Null
    }
    if ($LASTEXITCODE -ne 0) { throw "icacls failed for $Path" }
}
Restrict-Path $root

if ($Remove) {
    if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file -Force }
    Write-Output "Секрет $Name удалён."
    exit 0
}
if ($FromEnv) {
    $value = [Environment]::GetEnvironmentVariable($Name, 'Process')
    if ([string]::IsNullOrEmpty($value)) { throw "Переменная $Name пуста" }
    $secure = ConvertTo-SecureString -String $value -AsPlainText -Force
} else {
    $secure = Read-Host "Значение $Name" -AsSecureString
}
$cipher = ConvertFrom-SecureString -SecureString $secure
Set-Content -LiteralPath $file -Value $cipher -Encoding ASCII -NoNewline
Restrict-Path $file
Write-Output "Секрет $Name сохранён (DPAPI, текущий пользователь)."
