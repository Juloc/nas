# Working on NAS

One container plus PostgreSQL, built on the shared base (a copy in `base/`). The pages are built on the server from C# components; there is no build step for the browser.

- Rules: [CLAUDE.md](../CLAUDE.md) and [base/RULES.md](../base/RULES.md). How to build a page, a service, a component and the texts: [base/GUIDE.md](../base/GUIDE.md).
- The app's own code is in `src/Nas/`: its definition and the four calls in `NasHost.cs`, the pages and services beside it, the texts in `Texts/de.txt` and `en.txt`, the SQL in `Migrations/`. `base/` is a copy of the base and is not edited here.
- The parts of the interface with their code: `http://localhost:8080/base/catalog` (when the app runs).
- Run without Docker: a PostgreSQL, then `BASE_DB="Host=...;Database=...;Username=...;Password=..." dotnet run --project src/Nas`.
- The full check, which also runs on GitHub on every push to `dev`: `base/tools/check.sh` (the build, the file rules, the tests with the page budgets, the walkthrough; `--quick` leaves the walkthrough out). Its last line is `check: green` or `check: red (...)`.
- The page budgets (`tests/Nas.Tests/PageBudgetTests.cs`): every page with a fixed address is asked once with 10 000 made-up rows (`budget-seed.sql`) behind it; its service calls, trips to the database and HTML size are compared with its budget (default 3 calls, 3 trips, 100 kB; a page that needs more says why with `[Budget]`). Put the rows of each new list into `budget-seed.sql`.
- The walkthrough alone: `base/tools/walkthrough.sh`. It starts a throwaway instance, opens every place of the menu at 375, 820 and 1440 px, with and without script, reads the server time of every page, and puts pictures and `summary.md` into `~/.local/share/base-walkthrough/` (the last 3 runs). It needs Docker and a Chromium on the machine. Rows for it are in `scripts/walkthrough-seed.sql`, deeper pages in `scripts/walkthrough-pages.txt`.
- The README is the product page (DOC-01 to DOC-04): when the app changes what it does or how it looks, the README and its screenshots in `docs/screenshots/` change with it. `dev/screenshots.sh` makes them from nothing with the base's walkthrough (a throwaway instance, the made-up rows of `scripts/walkthrough-seed.sql`, every page of its `PAGES` at 375 px and 1440 px, light and dark); write the app's pages into `PAGES` and look at the pictures before they go in.
- Tests (TEST-01): `tests/TestDbGuard.cs` asks for the database. A missing test database skips the database tests on a developer's machine and fails them in CI (`CI=true`), so a workflow can never pass by skipping them.
- Renew the copy of the base: `scripts/sync-base.sh` in the base repository, pointed at this folder; `scripts/check-app.sh` shows drift and the file rules.
- The image: push a tag that equals `<Version>` in `Directory.Build.props` (a dev tag `v0.2.0-dev.1` or a release `v0.2.0`); `.github/workflows/release.yml` builds and publishes `ghcr.io/juloc/nas:<version>`, and `store/install.json` is the install file the store reads for it (keep its service, port and data user in step with the `Dockerfile`).

## For other apps (Files, Paper, Jularr, the AI)

Other apps do not read the NAS themselves and never wake it on their own: they ask this app, which keeps the rules (PLAN 6, 8, DECISIONS 3, 17 to 22). Addresses below are made up (`nas-app.example.com`).

**Connect once** (CONTRACT-03). The owner opens `Connect to another app` in the asking app (or the asking app sends the browser to `https://nas-app.example.com/connect?app=files&return=...&want=nas.status,nas.wake&state=...&code_challenge=...&code_challenge_method=S256`), signs in here and ticks what the app may do. The asking app's server then fetches its key once and keeps it sealed. Three scopes:

| Scope | Opens |
|---|---|
| `nas.status` | `GET /api/nas/v1/status` |
| `nas.wake` | `POST /api/nas/v1/leases`, `POST /api/nas/v1/leases/{id}/renew`, `DELETE /api/nas/v1/leases/{id}` |
| `nas.backup` | `POST /api/nas/v1/backup-target`, `GET /api/nas/v1/backup-target` (and nothing else; the other scopes do not open these) |

The name the app gives at connect (`app=files`) is its name here: it must be one of the rows of the table `rules` (`files`, `paper`, `jularr`, `ai`, `care`, `docker`, written lower case, letters, digits and `-`), or it is "not allowed". The key can be taken back on `/settings/connected-apps`. Each call carries `Authorization: Bearer <key>`; a missing, wrong or revoked key, or one without the scope, is `401`. Every answer is JSON; a refusal is `{"code": "...", "message": "...", "retryAfter": 123}` (`retryAfter` only for a wait).

**Ask the state** while a question is open (every 3 seconds at most), never in the background:

