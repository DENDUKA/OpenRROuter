# Single-host Docker Compose deployment (dev)

Runs the full stack — ApiGateway, AuthService, BillingService, ControlPlane,
CollectorService, WebApp, Postgres, Seq, and the f9router node (`Inc64/F9Router`
fork) — on one host via Docker Compose. `compose.yml` is the **dev** single-host
topology. There is also a k8s/Kustomize/ArgoCD setup under `infra/`.

## Production variant (`compose.prod.yml`)

The prod box (`89.191.225.228`) runs an **ORR-only** stack (no f9router — 9R lives
elsewhere) fronted by **Caddy** with automatic Let's Encrypt TLS. It is driven by:

- `compose.prod.yml` — same services minus f9router, plus a `caddy` reverse proxy and
  the WebApp `Payments__*` env (Rollypay) — copied to `/opt/orr/compose.yml` on deploy.
- `Caddyfile` — TLS + reverse proxy to `webapp:8080` (cabinet, admin, payment webhook).
- `deploy-prod.sh` — full deploy (sync compose+Caddyfile from git, build, up incl. caddy).
- `update-prod.sh` — routine update (pull → re-sync → rebuild → restart → rollback on fail).

Both scripts re-sync the tracked `compose.prod.yml`/`Caddyfile` every run, so the box
never hand-diverges from git. `.env` needs `RWT_PUBLIC_DOMAIN`, `ACME_EMAIL`, and (for
live payments) `ROLLYPAY_*` + `PAYMENTS_ACTIVE_PROVIDER` — see `.env.example`.

Telegram Login Widget (admin-only sign-in) is off unless both `TELEGRAM_LOGIN_BOT_TOKEN` and
`TELEGRAM_LOGIN_BOT_USERNAME` are set in `.env` (username without `@`); `compose.prod.yml`
passes them to WebApp as `Telegram__BotToken`/`Telegram__BotUsername`. The bot domain must be
set in BotFather (`/setdomain` → `rawrter.com`), otherwise Telegram answers `Bot domain invalid`.
Owner launch steps and the choice of bot are in the root `CLAUDE.md`.

Telegram channel bonus (membership check via `tg_bot`) adds **no new WebApp env keys**:
`compose.prod.yml` already passes the existing `Support__Bot__Endpoint`/`Support__Bot__AuthToken`
(backed by `SUPPORT_BOT_TOKEN`) and WebApp calls `POST {origin}/v1/telegram/channel-member` on
that bot. The optional checking-bot token lives only in the bot's own env file,
`TELEGRAM_CHANNEL_BOT_TOKEN` in `/opt/rawrter-tg-bot/.env` (not `/opt/orr/.env` and not
`TELEGRAM_LOGIN_BOT_TOKEN`; the main `@rawrtersupbot` token is not used for membership checks).
The bonus is disabled by default (`promotions.telegram_channel.enabled=false`) and the channel
and separate bot are not created yet; owner steps are in the root `CLAUDE.md`.

## Layout on the server (`/opt/orr/`)

```
/opt/orr/
  app/              git clone of DENDUKA/OpenRussiaRouter  (build context)
  f9router/         git clone of Inc64/F9Router            (build context)
  compose.yml       this file
  .env              real secrets (NOT in git)
  update.sh update-orr.sh update-9router.sh bootstrap-git.sh
```

The build contexts (`./app`, `./f9router`) are git clones, so updating = `git pull` +
rebuild. The compose file and `.env` live one level above them and are not part of
either clone.

## Prerequisites

- Ubuntu 24.04 x86_64, Docker Engine + Compose plugin, git.
- Per-repo **deploy keys** (read-only) so the host can clone the private repos. Add the
  public keys in each repo's *Settings → Deploy keys*, and configure `~/.ssh/config`:

  ```
  Host github-orr
    HostName github.com
    User git
    IdentityFile /root/.ssh/orr_deploy_key
    IdentitiesOnly yes
  Host github-f9
    HostName github.com
    User git
    IdentityFile /root/.ssh/f9_deploy_key
    IdentitiesOnly yes
  ```

## First deploy

```bash
mkdir -p /opt/orr && cd /opt/orr
# put compose.yml + the *.sh scripts here, and a filled-in .env (see .env.example)
cp .env.example .env && $EDITOR .env
./bootstrap-git.sh          # clones app + f9router at main, builds, starts
```

After it's up, register the f9router node in the admin UI
(`/admin/nodes` → Add Node, endpoint `http://f9router:20128/`, Control Token =
`RWT_NODE_CONTROL_TOKEN`).

## Updating

```bash
./update.sh          # both products
./update.sh orr      # only OpenRussiaRouter (.NET services)
./update.sh 9r       # only f9router
```

Each script: `git pull --ff-only` → rebuild only its services → restart →
health-gate → **rollback** to the previous commit if health fails.

## Access (IP-only, plain HTTP — dev)

| Service | URL |
|---|---|
| API gateway | `http://<ip>:8080` |
| WebApp | `http://<ip>:3000` |
| Collector gRPC | `<ip>:5005` |
| Collector health | `http://<ip>:5006/health` |
| Seq | `http://<ip>:5341` |
| f9router | `http://<ip>:20128` |

For production add a domain + reverse proxy (Caddy) with TLS and set
`F9_PUBLIC_URL=https://…` plus f9router `AUTH_COOKIE_SECURE=true`.

## Notes / gotchas baked into compose.yml

- gRPC between services needs HTTP/2 cleartext. Auth/billing/control use HTTP/2
  on their service port; Collector has separate HTTP/1 health and HTTP/2 gRPC
  endpoints. Without HTTP/2, calls fail with `HTTP_1_1_REQUIRED`.
- No standalone `migrate` container: the .NET services apply SQL migrations
  idempotently on startup (`schema_migrations`), so a separate runner only causes
  non-idempotent re-run failures.
- Npgsql connection strings use `Connection Idle Lifetime` (not the invalid
  `ConnectionIdleTimeout`).
- `datalust/seq:latest` requires `SEQ_FIRSTRUN_ADMINPASSWORD`.
