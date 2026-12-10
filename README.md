# Signet

Self-hosted personal email database, immutable `.eml` archive, AI rule engine, and fast web/PWA client built on **.NET 11**, **PostgreSQL (`pgvector`)**, and **TypeScript 7 + Lit**.

## Architecture (Phase 1)
* **1-Way Ingest + Full Ownership:** Connects to Gmail via read-only IMAP (`BODY.PEEK`, `IMAP IDLE`, `X-GM-THRID`, `X-GM-LABELS`) without mutating Gmail state. Every message is archived verbatim to `/data/eml/...` and indexed in PostgreSQL.
* **Pluggable Accounts:** Models each mailbox behind `IEmailAccountProvider` (Gmail IMAP/SMTP first; ready for custom domain webhook + Resend/SES later).
* **Outbound Mail:** Sends new messages and properly threaded replies (`In-Reply-To`, `References`) via Gmail SMTP and archives every sent message locally.
* **Security:** Single-user passphrase session cookie (optional Tailscale trust toggle), ASP.NET Core Data Protection for encrypting account credentials at rest, and sandboxed HTML rendering with remote images blocked by default.

## Quick Start (Docker Compose)

1. Copy `.env.example` to `.env` and set a strong `SIGNET_PASSPHRASE` and `POSTGRES_PASSWORD`:
   ```bash
   cp .env.example .env
   ```
2. Build and start Signet + Postgres (`pgvector`):
   ```bash
   docker compose up -d --build
   ```
3. Open Signet on port `8080` (over Tailscale or your reverse proxy), sign in with your passphrase, and add your Gmail account using a **Google App Password** (Google Account → Security → 2-Step Verification → App passwords).

## Volumes & Backups
* `signet_data` (`/data`): Immutable raw `.eml` archive (`/data/eml`) + ASP.NET Data Protection keyring (`/data/keys`). Back up this volume together with Postgres!
* `signet_pgdata`: PostgreSQL data directory (with `pgvector` enabled).

## Local Frontend Dev (Optional)
```bash
cd src/Signet.Web
pnpm install
pnpm dev
```
