-- The backup target other apps may ask for (STATE 3b): the one user and shared folder this app made on the NAS, so it can tell its own from the owner's.
-- Never a password column: the password is made per request, goes out in that one answer and is not kept anywhere.
create table backup_target (
  id            smallint primary key default 1 check (id = 1),
  user_name     text not null check (user_name ~ '^[a-z][a-z0-9-]{0,31}$'),
  folder        text not null check (folder ~ '^[a-z][a-z0-9-]{0,31}$'),
  -- 0 while the app has claimed the names but not finished (a step failed); a target with port 0 is not yet "made" and GET answers 404
  sftp_port     integer not null check (sftp_port between 0 and 65535),
  host_key_alg  text not null default '' check (length(host_key_alg) <= 64 and host_key_alg !~ '[[:space:][:cntrl:]]'),
  host_key_fp   text not null default '' check (length(host_key_fp) <= 100 and host_key_fp !~ '[[:space:][:cntrl:]]'),
  -- the connected app that asked for it (its name here, a row of rules or "?")
  made_for      text not null check (length(made_for) between 1 and 31),
  made_at       timestamptz not null,
  renewed_at    timestamptz
);

-- the history gets a line for it: "made" or "renewed", with the app and never a secret
alter table events drop constraint events_kind_check;
alter table events add constraint events_kind_check check (kind in ('wake', 'sleep', 'lease', 'refused', 'read_failed', 'check', 'settings', 'backup'));
