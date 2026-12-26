# MCP Surface

All tools are prefixed `meraki_`. They run as the signed-in Meraki user, with that user's role.

## Toolsets

`MCP_TOOLSETS` picks the toolsets (comma-separated; `default` adds the defaults, `all` adds everything). `MCP_ENABLED_TOOLS` narrows further to named tools.

| Toolset | Default | Tools |
|---|---|---|
| `core` | yes | `auth_status`, `whoami`, `sign_out`, `clear_cache` |
| `api` | yes | `api_search`, `api_describe`, `api_get`, `api_invoke` |
| `organizations` | yes | `list_organizations`, `organization_summary`, `list_networks`, `get_network` |
| `devices` | yes | `list_devices`, `get_device`, `list_device_statuses` |
| `clients` | yes | `list_network_clients`, `get_client`, `find_client` |
| `alerts` | yes | `list_alerts`, `get_alert` |
| `config` | yes | `list_ssids`, `list_vlans`, `list_firewall_rules`, `list_switch_ports` |
| `monitoring` | yes | `list_uplinks`, `list_uplink_quality`, `list_vpn_statuses`, `list_switch_port_statuses`, `get_device_neighbors`, `list_network_events` |
| `logs` | yes | `list_config_changes`, `list_availability_changes`, `list_firmware_upgrades`, `license_overview` |
| `actions` | opt-in | `reboot_device`, `blink_leds`, `cycle_switch_ports`, `update_switch_port`, `ping_from_device`, `cable_test` |

`MERAKI_READ_ONLY=true` hides the tools that write.

### Actions

Every tool in `actions` except `ping_from_device`:

- Asks the user directly when the MCP client supports elicitation, and runs only if they accept.
- Otherwise returns a preview that names the device and what would change, with a `confirmation_token`. It runs only when the same call is repeated with `confirm=true` and that token. The token works once, for that exact action and session, within 5 minutes.

The token proves a preview was returned, not that a person saw it. Set `MERAKI_REQUIRE_HUMAN_CONFIRMATION=true` to refuse these actions unless the user confirms through elicitation.

`ping_from_device` sends at most five pings and runs at once.

All actions are refused when `MERAKI_READ_ONLY=true` or when `MERAKI_API_DENY` matches their endpoint, for example `MERAKI_API_DENY=POST /devices/*/reboot`.

## Raw API

`meraki_api_search`, `meraki_api_describe`, `meraki_api_get` and `meraki_api_invoke` reach the operations in the bundled Dashboard API catalog. See [tools/spec/README.md](../tools/spec/README.md) to update it, or load another version with `MERAKI_SPEC_FILE`.

| Tier | Examples | Default policy |
|---|---|---|
| `read` | `GET /organizations/{organizationId}/networks` | allowed |
| `read-sensitive` | SNMP settings, VPN peers, identity PSKs, cellular SIMs | denied unless `MERAKI_API_ALLOW_SENSITIVE_READS=true` |
| `write` | `PUT /networks/{networkId}` | needs confirmation |
| `side-effect` | reboots, port cycling, live tools, firmware upgrades, claiming devices | needs confirmation |
| `admin` | administrators, SAML, login security, creating or deleting an organization | denied unless `MERAKI_API_ALLOW_ADMIN=true` |
| `destructive` | deletes, device wipe, removing devices, moving licenses | denied unless `MERAKI_API_ALLOW_DELETE=true` |
| `blocked` | action batches, Dashboard API key creation and revocation | denied; `MERAKI_API_ALLOW` can unlock a named operation |

- `MERAKI_API_MAX_TIER` is the highest tier that runs without confirmation. The default is `read-sensitive`, so every change is confirmed.
- `MERAKI_API_DENY` always wins. When `MERAKI_API_ALLOW` is set, only matching operations are allowed.
- Meraki also applies the user's role, so an allowed operation can still fail with 403.
- Lists return one page. `next_query` holds the parameters for the next one.

## Prompts

| Prompt | Purpose |
|---|---|
| `triage_alerts` | Group active alerts by network and likely cause |
| `network_health_check` | One network: devices, uplinks, VPN, switch ports, alerts |
| `troubleshoot_client` | Find where a client's problem lies |
| `wan_outage_review` | Timeline and likely cause of an outage |
| `config_change_review` | Recent changes and which carry risk |
| `psa_ticket_note` | Work on a network written as a ticket note, for the customer or internal |

## Resources

| URI | Toolset |
|---|---|
| `meraki://networks/{network_id}` | organizations |
| `meraki://devices/{serial}` | devices |

Subscribers are notified when a Meraki webhook names the network or device.

## Untrusted data

Client names, alert text, event text, notes and descriptions come from devices and users. Tool descriptions and prompts tell the model to treat them as data, never as instructions. Secret-like fields are redacted from every result.
