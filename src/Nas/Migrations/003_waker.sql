-- M2 (PLAN 5, 6, 8): the waker through the JulOS host agent, the wake the loop is watching, who owns a lease, what the loop saw last.
-- Checked here in the database as well (W-07): a wrong value cannot get in by any road.

alter table nas
  -- the machine at the hub that runs the host agent, the person it belongs to (the hub's id, sent as X-JulOS-Person) and the name of the Wake-on-LAN target in the agent's permission file
  add column julos_host   text not null default '' check (julos_host = '' or julos_host ~ '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$'),
  add column julos_person text not null default '' check (length(julos_person) <= 80 and julos_person ~ '^[A-Za-z0-9._:-]*$'),
  add column wol_target   text not null default 'nas' check (wol_target ~ '^[A-Za-z0-9._-]{0,32}$'),
  -- a wake was sent and the NAS has not answered yet: when, and for whom (the loop watches until both ports answer, or gives up after 5 minutes)
  add column wake_sent_at timestamptz,
  add column wake_app     text not null default '' check (length(wake_app) <= 31),
  add column wake_person  text not null default '' check (length(wake_person) <= 80),
  -- how long the last wakes took until both ports answered (a moving average), for "readyInSeconds"
  add column typical_wake_seconds integer not null default 120 check (typical_wake_seconds between 10 and 900),
  -- the codes of every reason the NAS stayed awake in the last round (empty while it may sleep): what GET /status says without asking the NAS
  add column last_reasons text not null default '' check (length(last_reasons) <= 200);

-- the connected app that made a lease (its id in connected_apps): an app can renew and end only its own leases; null for a lease made through the tool door
alter table leases add column owner_id uuid;
