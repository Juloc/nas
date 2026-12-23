-- The notices to the administrators: one row per kind of trouble, so that what was told survives a restart. told_at: the last time; slept: the NAS has been asleep since (the "did not sleep" notice waits for that).
create table notices (
  kind    text primary key check (kind in ('wake_failed', 'stayed_awake', 'backup_failed')),
  told_at timestamptz,
  slept   boolean not null default false
);
insert into notices (kind) values ('wake_failed'), ('stayed_awake'), ('backup_failed');

-- since when the NAS has been awake with nothing but open connections, unreadable facts or a sick disk to hold it (null: it is not)
alter table nas add column stuck_since timestamptz;
