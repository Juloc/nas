# State

Version 0.2.0-dev.23 (`Directory.Build.props`).

## What works

- Wake windows, wake rules, history, DSM 6.2 adapter, the door `/api/nas/v1` with leases, the waker through the JulOS agent, settings pages and AI tools.
- A backup target for the docker app's machine backup, with the rule `docker` (nightly).
- Files asks "NAS aufwecken?" before it opens a sleeping NAS place.

## Open

- No wake through the hub had worked yet (17 Dec, first nightly tries answered `nas.host_not_found`): do a daytime wake test, then fix machine or person in the settings.
- With the owner: install from the store, type the DSM account, connect the hub with the right `agent`.
- Own pages (overview) wait for the owner's look.
- The server side of [PLAN.md](PLAN.md) (M5) is not built; a release waits for the question in Files together with the AI tools.

## Known faults

- Cosmetic: in the leases table the app name can wrap on wide screens; long reasons make tall rows on a phone.

## Not checked

- A real NAS, hub or host agent.
