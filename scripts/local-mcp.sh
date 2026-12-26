#!/usr/bin/env bash
# Runs the working tree as a stdio MCP server in Docker, for an MCP client such as Claude Code (see CONTRIBUTING).
# stdout carries MCP JSON-RPC only: everything else goes to stderr.
set -euo pipefail

root="$(cd "$(dirname "$0")/.." && pwd)"
# shellcheck source=scripts/user-secrets.sh
source "$root/scripts/user-secrets.sh"
port="${HTTP_PORT:-3000}"

docker build -q -t meraki-mcp:local-dev "$root" >&2

# Clients may start several instances (Claude Desktop does); they share the token volume, and only the first can bind the sign-in port.
publish=()
if ! (exec 3<>"/dev/tcp/127.0.0.1/${port}") 2>/dev/null; then
  publish=(-p "127.0.0.1:${port}:${port}")
fi
cache_env=()
for name in $(compgen -e | grep '^MERAKI_CACHE' || true); do
  cache_env+=(-e "$name")
done

exec docker run -i --rm --init \
  --name "meraki-mcp-local-$$" \
  ${publish[@]+"${publish[@]}"} \
  -v meraki-mcp-local-data:/app/data \
  -w /app/data \
  ${secrets_env[@]+"${secrets_env[@]}"} \
  -e MERAKI_URL \
  -e HTTP_PORT="$port" \
  -e AUTH_BASE_URL="http://localhost:${port}" \
  -e MERAKI_TOKEN_STORE=/app/data/tokens.json \
  -e MERAKI_DPKEY_DIR=/app/data/dp-keys \
  -e HTTP_BIND_ALL=1 \
  -e MERAKI_AUTO_OPEN_LOGIN=0 \
  -e MERAKI_LOG_UPSTREAM_ERRORS="${MERAKI_LOG_UPSTREAM_ERRORS:-0}" \
  -e LOG_FORMAT="${LOG_FORMAT:-text}" \
  ${cache_env[@]+"${cache_env[@]}"} \
  --entrypoint dotnet \
  meraki-mcp:local-dev /app/MerakiMcp.dll
