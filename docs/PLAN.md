# NAS: plan

Status: plan only. The owner answered section 12 on 2026-12-13 (DECISIONS 4 to 8): mode C, DSM-API admin account instead of the helper, Paperless on the NAS, DS412+ with DSM 6.2.4. Sections 3, 4 and 11 below still describe the helper and must be reworked before M1.

## 1. Why

The NAS draws a lot of power and runs almost all day for nothing; Plex is gone, so nothing needs it around the clock. The owner's wish, in short: a NAS app (Synology first) where you set the hours the NAS stays awake for quick access; other apps and the AI may wake it on request (the AI at most once an hour for a few minutes); Jularr, Paper and Files wake it only by a deliberate button, after a question when they find it asleep or off.

What the app gives:

1. **One look at the NAS:** asleep, waking, awake (until when, and why), capacity, disk health, temperature.
2. **Awake windows:** a weekly plan of hours when the NAS stays awake, plus a short nightly care window for moves and backups.
3. **Wake on request:** other apps ask over an API (and the AI over the MCP tool door) for a *lease*: "keep it awake for me for N minutes". When the last lease ends and no window is open, the NAS may sleep again.
4. **Never by accident:** an app that finds the NAS asleep asks "NAS aufwecken?" with a button; only the AI may wake without a click, within its rate.
5. **Saving you can see:** awake hours this week against 168, wakes per day, the history of who woke it and why.

## 2. What "asleep" means (owner's choice, section 12)

| Mode | What happens | Saving | Wake |
| --- | --- | --- | --- |
| **A. Off + Wake-on-LAN (recommended)** | the NAS shuts down; a magic packet starts it | the most (only standby draw) | 1 to 3 minutes (boot), needs WoL support in DSM (Control Panel, Hardware & Power, "Enable WOL on LAN 1"; zu pruefen on the model) |
| B. Disk hibernation only | DSM spins the disks down after idle; the system stays on | smaller (system and fans stay on) | automatic on access, 20 to 60 s; any scan by a server app keeps it awake |
| C. Both | hibernation inside the awake windows, off outside | most, plus quiet during windows | as A or B |

The plan below assumes A (or C). With B the app still shows state and holds windows, but "sleep" is only DSM's own idle timer.

## 3. The adapter shape (Synology first)

One interface per kind of NAS; the rest of the app never knows which kind it talks to.

```text
INasAdapter
  Probe()   -> reachable? (TCP to the SMB port 445 and the DSM port, 2 s timeout), never wakes anything
  Facts()   -> volumes (size, used, state), disks (state, temperature), uptime, model, version; from the last helper report
  Sleep()   -> how the NAS is put to sleep (Synology: the helper's next poll gets "sleep", see 4)
  Caps      -> { wol, sleepByHelper, sleepByApi, facts }
IWaker
  Wake(mac) -> sends the magic packet through the chosen waker (see 5)
```

**Synology adapter:** reachability by probe; facts and sleep through the NAS helper (section 4). No DSM login, so no administrator password in the app. A later DSM-API variant (INTEGRATIONS 2.4 option A, an administrators-group account with every application denied) stays possible behind the same shape, only if the owner chooses it.

