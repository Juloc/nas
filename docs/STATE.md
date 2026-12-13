# State (hand-over)

- 2026-12-13 23:15: dev holds M1 (core, windows, rates, DSM 6.2 adapter), M2 (door `/api/nas/v1`, leases, waker over the JulOS agent `/v1/host/wol`, MCP tools) and M2b (settings areas Zeitfenster, Zugriffe with rules and live leases, Verlauf, from base parts). Each branch: GitHub build and all tests green. M1 and M2 also passed the local walkthrough; the M2b pages were NOT looked at yet (375/wide, script off).
- Not checked anywhere: a real NAS (DS412+, DSM 6.2.4), a real hub and host agent. Fakes only.
- How other apps use it: `docs/DEVELOPMENT.md`, section "For other apps". Files was told (and of base's `WakeAsk` part, base v2.0.1-dev.10); the AI app was told about the tools.
- App names in `rules` are at most 31 characters (database column), not 40 as planned.

## Next step (in this order)

1. Look at the three new settings pages in the walkthrough pictures (375 and wide, light and dark); fix only what is broken.
2. Sync base to v2.0.1-dev.10 or newer (`scripts/sync-base.sh --pre`), then let the waker use base's public outbound guard (`Base.Web/Net/Outbound.cs`) instead of its own address check.
3. With the owner: set up the real NAS (he types the DSM account himself), connect the hub with the right `agent`, add the NAS target to the host agent's permission file, then a first real wake and sleep.
4. Release only together with Files' "NAS aufwecken?" and the AI tools (DECISIONS 25). Own pages (Übersicht) wait for the owner's look.
