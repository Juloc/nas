# NAS: plan

Status: plan, reworked on 2026-12-13 after the owner's answers (DECISIONS 4 to 8): mode C, a DSM administrator account in the app, Paperless on the NAS, a DS412+ on DSM 6.2.4. On 2026-12-12 the owner asked for the function first, so other apps can build on it; the look of the mockups gets a later round.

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

**Chosen: C** (DECISIONS 4). Inside a window DSM's own disk hibernation (set in DSM, Hardware & Power) spins the disks down when idle; outside every window and lease the app shuts the NAS down, and Wake-on-LAN starts it. The DS412+ supports WoL on LAN 1; whether it is switched on is zu pruefen with the owner.

## 3. The adapter shape (Synology first)

One interface per kind of NAS; the rest of the app never knows which kind it talks to.

```text
INasAdapter
  Probe()   -> reachable? (TCP to the SMB port 445 and the DSM port, 2 s timeout), never wakes anything
  Facts()   -> volumes (size, used, state), disks (state, temperature), uptime, model, version, open connections, busy jobs
  Sleep()   -> shuts the NAS down after the last checks (see 4)
  Caps      -> { wol, sleepByApi, facts }
IWaker
  Wake(mac) -> sends the magic packet through the chosen waker (see 5)
```

**Synology adapter (DSM 6.2 first):** the DSM Web API with an account in the administrators group (DECISIONS 5), because health and shutdown need administrator rights there. A DSM 7 variant comes behind the same shape when a NAS with DSM 7 is added.

**Later adapters:** a generic Linux NAS (TrueNAS, Unraid, a plain Debian box) over SSH or its own API, with the same waker.

## 4. How the NAS goes to sleep: the DSM account

