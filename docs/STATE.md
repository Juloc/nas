# State (hand-over)

- 2026-12-13: M1 core is built on branch `m1` (from base v2.0.0): tables, sealed DSM account, pure logic (windows, leases, rates, sleep decision), Synology DSM 6.2 adapter behind `INasAdapter`, the 2-minute loop (`NasCycle`, off by default), and the two standard settings areas "NAS" and "Zugang" (`/settings/nas`, `/settings/nas/access`). Merged into `dev` only by the chief.
- Not yet: no page besides those forms (Übersicht, Zeitfenster, Zugriffe, Verlauf wait for the owner's yes on the look); no `/api/nas/v1` door, no real waker (M2); no editor for windows (rows exist in the database and are read by the loop).
- Never run against the real NAS. Every DSM API name or field marked `zu pruefen on DSM 6.2.4` in `SynologyDsm62Adapter.cs` is to be checked with the owner (he types the account in himself). Not detected yet: a running DSM update or backup task (only scrub, rebuild and the like from the storage answer).
- Next: M2 (waker through the JulOS agent, leases and rates wired to a door), PLAN.md 13. Mockups: `docs/mockups/*.html`.
