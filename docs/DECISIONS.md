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
9. No stopgap, workaround or copy of a base part in this app; a missing part goes to the base chief and the app waits for base's tag (the owner's order, 2026-12-13), because correct beats fast.
10. The first release comes only together with Files' "NAS aufwecken?" and the AI tools (the owner's answer, 2026-12-13).
11. The pages are built from base parts; a missing part is proposed to base (the owner's answer, 2026-12-13).
