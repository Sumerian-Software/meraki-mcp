# Changelog

## [Unreleased]

## [0.1.0-alpha.3] - 2026-12-28

### Fixed

- When Meraki answers 403 because it ended the sign-in, tools ask the user to sign in again instead of blaming their role

## [0.1.0-alpha.2] - 2026-12-28

### Fixed

- Sign-ins saved by another server process sharing the token file are picked up without a restart
- API search ranks operations named in the query above others in the same product area

## [0.1.0-alpha.1] - 2026-12-28

First version.

- Users sign in with their own Meraki account, and calls run with their role.
- Typed read tools for organizations, networks, devices, clients, alerts, configuration, monitoring and logs, and an opt-in `actions` toolset.
- Raw access to Dashboard API v1.77.0 under a write policy. Every change needs confirmation by default.
- Desktop stdio, Docker and Kubernetes (Helm) deployment, with file or Redis token storage.
- A read cache that Meraki webhooks evict.
- Approval prompts work with clients on the 2026-07-28 MCP protocol as well as older ones, and accepting the prompt is enough: there is no checkbox to tick.
- Saved sign-ins stay readable when the server starts in a different folder. Anyone who ran a build from before this has to sign in once more.