**Later adapters:** a generic Linux NAS (TrueNAS, Unraid, a plain Debian box) uses the same helper script idea (a cron job instead of DSM's task scheduler) and the same waker.

## 4. How the NAS goes to sleep: the NAS helper (recommended)

The app never logs in to the NAS. Instead the NAS asks the app:

- A **scheduled task on the NAS** (DSM Task Scheduler, user `root`, every 2 minutes, a short script from this repository that the owner reads before pasting it) sends a **report** to the app: volumes, disk states and temperatures, uptime, open SMB files, whether a DSM update, a data scrub, a RAID rebuild or a backup task is running.
- The app answers `stay` or `sleep`. On `sleep` the script checks **again on the NAS itself** (no open files on a share, nothing of the list above running, awake for at least the minimum time) and only then shuts down.
- **Fail-safe is awake:** no answer, a wrong answer, an unknown state, a degraded or rebuilding volume: the NAS stays on. A mistake costs power, never data.
- The script holds one key of the app with the single scope `nas.report` (made in the app's settings, shown once, can be renewed). That key can only send reports and read the answer; it cannot wake, read leases or change anything.

Why this way: the DSM APIs for health and shutdown need administrator rights (INTEGRATIONS 2.4); with the helper the app needs none, the NAS decides the last step itself, and health figures come for free. To check on the real NAS before building (zu pruefen): the shutdown command of DSM 7 (`shutdown -h now` or `synopoweroff`), how to count open SMB files (`smbstatus`), how to see a running scrub, update and Hyper Backup task, and the shortest repeat of the Task Scheduler.

## 5. How the NAS wakes: the waker

A magic packet is a LAN broadcast; a container on a Docker bridge cannot send it into the LAN. Options:

| Waker | How | Note |
| --- | --- | --- |
| **JulOS host agent on the server (recommended)** | a new fixed request `wol` of the agent, with one MAC address allow-listed in the agent's permission file | the agent already runs on the host, outside Docker; needs a JulOS agent release (asked of the JulOS chief) and the hub right `hosts` for the NAS app |
| The router | many routers can wake a device by their own API | needs a router credential in the app; router model unknown |
| A host-network sidecar | a tiny container with `network_mode: host` that only sends packets | a second container breaks R-01 (one container plus one database) |

The NAS app keeps the MAC address and the LAN broadcast address in its settings (examples only in this repository: `192.0.2.255`).

## 6. The rules: windows, leases, rates

**Awake when any of these holds; else the NAS may sleep after the grace time:**

1. an **awake window** is open (weekly plan, see 7);
2. a **lease** is active;
3. the **minimum awake time** after a wake has not passed (default 30 min, so a NAS is not switched on and off every few minutes);
4. the **care window** runs, or a job inside it (move, backup) is not finished;
5. the **pause switch** ("Automatik aus") is on: then the NAS is never put to sleep by the app.

**Grace time:** 10 minutes after the last reason ended, then the next helper report gets `sleep`.

**A lease** is `{id, app, person, reason, minutes, until, renewedAt}`. It is made by a wake request; when the NAS is already awake it only holds it awake (no wake counted). An app renews its lease while the person still works there (Files while a NAS folder is open, every 5 minutes) and ends it when done. A lease that is not renewed ends by itself.

**Rates and kinds per calling app** (defaults, changeable on the page "Zugriffe"):

| Caller | Kind | Wake | Lease |
| --- | --- | --- | --- |
| Files | ask | only after the person pressed "NAS aufwecken" | 30 min, renewed while used, max 4 h |
| Paper | ask | same | 15 min, max 1 h |
| Jularr | ask | same; else its import waits for the next window | 30 min, max 2 h |
| AI (through the hub) | auto | without a click, **at most once in 60 minutes**, only 07:00 to 23:00 | 10 min, max 15 min, not renewable past that |
| Care window jobs | own | in the care window only | until the job ends, max 2 h |

- **"ask" is enforced on both sides:** the calling app only sends a wake with `confirmed: true` after the click, and the NAS app refuses a wake of an "ask" app without it. The NAS app cannot see the click itself; the trust boundary is the connected app's key (base CONTRACT-03), and every wake is written to the history with the app and the person.
- **Outside the rules:** `429` with `retryAfter` (AI too soon), `403 wake_not_allowed` (app not allowed, quiet hours), `409 paused` (pause switch on and the NAS off: the owner turned the automatics off).
- **Overall limit:** at most 12 wakes per day (disks and power supply count power cycles); above it only a person's button in the NAS app itself wakes it.

## 7. Windows

- A weekly plan of rows `{days, from, to, label}`, for example "Mo bis Fr 18:00 bis 23:00 Feierabend", "Sa und So 09:00 bis 23:00 Wochenende".
- **Care window**, every night (default 03:00 to 03:45): moves from the server's buffers to the NAS, the backup container's run, a DSM update if one waits. A monthly long care window (first Sunday, 4 hours) for DSM's data scrub and long SMART test, which the owner schedules in DSM inside it.
- **Quick buttons:** "Heute bis 23:00 wach lassen", "Heute Abend nicht" (skips today's window), "Jetzt schlafen legen" (asks first; it ends every lease, and the history names who did it).

## 8. API for other apps (base doors)

Everything goes through base: the other app connects once (CONTRACT-03, `/settings/connect`, scopes below), keeps the key sealed and calls the door `/api/nas/v1` as a Bearer.

| Request | Scope | Answer |
| --- | --- | --- |
| `GET /status` | `nas.status` | `{state: asleep|waking|awake|sleeping_soon|unknown, since, awakeUntil, reason, nextWindow, typicalWakeSeconds, shares: [{name, ready}]}` |
| `POST /leases` `{reason, minutes, confirmed, person}` | `nas.wake` | `202 {leaseId, state, readyInSeconds}`; `200` when already awake; `429 {retryAfter}`; `403 {code}` |
| `POST /leases/{id}/renew` | `nas.wake` | `200 {until}` or `404` (ended) |
| `DELETE /leases/{id}` | `nas.wake` | `204` |
| `POST /report` (the NAS helper only) | `nas.report` | `{action: stay|sleep, at}` |

- `GET /status` is cheap (memory, no probe on every call); a caller polls it only while its wake question is open (every 3 s), never in the background (R-04).
- `person` is the hub's id of the person who pressed the button (for the history); the NAS app keeps no other data about people of other apps.

**MCP (the tool door of base):** `nas_status` (read), `nas_wake` (write, routine, `Undo = nas_release`), `nas_release` (write). A write tool asks first by default (TOOL-03); the owner frees `nas_wake` on `/settings/ai-tools` so the AI may wake without asking, and the NAS app's own rate (once in 60 min, 10 min lease) still holds. Tool text for the model: "Wakes the NAS for at most 10 minutes. Use only when a task needs files on the NAS; at most once an hour."

## 9. "NAS aufwecken?" in the other apps

When a step needs the NAS and `status` says asleep, the app shows a **blocking dialog** (L-03):

- Title "NAS aufwecken?"; text: what lies there ("Der Ordner „Medien“ liegt auf dem NAS. Der NAS schläft seit 23:10."), how long ("Das Aufwecken dauert etwa 2 Minuten. Danach bleibt er mindestens 30 Minuten wach."), the next window ("Nächstes Wachfenster: heute 18:00").
- Buttons: "Abbrechen" (bottom right, quiet) and **"NAS aufwecken"** (the main action, names the act; L-03). Where the work can wait, a third choice "Bis 18:00 warten" queues it.
- After the click the same dialog shows live progress (P-05): "Startsignal gesendet", "NAS antwortet", "Freigabe bereit", with the seconds; it ends in the opened folder or in an error with words ("Der NAS antwortet nicht. Strom und Netzwerk prüfen, oder später nochmal.").
- When the NAS is in its minimum time or a window, no question: it is awake.
- Per app: **Files** asks when a NAS place is opened; **Paper** asks only for an original that lies on the NAS (normally they are on the server, see 10); **Jularr** queues imports for the next window and asks only on "Jetzt verschieben". Jularr, School Notes and Finance are paused; this section only says how they will use it.

This dialog and its progress is a shared part: requested from base (section 11), built as a marked stopgap in the first app that needs it if base does not have it yet (C-14).

## 10. Living with a sleeping NAS (the server side)

Today the server mounts two CIFS shares of the NAS with systemd automount (soft): `paperless` (Paperless keeps all documents there, consume and export too; a backup container reads it) and `media` (Radarr, Sonarr, SABnzbd, Jularr write there). The server's own disk has about 40 GB free.

**Paperless (and later Paper) — recommended: local, nightly copy.** Originals and archive move to the server's disk (today about 15 GB of documents: 8.1 GB originals, 6.9 GB archive), consume stays local; in the care window a copy job mirrors them to the NAS share and the backup container reads that copy. Paperless never waits for the NAS. The cost: about 15 GB of the 40 GB free, growing; the app shows the free space and warns at 10 GB left. (Paperless's database has no backup today; the nightly copy should take a database dump too: a note for the Paper chief.)

**Media — recommended: local buffer, move in the window.** SABnzbd downloads to a local buffer folder (limit 15 GB, its own "minimum free space" pauses it when full); Radarr and Sonarr import into the buffer's "ready" folder; the care window moves it to the media share. While the NAS sleeps, Radarr and Sonarr must not rescan the library (their "rescan after refresh" set to manual; zu pruefen). Jularr, when it is built again, imports straight to the NAS when it is awake and queues otherwise. When the buffer is full outside a window: a wake of kind "own" by the move job (allowed by default? section 12).

**The mounts:** `x-systemd.idle-timeout` (for example 5 min) so an idle mount lets go, a short `x-systemd.mount-timeout`, and nothing on the server lists the shares on a timer. These are server changes for the chat that owns the stacks (Docker-App), after the owner's yes, not for this app.

## 11. Pages, parts, data

**Pages (base shell; desktop side menu, phone pill):** Übersicht, Zeitfenster, Zugriffe (apps, their kind and rate, active leases), Verlauf. Settings areas (app's own first): NAS (adapter, address, MAC, shares), Wecken (waker), Helfer (key, the script to copy, last report). Übersicht leans to the phone (quick look and button), settings lean to the desktop (P-01).

**Data:** `nas` (one row today: kind, address, MAC, shares), `windows`, `rules` (per app), `leases`, `reports` (last 7 days, then one row per day), `events` (history: wake, sleep, lease, refused, report missing; last 2000). Time from `TimeProvider` (W-04), all settings with checks in the database (W-07).

**From base (to ask the base chief):** the wake question as a shared part (`wakeAsk`: blocking dialog with a live progress state, for any sleeping resource); a weekly time-window editor (days plus from/to rows) if the catalogue has none; a scope key for a device that cannot do the connect flow (the NAS helper: a key with one scope, made and renewed in the app); the rest (doors, connect, tool door, history, settings) exists.

**From JulOS (to ask the JulOS chief):** the host agent's `wol` request with an allow-listed MAC; later the store entry for Docker-App, and a desk tile "NAS schläft · wach ab 18:00".

## 12. Open points for the owner

1. Model and DSM version of the NAS; does it support Wake-on-LAN (DSM, Hardware & Power)?
2. Mode: off with Wake-on-LAN (recommended), disk hibernation only, or both.
3. Sleep through the NAS helper script (recommended) or through a DSM administrator-group account in the app.
4. Paperless documents local with a nightly copy to the NAS (recommended; about 15 GB of the 40 GB free), or on the NAS with a wake when needed.
5. (Default, changeable later) Media buffer local, moved in the care window; a full buffer may wake the NAS for a move.
6. (Default) AI: once an hour, 10 minutes, only 07:00 to 23:00.

## 13. Steps once the owner says build

1. **M1 NAS and windows:** app from base (`new-app.sh`), Synology adapter with probe, the helper script and `/report`, windows and the sleep decision, history, Übersicht and Zeitfenster. Test on the real NAS by the owner (he pastes the script; nothing typed by a chat).
2. **M2 Wake:** waker through the JulOS agent, leases and rates, door `/api/nas/v1`, Zugriffe page.
3. **M3 The question in Files:** connect Files, the wake dialog (base part or stopgap).
4. **M4 AI:** tool door tools, freed by the owner.
5. **M5 Server side:** Paperless local plus nightly copy, media buffer, mount options (with the Docker-App chat, after the owner's yes).
6. Later: other adapters, power figures from a smart plug (Home Assistant).

Each step: tests for the rules (windows, leases, rates, fail-safe awake) as pure logic; the pages checked at 375 px and wide, light and dark (C-10).