```text
GET https://nas-app.example.com/api/nas/v1/status
200 {"state":"asleep","since":null,"awakeUntil":null,"reason":null,"nextWindow":"2026-12-14T18:00:00+00:00",
     "typicalWakeSeconds":120,"address":"192.0.2.20","shares":[{"name":"media","ready":false}]}
```

`state` is `asleep`, `waking`, `awake`, `sleeping_soon` or `unknown` (no recent look: the automatics are off, or the last round is older than 6 minutes; treat it like asleep and ask the person). It comes from what the app stored, so it costs nothing and never wakes or probes the NAS. `address` is the NAS's address, so Files can match its places to the NAS.

**Wake** only after a person pressed "NAS aufwecken" (`confirmed: true`); `person` is the hub's id of that person, for the history only:

```text
POST https://nas-app.example.com/api/nas/v1/leases
{"reason":"Ordner Medien öffnen","minutes":30,"confirmed":true,"person":"<hub id of the person>"}

202 {"leaseId":"...","state":"waking","readyInSeconds":120,"until":"..."}     the wake was sent (or is under way); poll /status until "awake"
200 {"leaseId":"...","state":"awake","readyInSeconds":0,"until":"..."}        the NAS was up already, only held awake
403 {"code":"not_confirmed"}   (also wake_not_allowed, quiet_hours, outside_care; an awake NAS answers only wake_not_allowed)
409 {"code":"paused"}          the owner turned the automatics off
429 {"code":"too_soon","retryAfter":1800}   (also daily_cap: 12 real wakes a day)
503 {"code":"nas.agent_offline"}   the waker could not send (nas.no_waker, nas.host_not_found, nas.unknown_person, nas.agent_timeout, nas.hub_unreachable, ...; the code is at the top of the body, "code"): no lease was made; tell the person and offer to try again
```

Keep the NAS awake while the person works: `POST /api/nas/v1/leases/{id}/renew` (optional `{"minutes":30}`) every 5 minutes, answer `200 {"leaseId","until"}`; it never runs past the rule's longest time, and `404 lease_not_found` means it ended (ask anew, which is a wake again). End it when done: `DELETE /api/nas/v1/leases/{id}` answers `204`. A lease belongs to the app connection that made it: another app gets `404` for it. A lease that is not renewed ends by itself.

**The AI** has two ways: through the hub (the `ai` app connects here with the scope `tools`, and the tool door `POST /api/mcp/v1` shows the tools below), or with a person's access token. A tool call counts as the app `ai`: kind auto, one wake in 60 minutes at any hour, a lease of 10 minutes or the `minutes` it asks for, up to 120. `nas_wake` asks first until the owner frees it on `/settings/ai-tools`; its undo is `nas_release`.

**The AI tools** (decision 32): every action a person can do in the app is a tool, except the DSM password (`SaveNasAccess`) and making, renewing or removing the backup target. Each tool is a thin `[Tool]` class under the tool's name (class name in snake case) that runs the form's own code, so a rule is kept in one place; the original service stays `[NoTool]`. All need the settings permission (the owner). Texts: `Texts/tools.en.txt` (for a model), `aitool.<tool>.title|text` in both languages (the page "AI tools"). No new tool names an undo: base's contract wants one Guid that undoes a call, and none of these has one. Every write records the values before and after for "what my AI did" (`AiRecords`), and a window or a rule deleted by the AI is put back there with `RestoreNasWindow` or `RestoreNasRule` (TOOL-06).

| Tool | Kind | Danger |
|---|---|---|
| `nas_status`, `nas_read_history`, `nas_read_plan`, `nas_read_access`, `nas_read_settings`, `nas_read_backup_target` | read | none |
| `nas_wake`, `nas_release`, `nas_save_window`, `nas_save_care`, `nas_stay_awake`, `nas_skip_evening`, `nas_end_lease`, `nas_check_connection`, `nas_set_wol_target` | write or execute | routine |
| `nas_delete_window`, `nas_delete_rule`, `nas_save_rule`, `nas_set_automatics`, `nas_save_place` | write | dangerous (always asks the owner) |

No answer holds a password: the settings tell only `hasPassword`, the backup target read has no password field. `ToolLabelTests` keeps the table, the answer types and the two never-tools checked.

