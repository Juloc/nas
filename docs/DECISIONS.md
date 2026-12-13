# Decisions

One sentence per decision, with its reason (C-11).

1. ~~The app never logs in to the NAS; a helper script on the NAS asks it whether to sleep.~~ Replaced by 5 (owner's answer, 2026-12-13).
2. When in doubt the NAS stays awake, because a mistake must cost power, never data.
3. Other apps wake the NAS only after a person's click ("NAS aufwecken?"); only the AI may wake without one, at most once an hour (the owner's wish, 2026-12-12).
4. The NAS sleeps in mode C (both): disk hibernation inside the awake windows, shut down outside them, woken by Wake-on-LAN (owner's answer, 2026-12-13), for the largest saving with quiet disks while it is awake.
5. The app puts the NAS to sleep and reads its health through the DSM Web API with an account in the administrators group that the owner creates and types into the app himself (owner's answer, 2026-12-13), so nothing has to be pasted onto the NAS; the password is stored only encrypted, never logged, and the account gets every application denied.
6. Paperless documents stay on the NAS, and Paperless wakes it (after the question) when it needs them (owner's answer, 2026-12-13).
7. The first NAS is a DS412+ on DSM 6.2.4 (the last DSM this model gets), so the Synology adapter targets the DSM 6.2 Web API first, because that is what the owner's NAS runs.
8. Media buffer and the AI rate stay at the plan's defaults (PLAN.md 12, points 5 and 6) until the owner changes them.
9. The app is off until the owner has set the account and turned "Automatik" on: while it is off the app never contacts the NAS and never puts it to sleep, because the pause switch must be the safe state (PLAN 6, point 5).
10. The DSM password is sealed with the base's `SecretBox`, bound to the one `nas` row, shown to no page and written to no log, event or error text, because it is an administrator's password (C-07, CODE-03).
11. DSM answers with a certificate of its own on the LAN, so the DSM connection has a choice "accept the NAS's own certificate" (on by default, LAN only; a pinned fingerprint is a later step, zu pruefen), because refusing it would make HTTPS unusable on a NAS.
12. The first milestone has no page of its own: only the base's standard settings forms (areas "NAS" and "Zugang"); Übersicht, Zeitfenster, Zugriffe and Verlauf wait for the owner's yes on their look (his order of 2026-12-12: function first).
