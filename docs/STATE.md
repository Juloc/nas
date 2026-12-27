# State

As of 27 Dec 2026.

## What runs

- v0.2.0-dev.15, since 26 Dec 2026.
- Core (windows, rates, DSM 6.2 adapter), the door `/api/nas/v1` with leases, the waker through the JulOS agent, the settings pages (wake windows, wake rules, history) and the AI tools.
- A backup target for docker-app's machine backup, with the rule `docker` (nightly).

## Open

- No wake through the hub had worked yet (17 Dec): first nightly tries answered 404 `nas.host_not_found`. Next step: a daytime wake test, then fix the machine or person in the settings.
- Never checked against a real NAS, hub or host agent.
- With the owner: install from the store, type the DSM account, connect the hub with the right `agent`.
- Own pages (overview) wait for the owner's look.
- The wake question in Files and the server side (PLAN.md, M3 and M5) come next; the release comes only together with Files' question and the AI tools.

## Known faults

- Cosmetic: in the leases table the app name can wrap on wide screens; long reasons make tall rows on a phone.
