# Meraki MCP Server

[![CI](https://github.com/Sumerian-Software/meraki-mcp/actions/workflows/ci.yml/badge.svg)](https://github.com/Sumerian-Software/meraki-mcp/actions/workflows/ci.yml)
[![License: AGPL v3](https://img.shields.io/badge/License-AGPL_v3-blue.svg)](LICENSE)

An [MCP](https://modelcontextprotocol.io/) server for the [Cisco Meraki Dashboard API](https://developer.cisco.com/meraki/api-v1/). It lets **Claude**, **ChatGPT**, **GitHub Copilot**, **Gemini** or any other MCP client work with your organizations, networks, devices, clients and alerts. Every call runs **as the signed-in Meraki user**.

> **Disclaimer:** This is an independent open-source project. It is not affiliated with, endorsed by, or supported by Cisco.

## Highlights

### Sign in as yourself
- **Real per-user sessions:** users sign in with their own Meraki email, password and verification code. Meraki applies their role to every call.
- **No setup in Meraki:** no API keys and no app to register.
- **Limits:** Meraki doesn't document this way in, the password passes through this server, and accounts that use SSO can't sign in. Read [how sign-in works](docs/SETUP.md#how-sign-in-works) before you deploy it.

### Typed tools for day-to-day network work
- Organizations, networks, devices and their status, clients, alerts, SSIDs, VLANs, firewall rules, switch ports, uplinks, VPN, events, the change log, firmware and licensing.
- An opt-in **actions** toolset: reboot, blink LEDs, cycle or change switch ports, cable test and ping. Everything but ping shows a preview and waits for approval.

### The whole Dashboard API, under a policy
- A bundled catalog of all 1,097 operations in Dashboard API v1.77.0. `meraki_api_search`, `meraki_api_describe`, `meraki_api_get` and `meraki_api_invoke` reach what the typed tools don't.
- Every operation has a risk tier. By default each change needs confirmation, and deletes and administrator settings are off. A read-only switch and allow/deny lists sit on top. See [docs/MCP-SURFACE.md](docs/MCP-SURFACE.md#raw-api).

### Production deployment
- One binary, three modes: desktop **stdio**, **Docker** (HTTP) and **Kubernetes** (Helm; non-root, read-only rootfs, NetworkPolicy).
- OAuth 2.1 with PKCE for MCP clients, guarded client registration, and encrypted token storage in a file or Redis.
- A read cache that Meraki webhooks evict, retries when Meraki limits the request rate, Prometheus `/metrics`, and secret redaction in every result.

## Documentation

| Guide | What's inside |
|---|---|
| [Setup & Deployment](docs/SETUP.md) | Sign-in, stdio, Docker, Helm, webhooks, configuration reference |
| [Usage guide](docs/USAGE-GUIDE.md) | Worked examples: alert triage, a client problem, a WAN outage, change review, port changes |
| [MCP Surface](docs/MCP-SURFACE.md) | Toolsets and tools, actions, raw API tiers and policy, prompts, resources |
| [Updating the API spec](tools/spec/README.md) | Rebuilding the catalog for a newer Dashboard API version |

## Quick setup

1. Start the server in one of three ways. [docs/SETUP.md](docs/SETUP.md) has the settings each mode needs.

   | Mode | Command |
   |---|---|
   | Local (stdio) | `dotnet run` (an MCP client starts it) |
   | Docker (HTTP) | `docker compose up -d` |
   | Kubernetes | `helm upgrade --install meraki-mcp helm/meraki-mcp` |

2. For Docker and Kubernetes, add `https://mcp.example.com/mcp` to your MCP client as a remote server.
3. Sign in with your Meraki account when the client asks.

## Caching

Reads are cached per sign-in session. `MERAKI_CACHE=memory` (the default) caches in the process; `MERAKI_CACHE=redis` shares the cache across replicas, encrypted.

| Tier | TTL | Default | What it covers |
|---|---|---|---|
| `reference` | 15 min | on | The organization list and application categories |
| `list` | 30 s | on | Collections: networks, devices, statuses, clients, alerts |
| `entity` | 60 s | off | Single records: a network, device or client |

`MERAKI_CACHE_TIERS` picks the tiers, and `MERAKI_CACHE_<TIER>_TTL_SECONDS` changes a TTL.

- **Writes** through this server evict every cached read except reference data.
- **Webhooks** evict reads of the organization, network and device they name.
- **Changes made in the Meraki dashboard** show up when the TTL runs out.
- `meraki_clear_cache` clears the caller's session.
- Live tool results and sensitive reads are never cached.

## Security

- MCP clients hold opaque `mcp_…` tokens that rotate. A refresh token only works for the client it was issued to.
- Meraki sessions are encrypted at rest, passwords and codes are never stored, and so is the key ring that encrypts them. HTTP mode won't start without `MERAKI_DPKEY_SECRET` or a certificate.
- HTTP mode refuses to start with open client registration and no redirect allowlist.
- Results redact secret-like fields such as pre-shared keys and SNMP communities. Client names, alert text and event text are flagged as untrusted data.
- See [SECURITY.md](SECURITY.md) to report a vulnerability.

## Metrics

Set `MCP_METRICS_ENABLED=1` and `MCP_METRICS_TOKEN`, then scrape `/metrics` with `Authorization: Bearer <token>`. The metrics cover sessions, OAuth flows, and cache hits and evictions.

## License

Meraki MCP is free software from Sumerian Software, licensed under the [GNU Affero General Public License v3](LICENSE); see [NOTICE](NOTICE). If you modify it and let others use it over a network, you must offer them your modified source. Running it unmodified for your own organisation carries no such obligation.
