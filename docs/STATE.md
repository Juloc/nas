# State (hand-over)

- 2026-12-13 23:15: dev holds M1 (core, windows, rates, DSM 6.2 adapter), M2 (door `/api/nas/v1`, leases, waker over the JulOS agent `/v1/host/wol`, MCP tools) and M2b (settings areas Zeitfenster, Zugriffe with rules and live leases, Verlauf, from base parts). Each branch: GitHub build and all tests green. M1 and M2 also passed the local walkthrough; the M2b pages were NOT looked at yet (375/wide, script off).
- Not checked anywhere: a real NAS (DS412+, DSM 6.2.4), a real hub and host agent. Fakes only.
- How other apps use it: `docs/DEVELOPMENT.md`, section "For other apps". Files was told (and of base's `WakeAsk` part, base v2.0.1-dev.10); the AI app was told about the tools.
- App names in `rules` are at most 31 characters (database column), not 40 as planned.

## Next step (in this order)

1. Done 2026-12-15: the settings pages were looked at and fixed (history newest first, all rule and lease facts in words, secondary button). Left, cosmetic: in the base Table the leases' app name can wrap on wide and long reasons make tall phone rows; the settings menu shows only "People" (base 2.0.0, all settings pages; a base sync may change it). The file-rules check is red only for a MISSING base/README.md in the copy (fixed by the next base sync).
2. Done 2026-12-15: base 2.0.1-dev.29 (base/README.md is in base's MANIFEST but not in base; synced with --force), the waker goes through base's outbound guard, dev pre-release v0.2.0-dev.1 with the public image `ghcr.io/juloc/nas:0.2.0-dev.1` (release workflow on version tags) and `store/install.json` (Files' shape, service `nas`, port 8080, reach home). The image was NOT run anywhere yet.
3. With the owner (date: he says when; the coordinator publishes the catalogue entry): install from the store, he types the DSM account in "NAS" himself, connect the hub with the right `agent`, add the line `wol nas <MAC> <broadcast>` to the host agent's permission file (agent 0.14.1, JulOS v1.0.0), enter host id, person id and target `nas`, then a first real wake and sleep. Done before the session (2026-12-15): NAS 0.2.0-dev.1 is in the store, the server's agent is 0.14.1 and its permission file has the `wol nas` line (no wake sent yet). Left for the session: WOL on LAN 1 in DSM, the hub connection, the DSM account.
4. Release only together with Files' "NAS aufwecken?" and the AI tools (DECISIONS 25). Own pages (Übersicht) wait for the owner's look.