**A nightly job without a person** (the docker app's machine backup): its rule `docker` is kind `auto`, so no person confirms. It may wake the sleeping NAS at any hour (the NAS's time zone), at most once in 2 hours (counted from its last real wake without a person's click; a lease on an awake NAS wakes nothing and does not count), for a lease of 120 minutes that renews up to 360; a real wake counts in the daily cap. The owner changes these on the page "Weckregeln" ("Wake rules"). Body: `{"reason":"Nachtsicherung","minutes":120}` (`confirmed` and `person` are left out). Answers as above: `202`/`200` with the lease, `403 quiet_hours` outside the hours, `429 too_soon` (within 2 hours of its last real wake), `429 daily_cap`, `409 paused`, `503` when the waker cannot send. Then poll `/status` until `awake` (every 10 seconds, at most 10 minutes), renew every 5 minutes while writing, `DELETE` the lease when done or failed. When the SFTP sign-in is refused, one `POST /backup-target` (a new password) and one more try are fine; if that fails too, end the job and report it, never loop.

A button a person presses by day (the docker app's "NAS als Ziel einrichten") sends `{"reason":"Sicherungsziel einrichten","minutes":15,"confirmed":true,"person":"<hub id of the person>"}`: with `confirmed` and a `person`, no limit of the app holds (its hours, its least time, the daily cap, the pause switch), so the NAS wakes for the setup at any hour and as often as the person presses, and such a click never counts against the nightly run's least time. The AI's tool path never counts as such a click.

**The waker.** This app wakes the NAS through the JulOS host agent on the server. In JulOS the app needs the right `agent` and the right `hosts` (connect this app to the hub on `/settings/connect` and tick both); in the settings area "NAS" the owner chooses the machine from their own list, the app keeps the person who chose and the target name `nas`. Saving that area also sets the target on the agent (`PUT /v1/host/wol/targets/<name>` through the agent door, agent 0.14.2 or later) with the NAS's MAC and broadcast, so nobody writes a `wol` line on the server by hand; a hand line of the same name in the agent's root-owned permission file wins and counts as fine (`fixed`). Every outcome is a history line `wol_target:set|fixed|<code>`; a refusal (`nas.wol_too_many`, `nas.wol_invalid`, `nas.agent_too_old` — an older agent answers `400 {"error":"ungueltig"}` because its link lets no PUT through —, or a hub code) shows on the form, the values stay saved. Without them nothing is woken and the door answers `503 nas.no_waker`.

**A backup target** (scope `nas.backup`, for the docker app's machine backup). The NAS app makes, through the DSM Web API with the account the owner saved, one SFTP target for a caller to push its backups to. The caller chooses no name, and its app name needs no row in `rules` (this scope makes no wake). Take a `nas.wake` lease first and hold it for the whole backup job: while the NAS is asleep the door answers `503 nas.asleep` without asking the NAS (and without waking it).

```text
POST https://nas-app.example.com/api/nas/v1/backup-target          (no body)
200 {"host":"192.0.2.20","port":22,"user":"app-backup","folder":"app-backup","password":"<40 letters and digits>",
     "hostKey":"ssh-ed25519 SHA256:<43 characters, base64 without padding>"}
GET https://nas-app.example.com/api/nas/v1/backup-target
200 the same without "password"         404 {"code":"backup_not_found"} while none has been made
409 {"code":"nas.backup_name_taken"}    the NAS has a user or folder named app-backup that this app did not make; nothing was changed (the owner removes or renames it)
503 {"code":"nas.asleep"}               (also nas.not_configured, nas.backup_no_volume, nas.host_key_failed, nas.unreachable, nas.denied, nas.api_unsupported, nas.unknown_answer)
```

What it makes: a user `app-backup` (no other right), a shared folder `app-backup` on the volume of the first share saved in "NAS" (Settings), read-write for that user there and an explicit deny for that user on every other share that exists, and SFTP switched on at the port it already has. `host` is the NAS's address from the settings, `port` the SFTP port, `hostKey` the SSH host key of that port as `<algorithm> SHA256:<fingerprint>`: pin it. The password is new on every POST, answered in that one answer and never stored, logged or shown again (the table `backup_target` has no column for it); a second POST sets a new password (rotation), so the caller keeps the answer. A `GET` never asks the NAS. The history has one line per call (app, `made` or `renewed`, or the refusal's code), never a secret. A refusal that came from the NAS names its step in the error's `fields` (`step`: `share.list`, `user.list`, `user.create`, `user.set`, `share.create`, `permission.grant`, `permission.deny`, `sftp.get`, `sftp.set`), with `dsm` (DSM's own error number) when the app does not know that number and `keys` (the field names of the answer, no values) when it did not understand an answer; the history line reads `backup:<code>@<step>#<dsm> [<keys>]`. The SFTP port is read from `sftp_port`, `portnum`, `sftp_portnum` or `port`, whichever the answer has, and given back under the same name.

A user or folder with that name that this app did not make is the owner's and is never taken over. A step that fails after the names were written down (a failed host key read, say) leaves the target half made: the next POST finishes it. Shares made later are not denied until the next POST. Every DSM call of this is marked "zu pruefen on DSM 6.2.4" in `SynologyBackup.cs` and has not been seen on the real NAS.
