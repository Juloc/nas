-- The docker app's nightly machine backup (STATE 3b): kind auto, so no person confirms; at most once in 20 hours, asked only between 03:00 and 05:00,
-- a lease of 120 minutes that renews up to 360. A real wake counts in the daily cap. The owner changes or removes it on the page "Zugriffe" like every rule;
-- a row he already made for "docker" is kept as it is.
insert into rules (app, kind, wake_every_min, hours_from, hours_to, lease_minutes, lease_max) values ('docker', 'auto', 1200, 180, 300, 120, 360)
on conflict (app) do nothing;
