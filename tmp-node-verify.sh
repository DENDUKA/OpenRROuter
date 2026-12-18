#!/bin/bash
# Post-deploy verification for the SUB-002 usage endpoint on the OmniRoute node.
# Run on the node itself. Read-only: only GETs against the local dashboard port.
set -u

TOKEN=$(grep '^ORR_NODE_TOKEN=' /opt/omniroute/repo/.env | cut -d= -f2- | tr -d '\r\n')
BASE="http://127.0.0.1:20131"

echo "token_len=${#TOKEN}"

echo
echo "=== 1. legacy contract must stay 200 ==="
for p in "/api/health" \
         "/api/integrations/providers/with-models" \
         "/api/integrations/providers/quota?includeInactive=false"; do
  code=$(curl -s -o /dev/null -w '%{http_code}' -H "Authorization: Bearer $TOKEN" "$BASE$p")
  printf '  %-58s %s\n' "$p" "$code"
done

echo
echo "=== 2. new usage endpoint: auth ==="
code=$(curl -s -o /dev/null -w '%{http_code}' "$BASE/api/integrations/usage?since=2026-12-01T00:00:00.000Z&until=2026-12-09T00:00:00.000Z&limit=10")
echo "  no token            -> $code (expect 401)"
code=$(curl -s -o /dev/null -w '%{http_code}' -H "Authorization: Bearer wrong-token" "$BASE/api/integrations/usage?since=2026-12-01T00:00:00.000Z&until=2026-12-09T00:00:00.000Z&limit=10")
echo "  wrong token         -> $code (expect 401)"
code=$(curl -s -o /dev/null -w '%{http_code}' -H "Authorization: Bearer $TOKEN" "$BASE/api/integrations/usage?since=x")
echo "  missing until       -> $code (expect 400)"

echo
echo "=== 3. usage payload shape ==="
BODY=$(curl -s -H "Authorization: Bearer $TOKEN" "$BASE/api/integrations/usage?since=2026-12-01T00:00:00.000Z&until=2026-12-09T23:59:59.000Z&limit=3")
echo "$BODY" | head -c 1200
echo

echo
echo "=== 4. machine_id filter: compare with raw DB ==="
DB=/opt/omniroute/repo/data/storage.sqlite
if [ -f "$DB" ]; then
  echo "  rows in window, ALL keys:"
  sqlite3 "$DB" "select count(*) from usage_history where timestamp > '2026-12-01T00:00:00.000Z' and timestamp <= '2026-12-09T23:59:59.000Z';"
  echo "  rows in window, orr-node keys only:"
  sqlite3 "$DB" "select count(*) from usage_history u join api_keys k on k.id = u.api_key_id where k.machine_id = 'orr-node' and u.timestamp > '2026-12-01T00:00:00.000Z' and u.timestamp <= '2026-12-09T23:59:59.000Z';"
  echo "  MiniMax connection f6934940-0aec-423b-9cff-4b394cfd27ec, orr-node only:"
  sqlite3 "$DB" "select count(*), sum(u.tokens_input+u.tokens_output+u.tokens_cache_read+u.tokens_cache_creation+u.tokens_reasoning) from usage_history u join api_keys k on k.id = u.api_key_id where k.machine_id='orr-node' and u.connection_id='f6934940-0aec-423b-9cff-4b394cfd27ec' and u.timestamp > '2026-12-01T00:00:00.000Z' and u.timestamp <= '2026-12-09T23:59:59.000Z';"
else
  echo "  DB not found at $DB"
fi

echo
echo "=== 5. half-open window: since must be exclusive ==="
BODY2=$(curl -s -H "Authorization: Bearer $TOKEN" "$BASE/api/integrations/usage?since=2026-12-08T00:00:00.000Z&until=2026-12-08T00:00:00.000Z&limit=10")
echo "  since == until      -> $(echo "$BODY2" | head -c 200)"

echo
echo "=== 6. paging: fullPage + nextSince ==="
BODY3=$(curl -s -H "Authorization: Bearer $TOKEN" "$BASE/api/integrations/usage?since=2026-12-01T00:00:00.000Z&until=2026-12-09T23:59:59.000Z&limit=2")
echo "  limit=2             -> $(echo "$BODY3" | grep -o '"fullPage":[a-z]*') $(echo "$BODY3" | grep -o '"nextSince":"[^"]*"')"
