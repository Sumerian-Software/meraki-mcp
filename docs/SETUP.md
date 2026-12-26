# Setup & Deployment Guide

- [How sign-in works](#how-sign-in-works)
- [Turning on actions](#turning-on-actions)
- [Local (stdio)](#local-stdio)
- [Docker (HTTP)](#docker-http)
- [Kubernetes (Helm)](#kubernetes-helm)
- [Connecting MCP clients](#connecting-mcp-clients)
- [Meraki webhooks](#meraki-webhooks)
- [Troubleshooting](#troubleshooting)
- [Configuration](#configuration)
- [Configuration reference](#configuration-reference)

## How sign-in works

Every call runs as the Meraki user who signed in, with that user's role. There is no shared account, API key or registered app.

1. The MCP client (Claude, VS Code, ChatGPT, …) runs OAuth 2.1 with PKCE against this server.
2. This server's sign-in page asks for the user's Meraki **email and password**, then for a **verification code** if the account uses one.
3. The server signs in at Meraki the way the dashboard's own login page does, and gets a dashboard session for that user.
4. The server keeps that session, encrypted at rest. It never stores the password or the code. The MCP client only gets an opaque `mcp_…` token.
5. A dashboard session reaches one organization at a time. When a call needs another one, the server opens it the way the dashboard does and keeps that login in memory for an hour after its last use. Several stay open side by side.
6. API calls go to the organization's dashboard host. Meraki applies the user's role to each one.

### What to know before you deploy it

- **Meraki doesn't document this way in.** Meraki documents API keys and app OAuth only. If it changes its login page, sign-in stops until this server is updated. Check that Cisco's terms allow this use for your organization.
- **Passwords pass through this server.** Run it only where you'd trust it with those credentials, over HTTPS.
- **SSO accounts can't sign in.** Meraki returns an SSO login only to its own dashboard. Users need a Meraki account with its own password.
- **CAPTCHA:** Meraki can ask for one, for example after failed attempts. This server can't show it and doesn't try to get around it.
- **Sign-ins come from this server's IP address.** If an organization limits dashboard logins to certain addresses, add this one.
- **An organization can ask for more.** If one enforces its own sign-in, such as SSO, calls to it fail while the others keep working.
- **How long it lasts:** until the user signs out, Meraki ends the session, or `MCP_SESSION_MAX_AGE_DAYS` (default 30) passes. Meraki decides its own session length.
- **Lockout:** five failed attempts for one email within 15 minutes block it on that replica. Meraki's own limits apply too.

`meraki_sign_out` ends the session at Meraki as well as here, along with the organizations the answering replica has open.

## Turning on actions

Reboots, port changes and similar tools are off by default. Add the toolset:

```env
MCP_TOOLSETS=default,actions
```

The user's Meraki role still decides what works, and changes need confirmation. The raw API's writes work without this setting, also with confirmation; `MERAKI_READ_ONLY=true` turns off every change. See [MCP-SURFACE.md](MCP-SURFACE.md#actions).

## Local (stdio)

No settings are needed. Let the MCP client start the server:

```json
{
  "mcpServers": {
    "meraki": {
      "command": "dotnet",
      "args": ["run", "--project", "/path/to/meraki-mcp/MerakiMcp.csproj"]
    }
  }
}
```

The server opens its sign-in page on `http://localhost:3000/login`. Set `HTTP_PORT` to use another port.

## Docker (HTTP)

```bash
export AUTH_BASE_URL=https://mcp.example.com
export MERAKI_DPKEY_SECRET="$(openssl rand -hex 32)"   # keep it: stored sessions can't be read without it
export MCP_DCR_ALLOWED_REDIRECT_URIS=https://claude.ai/api/mcp/auth_callback
docker compose up -d
```

The container listens on `127.0.0.1:3000`, so put a TLS-terminating reverse proxy in front. Set `TRUSTED_PROXY_CIDRS` to the proxy's address.

HTTP mode refuses to start with open client registration and no redirect allowlist. Set `MCP_DCR_ALLOWED_REDIRECT_URIS` to your MCP clients' callbacks (`http://localhost/callback` for Claude Code matches any port), or require `MCP_DCR_INITIAL_ACCESS_TOKEN` on `/register`.

## Kubernetes (Helm)

```bash
kubectl create secret generic meraki-dpkey --from-literal=dpkey_secret="$(openssl rand -hex 32)"

helm upgrade --install meraki-mcp helm/meraki-mcp \
  --set meraki.authBaseUrl=https://mcp.example.com \
  --set meraki.dataProtection.secret.existingSecret=meraki-dpkey \
  --set ingress.enabled=true \
  --set 'ingress.hosts[0].host=mcp.example.com' \
  --set 'ingress.hosts[0].paths[0].path=/' \
  --set 'ingress.hosts[0].paths[0].pathType=Prefix'
```

See `helm/meraki-mcp/values.yaml` for the rest. With more than one replica, set `meraki.tokenStore.backend=redis`: replicas must share sessions.

## Connecting MCP clients

Add `https://mcp.example.com/mcp` as a remote MCP server (in Claude: Settings > Connectors > Add custom connector). The client discovers OAuth and sends each user through sign-in. When a sign-in ends, tools return `authenticated=false`: reconnect the connector.

## Meraki webhooks

Webhooks are optional. They evict cached reads when Meraki reports an event, and notify clients subscribed to the network or device.

1. Set `MERAKI_WEBHOOK_SECRET` to at least 32 characters (for example `openssl rand -hex 24`).
2. In the Dashboard, open Network-wide > Alerts and add an HTTPS server with the URL `https://mcp.example.com/webhooks/meraki` and the same shared secret. Keep the default payload template.
3. Add that server as a recipient of the alerts you want.

The server uses only the organization, network, device and alert type ids, and stores nothing.

## Troubleshooting

| Symptom | Fix |
|---|---|
| "This account signs in to Meraki through SSO" | Use a Meraki account that has its own password |
| "Meraki asked for a CAPTCHA" | Check that the password works at Meraki's own dashboard, wait a few minutes, then try again |
| "Meraki wants this account to set up two-factor authentication" | Sign in to the Meraki dashboard once to finish it |
| "Meraki accepted your sign-in but didn't finish it" | Sign in again, with a new verification code |
| "Meraki didn't open this organization for your sign-in" | Open it in the Meraki dashboard with the same account to see what it asks for |
| "Meraki's sign-in page has changed" | Update this server |
| The first call for a network or device is slow | The server is looking up which organization owns it. List the organization's networks or devices first |
| Signed out sooner than expected | Meraki ended the session; its organization settings can set an idle timeout |
| A tool is missing | Check `MCP_TOOLSETS`, `MCP_ENABLED_TOOLS` and `MERAKI_READ_ONLY` |
| A call fails with 403 | The user's Meraki role doesn't allow it |
| A call fails with 429 | The organization is over Meraki's limit of ten calls a second. Try again |
| Meraki gives no clear reason | Set `MERAKI_LOG_UPSTREAM_ERRORS=1` for a short time and read the server log |

## Configuration

The server reads each setting from an environment variable, and otherwise from the project's [user secrets](https://learn.microsoft.com/aspnet/core/security/app-secrets), which live in your user profile outside the checkout. An environment variable wins over a user secret of the same name.

- **From source (stdio or `dotnet run -- --http`):** use user secrets.

  ```bash
  dotnet user-secrets set MCP_TOOLSETS default,actions
  dotnet user-secrets list
  ```

  `scripts/local-mcp.sh` passes the same user secrets to its container, so it needs no local .NET SDK beyond the one-time `dotnet user-secrets set` (or edit `secrets.json` by hand: `~/.microsoft/usersecrets/<id>/secrets.json`, `%APPDATA%\Microsoft\UserSecrets\<id>\secrets.json` on Windows, with `<id>` the `UserSecretsId` in `MerakiMcp.csproj`). It needs `jq` to read it.
- **Docker and Kubernetes:** use environment variables, and give secrets as files with the `_FILE` variants (Docker or Kubernetes secrets, a CSI driver).

## Configuration reference

| Variable | Default | Meaning |
|---|---|---|
| `MERAKI_URL` | `https://dashboard.meraki.com` | Address of the Meraki dashboard users sign in to, without a path |
| `AUTH_BASE_URL` | `http://localhost:<HTTP_PORT>` | This server's external URL |
| `MERAKI_PUBLIC_URL` | `AUTH_BASE_URL` | Base for login links |
| `HTTP_PORT` | `3000` | Listening port |
| `MERAKI_TOKEN_STORE_BACKEND` | `file` | `file` or `redis` |
| `MERAKI_TOKEN_STORE` | `./data/tokens.json` | File store path |
| `MERAKI_REDIS_CONNECTION` | | Redis connection string |
| `MERAKI_DPKEY_DIR` | `./data/dp-keys` | DataProtection key directory |
| `MERAKI_DPKEY_SECRET` (`_FILE`) | | Encrypts the key ring (AES-256-GCM); at least 32 characters. HTTP mode refuses to start without this or `MERAKI_DPKEY_CERT_FILE`; Windows desktop uses DPAPI when neither is set. Keep it outside the data volume. `MERAKI_DPKEY_UNENCRYPTED=1` skips the check (testing only) |
| `MCP_TOOLSETS` | `default` | Toolsets to expose; see [MCP-SURFACE.md](MCP-SURFACE.md) |
| `MCP_ENABLED_TOOLS` | | Further restrict to these tools |
| `MERAKI_READ_ONLY` | `false` | Refuse every write |
| `MERAKI_API_CATALOG` | on | `off` turns the raw API tools off |
| `MERAKI_API_MAX_TIER` | `read-sensitive` | Highest tier that runs without confirmation; see [MCP-SURFACE.md](MCP-SURFACE.md#raw-api) |
| `MERAKI_API_ALLOW_ADMIN`, `MERAKI_API_ALLOW_DELETE` | `false` | Allow admin and destructive operations, with confirmation |
| `MERAKI_API_ALLOW`, `MERAKI_API_DENY` | | Comma-separated patterns such as `POST /devices/*/reboot` |
| `MERAKI_API_ALLOW_SENSITIVE_READS` | `false` | Lets the raw API read settings that hold credentials, such as SNMP communities and VPN peer secrets |
| `MERAKI_REQUIRE_HUMAN_CONFIRMATION` | `false` | Refuses confirm-tier writes and actions when the MCP client can't ask the user. Clients that can ask always do, whatever `confirm` the model sends |
| `MERAKI_SPEC_FILE` | (bundled) | OpenAPI spec for another Dashboard API version |
| `MERAKI_CACHE`, `MERAKI_CACHE_TIERS` | `memory`, `reference,list` | Read cache (see the README's Caching section) |
| `MERAKI_CACHE_MAX_ENTRY_BYTES`, `MERAKI_CACHE_MEMORY_LIMIT_MB` | `4194304`, `256` | Largest cacheable response, and the in-memory cache's total size. A larger read is fetched every time and logged as a warning |
| `MERAKI_WEBHOOK_SECRET` | | Turns on `/webhooks/meraki`; at least 32 characters |
| `MCP_ALLOW_HTTP_URLS` | | HTTP mode refuses `http://` for `MERAKI_URL`, `AUTH_BASE_URL` and `MERAKI_PUBLIC_URL` unless they're localhost; `1` skips that (local testing only) |
| `MCP_DCR_ALLOWED_REDIRECT_URIS`, `MCP_DCR_INITIAL_ACCESS_TOKEN` | | Client registration guards (HTTP mode needs one) |
| `MCP_CORS_ALLOWED_ORIGINS` | | Browser origins allowed to call the server |
| `TRUSTED_PROXY_CIDRS` | loopback | IP addresses or CIDR ranges of reverse proxies whose `X-Forwarded-For`/`-Proto` are trusted. Set it to your proxy's address range, or every client shares the proxy's rate limits; anything in the range can claim any client IP. The server refuses to start on an entry it can't read |
| `MCP_METRICS_ENABLED`, `MCP_METRICS_TOKEN` | | Prometheus `/metrics` |
| `MERAKI_TIMEZONE` | UTC | Organisation time zone for date hints |
| `MCP_TOOL_TIMEOUT_SECONDS` | `200` | Longest a tool call may run (1 to 230) |
| `MCP_ACCESS_TOKEN_TTL_SECONDS`, `MCP_SESSION_MAX_AGE_DAYS` | `3600`, `30` | MCP access token lifetime, and how long a sign-in lasts before the user must sign in again |
| `MERAKI_LOG_UPSTREAM_ERRORS` | `0` | `1` logs excerpts of Meraki's 4xx answers, which can echo request data |
| `MERAKI_AUTO_OPEN_LOGIN` | on | Stdio only: `0` stops the server from opening a browser |
| `LOG_FORMAT` | `text` | `text` or `json` |

Every secret also accepts a `_FILE` variant that names a file holding the value.