- **The account:** the owner makes a DSM user only for this app, puts it in the administrators group, denies it every application and share in DSM, and types its name and password into the app's settings himself (C-07). The app seals the password with base's secret store, never shows it again and never logs it. No 2-step code on this account (an app cannot type one); it is reachable only from the LAN.
- **Reading:** only when `Probe()` says reachable, the app logs in (`SYNO.API.Auth`, session `nas-app`), reads system, storage and disk facts and the current connections, and logs out. Every 2 minutes while awake; never while asleep (a probe only). Exact API names and versions on DSM 6.2.4 are zu pruefen on the real NAS (`SYNO.API.Info` lists them) before M1 is finished.
- **Sleep:** when the rules (section 6) say the NAS may sleep, the app checks again right before: no open connection on a share, no data scrub, RAID rebuild, DSM update or backup task running, a healthy volume, awake for at least the minimum time. Only then it sends the shutdown request.
- **Fail-safe is awake:** a failed login, an unknown answer, a degraded volume, a busy job: the NAS stays on and the history says why. A mistake costs power, never data.
- **Hibernation inside windows** is DSM's own setting; the app's 2-minute read must not wake the disks (DSM's API reads the system partition; zu pruefen with the owner by watching the disk LEDs once).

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

**Grace time:** 10 minutes after the last reason ended, then the app runs the sleep checks (section 4) and shuts the NAS down.

**A lease** is `{id, app, person, reason, minutes, until, renewedAt}`. It is made by a wake request; when the NAS is already awake it only holds it awake (no wake counted). An app renews its lease while the person still works there (Files while a NAS folder is open, every 5 minutes) and ends it when done. A lease that is not renewed ends by itself.

**Rates and kinds per calling app** (defaults, changeable on the page "Weckregeln"):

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
| `GET /status` | `nas.status` | `{state: asleep|waking|awake|sleeping_soon|unknown, since, awakeUntil, reason, nextWindow, typicalWakeSeconds, address, shares: [{name, ready}]}`; `unknown` while there is no recent look (DECISIONS 18) |
| `POST /leases` `{reason, minutes, confirmed, person}` | `nas.wake` | `202 {leaseId, state: waking, readyInSeconds, until}`; `200 {…, state: awake}` when already awake; `429 {code, retryAfter}`; `403 {code}`; `409 {code: paused}`; `503 {code}` when the waker could not send (no lease is made); `400` for a wrong body |
| `POST /leases/{id}/renew` `{minutes?}` | `nas.wake` | `200 {leaseId, until}` or `404 lease_not_found` (ended, unknown, or another app's) |
| `DELETE /leases/{id}` | `nas.wake` | `204` (also when it had ended), `404` for another app's |

- `GET /status` is cheap (memory, no probe on every call); a caller polls it only while its wake question is open (every 3 s), never in the background (R-04).
- `person` is the hub's id of the person who pressed the button (for the history); the NAS app keeps no other data about people of other apps. It is never sent to the hub: the agent request names the owner's person from the settings (DECISIONS 19).
- Every answer is JSON `{code, message, retryAfter?}` for a refusal; the app is the name the key's app gave at connect (a row of `rules`), and every outcome, a refusal too, is a line of the history with app, person and reason.

**MCP (the tool door of base):** `nas_status` (read), `nas_wake` (write, routine, `Undo = nas_release`), `nas_release` (write, the undo). A call counts as the app `ai` (DECISIONS 22). A write tool asks first by default (TOOL-03); the owner frees `nas_wake` on `/settings/ai-tools` so the AI may wake without asking, and the NAS app's own rate (once in 60 min, 10 min lease) still holds. Tool text for the model: "Wakes the NAS for at most 10 minutes. Use only when a task needs files on the NAS; at most once an hour."

## 9. "NAS aufwecken?" in the other apps

When a step needs the NAS and `status` says asleep, the app shows a **blocking dialog** (L-03):

- Title "NAS aufwecken?"; text: what lies there ("Der Ordner „Medien“ liegt auf dem NAS. Der NAS schläft seit 23:10."), how long ("Das Aufwecken dauert etwa 2 Minuten. Danach bleibt er mindestens 30 Minuten wach."), the next window ("Nächstes Wachfenster: heute 18:00").
- Buttons: "Abbrechen" (bottom right, quiet) and **"NAS aufwecken"** (the main action, names the act; L-03). Where the work can wait, a third choice "Bis 18:00 warten" queues it.
- After the click the same dialog shows live progress (P-05): "Startsignal gesendet", "NAS antwortet", "Freigabe bereit", with the seconds; it ends in the opened folder or in an error with words ("Der NAS antwortet nicht. Strom und Netzwerk prüfen, oder später nochmal.").
- When the NAS is in its minimum time or a window, no question: it is awake.
- Per app: **Files** asks when a NAS place is opened; **Paper** asks when it needs a document, because the documents stay on the NAS (DECISIONS 6); **Jularr** queues imports for the next window and asks only on "Jetzt verschieben". Jularr, School Notes and Finance are paused; this section only says how they will use it.

This dialog and its progress is a shared part that base builds (section 11); no app builds its own copy or a stopgap (the owner's order of 2026-12-13). Files' question waits for base's part.

## 10. Living with a sleeping NAS (the server side)

Today the server mounts two CIFS shares of the NAS with systemd automount (soft): `paperless` (Paperless keeps all documents there, consume and export too; a backup container reads it) and `media` (Radarr, Sonarr, SABnzbd, Jularr write there). The server's own disk has about 40 GB free.

**Paperless (and later Paper): on the NAS** (DECISIONS 6). Documents stay on the `paperless` share. While the NAS sleeps Paperless cannot open or store documents; Paper asks "NAS aufwecken?" before it needs them. Consume should be a local folder that Paperless takes in when the NAS is awake (a note for the Paper chief), and the backup container runs inside the care window. (Paperless's database has no backup today: a note for the Paper chief.)

**Media — recommended: local buffer, move in the window.** SABnzbd downloads to a local buffer folder (limit 15 GB, its own "minimum free space" pauses it when full); Radarr and Sonarr import into the buffer's "ready" folder; the care window moves it to the media share. While the NAS sleeps, Radarr and Sonarr must not rescan the library (their "rescan after refresh" set to manual; zu pruefen). Jularr, when it is built again, imports straight to the NAS when it is awake and queues otherwise. When the buffer is full outside a window: a wake of kind "own" by the move job (allowed by default? section 12).

**The mounts:** `x-systemd.idle-timeout` (for example 5 min) so an idle mount lets go, a short `x-systemd.mount-timeout`, and nothing on the server lists the shares on a timer. These are server changes for the chat that owns the stacks (Docker-App), after the owner's yes, not for this app.

## 11. Pages, parts, data

**Pages (base shell; desktop side menu, phone pill):** Übersicht, Zeitfenster, Weckregeln (apps, their kind and rate, active leases), Verlauf. Settings areas (app's own first): NAS (adapter, address, MAC, shares, and the waker: JulOS machine, person and Wake-on-LAN target), Zugang (DSM account name, password field, one button "Speichern und prüfen"), Wecken (waker). Übersicht leans to the phone (quick look and button), settings lean to the desktop (P-01).

**Data:** `nas` (one row today: kind, address, MAC, shares, sealed account), `windows`, `rules` (per app), `leases`, `facts` (last 7 days, then one row per day), `events` (history: wake, sleep, lease, refused, read failed; last 2000). Time from `TimeProvider` (W-04), all settings with checks in the database (W-07).

**From base (to ask the base chief):** the wake question as a shared part (`wakeAsk`: blocking dialog with a live progress state, for any sleeping resource); a weekly time-window editor (days plus from/to rows) if the catalogue has none; the rest (doors, connect, tool door, history, settings, sealed secrets) exists.

**From JulOS (to ask the JulOS chief):** the host agent's `wol` request with an allow-listed MAC; later the store entry for Docker-App, and a desk tile "NAS schläft · wach ab 18:00".

## 12. Answers of the owner (2026-12-13)

1. DS412+, DSM 6.2.4 Update 8. Wake-on-LAN: zu pruefen on the NAS.
2. Mode C, both (DECISIONS 4).
3. A DSM administrator account in the app (DECISIONS 5).
4. Paperless stays on the NAS (DECISIONS 6).
5. and 6. Defaults stay (DECISIONS 8).

## 13. Steps once the owner says build

1. **M1 NAS and windows:** app from base (`new-app.sh`), Synology adapter (DSM 6.2 Web API) with probe, facts and shutdown, the Zugang settings, windows and the sleep decision, history, Übersicht and Zeitfenster. Test on the real NAS with the owner (he types the account into the app; nothing typed by a chat).
2. **M2 Wake:** waker through the JulOS agent, leases and rates, door `/api/nas/v1`, tool door tools (built; the Weckregeln page waits for the owner's yes on the look).
3. **M3 The question in Files:** connect Files, the wake dialog (base's part, built in base: C-14).
4. **M4 AI:** tool door tools, freed by the owner.
5. **M5 Server side:** Paperless local plus nightly copy, media buffer, mount options (with the Docker-App chat, after the owner's yes).
6. Later: other adapters, power figures from a smart plug (Home Assistant).

Each step: tests for the rules (windows, leases, rates, fail-safe awake) as pure logic; the pages checked at 375 px and wide, light and dark (C-10).
