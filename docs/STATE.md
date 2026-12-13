# State (hand-over)

- 2026-12-13 17:50: work moves to the dev VM; everything is on GitHub. Nothing merged into dev yet.
- M1 is on branch `m1` (pushed, head 43a9b1c; the whole branch is unchecked): scaffold from base v2.0.0, tables + sealed account, pure logic (windows, leases, rates, sleep decision incl. permanent clients), DSM 6.2 adapter with a fake DSM, background loop, settings NAS/Zugang. The builder was stopped before its quick check and its report; its last small changes are the commit marked WIP (43a9b1c), unreviewed. Next: look at that diff, run one quick check through devq, then the full check, a Fable review of the security area (sealed password, adapter, services), merge into dev.
- Then: M2 (door `/api/nas/v1`, leases, waker over the JulOS agent door `POST /api/agent/v1/hosts/{hostId}/request` with path `/v1/host/wol`, body `{"target":"nas"}`, hub scopes `agent`+`hosts`; MCP tools) and the pages from base parts, two builders, separate files. Status gives the NAS address so Files can match its places.
- Waiting on others: base's wakeAsk dialog and weekly window editor (asked; blocks the release); Docker-App proposal for the server mounts (owner runs the fstab lines; stack changes need his yes there); Rechner tells the release tag carrying `wol`.
- Release: only together with Files' question and the AI tools (DECISIONS 10). Not ready for release.
- Only on the old PC: nothing (the local worktree `.wt/m1` holds only build output and a check log). No access or keys were set up.
- No deploys running.
