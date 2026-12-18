#!/bin/bash
set -u
echo "=== oauth dynamic route: import-token present? ==="
docker exec omniroute sh -c 'ls /app/.build/next/server/app/api/oauth/\[provider\] 2>/dev/null; find /app/.build/next/server/app/api/oauth -maxdepth 3 -name "*import-token*" 2>/dev/null | head'
echo
echo "=== bundle: import-token string ==="
docker exec omniroute sh -c 'grep -rlo "import-token" /app/.build/next/server 2>/dev/null | head -5'
echo
echo "=== bundle: agy provider id / ACP transport ==="
docker exec omniroute sh -c 'grep -rlo "\"agy\"" /app/.build/next/server 2>/dev/null | head -5'
docker exec omniroute sh -c 'grep -rlo "AGY_CLI_TRANSPORT" /app/.build/next/server 2>/dev/null | head -5; echo "(empty = ACP not in this build)"'
echo
echo "=== bundle: CLI_COMPAT_ANTIGRAVITY context ==="
docker exec omniroute sh -c 'grep -o "CLI_COMPAT_ANTIGRAVITY" /app/.build/next/server/chunks/36350.js | head -2'
echo
echo "=== bundle: antigravity ban phrases ==="
docker exec omniroute sh -c 'grep -o "this service has been disabled in this account[^\"]*" /app/.build/next/server/chunks/*.js 2>/dev/null | sort -u | head -5'
echo
echo "=== proxy fail-open setting ==="
docker exec omniroute sh -c 'grep -o "PROXY_FAIL_OPEN" /app/.build/next/server/chunks/*.js 2>/dev/null | sort -u | head -3'
