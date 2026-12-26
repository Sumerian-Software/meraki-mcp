# Usage guide

Worked examples of day-to-day Meraki work through an MCP client. Each one names the prompt to start from (most clients list prompts under a "/" menu or an attachment button). You can always just ask in plain language. [MCP-SURFACE.md](MCP-SURFACE.md) lists every tool, prompt and resource.

## Before you start

- **Connect and sign in.** Add the server (see [SETUP.md#connecting-mcp-clients](SETUP.md#connecting-mcp-clients)), then ask "which Meraki organizations can you see?" If a tool returns `authenticated=false`, reconnect the connector, or open the `login_url` that `meraki_auth_status` returns.
- **Calls run as you.** Your Meraki role decides what you can see and change.
- **Know what's switched on.** Reboots and port changes need the `actions` toolset; see [SETUP.md#turning-on-actions](SETUP.md#turning-on-actions).
- **Changes ask first.** If your client can show a confirmation prompt, the server asks you directly. Otherwise the first call returns a preview, and nothing runs until the same call comes back with `confirm=true` and the preview's token. The preview names the device and exactly what will change.

## Morning alert review

Start from **`triage_alerts`**, optionally with a severity or network. The assistant reads `meraki_organization_summary` and `meraki_list_alerts`, groups alerts by network and likely shared cause, and checks the worst networks' devices. You get what is affected, since when, the likely cause and the next check, with site outages first.

To look closely at one site, use **`network_health_check`** with its network id. It covers devices, uplinks, VPN, switch ports with problems and active alerts.

## A user says the network is slow

Start from **`troubleshoot_client`** with the network, the client's MAC or IP address, and the problem. The assistant reads the client, the access point or switch port it uses, and its events, then says whether the fault is most likely the client, the port or access point, the network's settings or the WAN.

If you only have a MAC address, ask "where is 00:11:22:33:44:55?" `meraki_find_client` looks across every network in the organization.

## A site went down

Start from **`wan_outage_review`** with the network and how many hours to look back. The assistant builds a timeline of what dropped and when it returned, reads uplink state and appliance events, and looks for configuration changes just before the first failure. It says which cause fits best and what to ask the ISP or the site.

Uplink loss and latency cover only the last five minutes, so they don't show past outages.

## Reviewing changes

Start from **`config_change_review`**. The assistant reads the change log, groups changes by administrator and area, and calls out risky ones: opened firewall or NAT rules, weaker SSID security, VPN, routing and administrator changes.

## Changing a switch port

With `actions` on, ask "put port 12 on switch Q2XX-XXXX-XXXX in VLAN 20". The preview shows the port's current settings beside the new ones. Check that the port isn't an uplink before you approve: a wrong VLAN there can cut off the switch.

"Power-cycle the phone on port 7" uses `meraki_cycle_switch_ports`, which turns the port off and on again.

## Updating the ticket

**`psa_ticket_note`** writes up the work on a network. `audience=customer` (the default) uses plain language and leaves out serials and IP addresses; `audience=internal` keeps the technical detail.

## When a typed tool doesn't cover it

Ask "how do I read content filtering settings through the API?" The assistant finds the operation with `meraki_api_search`, checks its parameters and policy with `meraki_api_describe`, then reads it with `meraki_api_get`. Writes go through `meraki_api_invoke`, which previews them first. Deletes and administrator settings are off by default.

## Tips

- **Several organizations:** if you can reach more than one, tools ask for an `organization_id`.
- **Big organizations:** list tools return up to 100 rows unless you ask for more (at most 1,000), and say when there are more. Filter by network, status or product type.
- **Rate limits:** Meraki allows ten calls a second per organization, shared with every other integration. The server waits and retries when it hits the limit.
- **Stale data:** lists are cached for 30 seconds. Ask the assistant to clear the cache after a change in the dashboard.
