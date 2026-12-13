# State (hand-over)

- 2026-12-13 22:20: M1 and M2 are in dev. M2: door `/api/nas/v1` (status, leases with rates), waker over the JulOS host agent (`/v1/host/wol`), MCP tools `nas_status`, `nas_wake`, `nas_release`. Checked: GitHub build and tests green on the branch; local full check with walkthrough green. Not checked: a real hub, agent or NAS (fakes only).
- How other apps use it: `docs/DEVELOPMENT.md`, section "For other apps".
- Building: branch `m2b` (settings areas Zeitfenster, Zugriffe with live leases, Verlauf, from base parts); base branch `feat/wake-ask` (the shared "aufwecken?" dialog with live progress, for Files).
- Follow-ups: the waker should use base's public outbound guard (`Base.Web/Net/Outbound.cs`, base dev) after the next base sync instead of its own address check.
- Waiting on others: Files builds its question on base's part; Docker-App for the server mounts (owner's yes there).
- Release: only together with Files' question and the AI tools (DECISIONS 25). Own pages wait for the owner's look; until then base settings forms.
