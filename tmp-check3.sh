#!/bin/bash
set -u
cat > /tmp/q2.js <<'JS'
const Database = require('/app/node_modules/better-sqlite3');
const db = new Database('/app/data/storage.sqlite', { readonly: true });
const q = (sql, ...a) => { try { return db.prepare(sql).all(...a); } catch (e) { return [{ error: e.message }]; } };

console.log('=== security-ish settings keys ===');
for (const r of q("select key, substr(value,1,120) v from key_value where key in ('customBannedSignals','autoDisableBannedAccounts','autoDisableBannedScope','probeCanDisable','cliCompatMode','cliFingerprint','cliFingerprints','defaultNewConnectionProxyEnabled','antigravityCredits','proxyFailOpen')")) console.log(JSON.stringify(r));

console.log('');
console.log('=== antigravity connection control fields ===');
for (const r of q("select max_concurrent, rate_limit_protection, quota_visible, proxy_enabled, per_key_proxy_enabled, group, priority, display_name, project_id, auth_type, substr(provider_specific_data,1,200) psd, substr(token_expires_at,1,30) tok_exp from provider_connections where provider='antigravity'")) console.log(JSON.stringify(r));

console.log('');
console.log('=== antigravity models published to ORR (billing) round-trip: node side combos ===');
for (const r of q("select key, substr(value,1,120) v from key_value where key like '%combo%' limit 10")) console.log(JSON.stringify(r));

console.log('');
console.log('=== key_value keys (names only) ===');
console.log(q("select key from key_value order by key").map(r=>r.key).join(', '));
JS
docker cp /tmp/q2.js omniroute:/tmp/q2.js >/dev/null
docker exec omniroute node /tmp/q2.js 2>&1 | head -60
docker exec omniroute rm -f /tmp/q2.js
