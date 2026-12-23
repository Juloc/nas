-- Who made and last changed a rule or a window, and when (the two columns of their tables). The rules of before have no known time or name; the windows of before keep their creation time.
alter table rules
  add column created_at timestamptz,
  add column created_by text not null default '' check (length(created_by) <= 80),
  add column updated_at timestamptz,
  add column updated_by text not null default '' check (length(updated_by) <= 80);

alter table windows
  add column created_by text not null default '' check (length(created_by) <= 80),
  add column updated_at timestamptz,
  add column updated_by text not null default '' check (length(updated_by) <= 80);
