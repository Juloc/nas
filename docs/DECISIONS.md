# Decisions

One sentence per decision, with its reason (C-11).

1. The app never logs in to the NAS; a scheduled task on the NAS reports to it and asks whether to sleep (proposal, open: owner's answer), because the DSM APIs for health and shutdown need administrator rights.
2. When in doubt the NAS stays awake, because a mistake must cost power, never data.
3. Other apps wake the NAS only after a person's click ("NAS aufwecken?"); only the AI may wake without one, at most once an hour (the owner's wish, 2026-12-12).
