-- The tables of the NAS app (PLAN 11). The people and their sessions come from the accounts' migrations, which run before this one.
-- Every setting is checked here in the database as well (W-07 of the plan; DATA-02): a wrong value cannot get in by any road.

-- The one NAS (today). The DSM account's password is only ever here sealed (AES-GCM by the base's SecretBox, bound to the row); nothing reads it back to a page.
create table nas (
  id               smallint primary key default 1 check (id = 1),
  kind             text not null default 'synology-dsm62' check (kind in ('synology-dsm62')),
  address          text not null default '' check (length(address) <= 253 and address !~ '[[:space:]/@?#]'),
  mac              text not null default '' check (mac = '' or mac ~ '^[0-9a-f]{2}(:[0-9a-f]{2}){5}$'),
  broadcast        text not null default '' check (length(broadcast) <= 45 and broadcast !~ '[[:space:]/@?#]'),
  shares           text[] not null default '{}' check (cardinality(shares) <= 20),
  dsm_port         integer not null default 5001 check (dsm_port between 1 and 65535),
  dsm_https        boolean not null default true,
  -- DSM answers with a certificate of its own on the LAN; the owner says whether to accept it (a LAN-only choice)
  trust_own_cert   boolean not null default true,
  account_name     text not null default '' check (length(account_name) <= 64 and account_name !~ '[[:cntrl:]]'),
  password_sealed  bytea check (password_sealed is null or length(password_sealed) between 29 and 1024),
  -- the pause switch turned round: while false the app never contacts the NAS and never puts it to sleep (off by default)
  automatics       boolean not null default false,
  min_awake_minutes integer not null default 30 check (min_awake_minutes between 0 and 600),
  grace_minutes    integer not null default 10 check (grace_minutes between 0 and 120),
  daily_wake_cap   integer not null default 12 check (daily_wake_cap between 1 and 100),
  -- the nightly care window, in minutes of the local day; from after to means over midnight
  care_from        integer not null default 180 check (care_from between 0 and 1439),
  care_to          integer not null default 225 check (care_to between 0 and 1439 and care_to <> care_from),
  -- the quick buttons: skip this day's windows, stay awake until a moment
  skip_date        date,
  stay_until       timestamptz,
  -- what the loop saw last: since when the NAS has been up, when a reason to stay awake last held, the last read error (a code, never a text of the NAS)
  awake_since      timestamptz,
  last_active_at   timestamptz,
  last_probe_at    timestamptz,
  last_error       text check (last_error is null or length(last_error) <= 64),
  updated_at       timestamptz not null default now()
);
insert into nas (id) values (1);

-- The weekly plan: rows of days (a bit mask, bit 0 = Monday ... bit 6 = Sunday) and a time span in minutes of the local day; to before from means over midnight.
create table windows (
  id         uuid primary key,
  days       smallint not null check (days between 1 and 127),
  from_min   integer not null check (from_min between 0 and 1439),
  to_min     integer not null check (to_min between 0 and 1439 and to_min <> from_min),
  label      text not null default '' check (length(label) <= 80 and label !~ '[[:cntrl:]]'),
  created_at timestamptz not null default now()
);

-- The rules per calling app (PLAN 6): its kind, how often it may wake, the hours it may, and the lease it gets.
create table rules (
  app             text primary key check (app ~ '^[a-z][a-z0-9-]{0,30}$'),
  kind            text not null check (kind in ('ask', 'auto', 'own')),
  wake_every_min  integer not null default 0 check (wake_every_min between 0 and 1440),
  hours_from      integer not null default 0 check (hours_from between 0 and 1439),
  hours_to        integer not null default 0 check (hours_to between 0 and 1439),   -- equal to hours_from: all day
  lease_minutes   integer not null check (lease_minutes between 1 and 1440),
  lease_max       integer not null check (lease_max between 1 and 1440 and lease_max >= lease_minutes)
);
insert into rules (app, kind, wake_every_min, hours_from, hours_to, lease_minutes, lease_max) values
  ('files',  'ask',  0, 0, 0, 30, 240),
  ('paper',  'ask',  0, 0, 0, 15, 60),
  ('jularr', 'ask',  0, 0, 0, 30, 120),
  ('ai',     'auto', 60, 420, 1380, 10, 15),
  ('care',   'own',  0, 0, 0, 120, 120);

create table leases (
  id          uuid primary key,
  app         text not null references rules (app),
  person      text not null default '' check (length(person) <= 80),
  reason      text not null default '' check (length(reason) <= 200),
  started_at  timestamptz not null,
  until       timestamptz not null check (until > started_at),
  renewed_at  timestamptz,
  ended_at    timestamptz,
  end_reason  text check (end_reason is null or end_reason in ('released', 'expired', 'slept'))
);
create index leases_live_idx on leases (until) where ended_at is null;
create index leases_app_idx on leases (app, started_at desc);

-- What was read from the NAS (the last 7 days in full, then one row per day).
create table facts (
  at             timestamptz primary key,
  model          text not null default '',
  dsm_version    text not null default '',
  uptime_seconds bigint not null default 0 check (uptime_seconds >= 0),
  temperature_c  integer,
  connections    integer not null default 0 check (connections >= 0),
  volumes        jsonb not null default '[]',
  disks          jsonb not null default '[]',
  busy           text[] not null default '{}'
);

-- The history (the last 2000): what happened and who asked. Never a password, never a text the NAS sent.
create table events (
  id      bigint generated always as identity primary key,
  at      timestamptz not null,
  kind    text not null check (kind in ('wake', 'sleep', 'lease', 'refused', 'read_failed', 'check', 'settings')),
  app     text not null default '' check (length(app) <= 31),
  person  text not null default '' check (length(person) <= 80),
  detail  text not null default '' check (length(detail) <= 200)
);
create index events_at_idx on events (at desc);
