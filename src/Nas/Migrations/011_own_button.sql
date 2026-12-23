-- The person's own button "Aufwecken" in this app: a lease refers to a rule, so it has a row of its own, a lease of 30 minutes. The app never lists, changes or deletes it, and no other app is taken for it (the door has no rule for "nas").
insert into rules (app, kind, wake_every_min, hours_from, hours_to, lease_minutes, lease_max) values ('nas', 'own', 0, 0, 0, 30, 30)
on conflict (app) do update set kind = 'own', wake_every_min = 0, hours_from = 0, hours_to = 0, lease_minutes = 30, lease_max = 30;
