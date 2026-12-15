# State (hand-over)

- 2026-12-13 23:15: dev holds M1 (core, windows, rates, DSM 6.2 adapter), M2 (door `/api/nas/v1`, leases, waker over the JulOS agent `/v1/host/wol`, MCP tools) and M2b (settings areas Zeitfenster, Zugriffe with rules and live leases, Verlauf, from base parts). Each branch: GitHub build and all tests green. M1 and M2 also passed the local walkthrough; the M2b pages were NOT looked at yet (375/wide, script off).
- Not checked anywhere: a real NAS (DS412+, DSM 6.2.4), a real hub and host agent. Fakes only.
- How other apps use it: `docs/DEVELOPMENT.md`, section "For other apps". Files was told (and of base's `WakeAsk` part, base v2.0.1-dev.10); the AI app was told about the tools.
- App names in `rules` are at most 31 characters (database column), not 40 as planned.

## Next step (in this order)

1. Done 2026-12-15: the settings pages were looked at and fixed (history newest first, all rule and lease facts in words, secondary button). Left, cosmetic: in the base Table the leases' app name can wrap on wide and long reasons make tall phone rows; the settings menu shows only "People" (base 2.0.0, all settings pages; a base sync may change it). The file-rules check is red only for a MISSING base/README.md in the copy (fixed by the next base sync).
2. Sync base to v2.0.1-dev.10 or newer (`scripts/sync-base.sh --pre`), then let the waker use base's public outbound guard (`Base.Web/Net/Outbound.cs`) instead of its own address check.
3. With the owner: set up the real NAS (he types the DSM account himself), connect the hub with the right `agent`, add the NAS target to the host agent's permission file, then a first real wake and sleep.
4. Release only together with Files' "NAS aufwecken?" and the AI tools (DECISIONS 25). Own pages (Übersicht) wait for the owner's look.
