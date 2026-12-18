#!/bin/bash
set -u
cat > /tmp/q3.js <<'JS'
const Database = require('/app/node_modules/better-sqlite3');
const db = new Database('/app/data/storage.sqlite', { readonly: true });
const one = (sql) => { try { const r = db.prepare(sql).get(); return r ? (r.v ?? r) : null; } catch (e) { return 'ERR ' + e.message; } };
const keys = ['customBannedSignals','autoDisableBannedAccounts','autoDisableBannedScope','probeCanDisable','cliCompatMode','cliFingerprints','defaultNewConnectionProxyEnabled','antigravityCredits','proxyFailOpen'];
out = {};
for (const k of keys) out[k] = one("select value v from key_value where key = ?".replace('?', "'" + k + "'"));
console.log(JSON.stringify(out, null, 1));
console.log('antigravityConn:', JSON.stringify(one("select json_object('max_concurrent',max_concurrent,'proxy_enabled',proxy_enabled,'per_key_proxy_enabled',per_key_proxy_enabled,'quota_visible',quota_visible,'project_id',project_id,'auth_type',auth_type,'provider_specific_data',substr(provider_specific_data,1,300)) v from provider_connections where provider='antigravity'")));
JS
docker cp /tmp/q3.js omniroute:/tmp/q3.js >/dev/null
docker exec omniroute node /tmp/q3.js 2>&1 | head -40
