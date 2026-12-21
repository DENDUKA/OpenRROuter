param(
    [Parameter(ValueFromRemainingArguments = $true)][string[]]$Rest
)
# Отдельный CLI владельца для согласований. Не подключается как MCP-инструмент.
$ErrorActionPreference = 'Stop'
$root = Join-Path $env:LOCALAPPDATA 'Rawrter/Marketing'
$python = Join-Path $root 'venv/Scripts/python.exe'
$file = Join-Path $root 'credentials/ORR_MARKETING_APPROVAL_KEY.dpapi'
if (Test-Path -LiteralPath $file) {
    $secure = Get-Content -LiteralPath $file -Raw | ConvertTo-SecureString
    [Environment]::SetEnvironmentVariable('ORR_MARKETING_APPROVAL_KEY', [pscredential]::new('marketing', $secure).GetNetworkCredential().Password, 'Process')
}
& $python (Join-Path $PSScriptRoot 'approvals.py') @Rest
exit $LASTEXITCODE
