-- Which devices held the NAS awake at the last look of the loop: [{"Type","Client","Active"}], empty when none did or the NAS is asleep. Only the state of now, never a history of who was connected.
alter table nas add column awake_by jsonb not null default '[]';
