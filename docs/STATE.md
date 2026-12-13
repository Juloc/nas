# State (hand-over)

- 2026-12-13 21:30: M1 is merged into dev (checked: build and tests green, walkthrough 396 views without fault; the README screenshot hint is open). Not yet tried against the real NAS: the owner types the DSM account into the app himself.
- M2 is being built on branch `m2` (door `/api/nas/v1`, leases, waker over the JulOS agent `POST /v1/host/wol`, MCP tools). After its review it is merged into dev and the apps (Files, Paper, Jularr, AI) are told how to connect.
- Waiting on others: base's wakeAsk dialog and weekly window editor; Docker-App for the server mounts (owner's yes there).
- Release: only together with Files' question and the AI tools (DECISIONS 18). Pages beyond base settings forms wait for the owner's look.
