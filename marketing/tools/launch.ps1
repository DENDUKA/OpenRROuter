param(
    [ValidateSet('mcp', 'health', 'probe', 'schedule', 'versions')][string]$Mode = 'mcp',
    [Parameter(ValueFromRemainingArguments = $true)][string[]]$Rest
)
$ErrorActionPreference = 'Stop'
$root = Join-Path $env:LOCALAPPDATA 'Rawrter/Marketing'
$python = Join-Path $root 'venv/Scripts/python.exe'

# Читающие ключи источников нужны адаптеру и проверкам. Ключ согласования
# сюда не попадает: он расшифровывается только отдельным approve.ps1.
$readCredentials = @(
    'YD_OAUTH_TOKEN','YD_METRIKA_TOKEN','ORR_GOOGLE_SHEETS_TOKEN',
    'ORR_WORDSTAT_KEY','ORR_WORDSTAT_FOLDER'
)
$scheduleCredentials = $readCredentials + @(
    'ORR_MARKETING_BOT_URL','ORR_MARKETING_BOT_INBOUND_TOKEN'
)
$names = if ($Mode -eq 'schedule') { $scheduleCredentials } else { $readCredentials }
foreach ($name in $names) {
    $file = Join-Path $root "credentials/$name.dpapi"
    if (Test-Path -LiteralPath $file) {
        $secure = Get-Content -LiteralPath $file -Raw | ConvertTo-SecureString
        [Environment]::SetEnvironmentVariable($name, [pscredential]::new('marketing', $secure).GetNetworkCredential().Password, 'Process')
    }
}

$script = switch ($Mode) {
    'mcp' { 'server.py' }
    'health' { 'workflow.py' }
    'probe' { 'probe.py' }
    'schedule' { 'schedule.py' }
    'versions' { 'versions.py' }
}
$arguments = @((Join-Path $PSScriptRoot $script))
if ($Mode -eq 'health') { $arguments += 'health' }
if ($Rest) { $arguments += $Rest }
& $python @arguments
exit $LASTEXITCODE
