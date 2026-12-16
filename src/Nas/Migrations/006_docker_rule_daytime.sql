-- The docker app's button "NAS als Ziel einrichten" takes a lease by day with a person's click (confirmed and a person), which an "auto" rule now allows outside its hours.
-- So that such a lease at, say, 14:00 does not block the nightly run at 03:30, the least time between two leases of "docker" drops from 20 hours to 2 hours
-- (still enough to stop a loop). Only when the owner has not changed it.
update rules set wake_every_min = 120 where app = 'docker' and wake_every_min = 1200;
