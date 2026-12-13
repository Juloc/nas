-- "Dauerverbindungen": client addresses (the home server) whose idle share connections do not keep the NAS awake. Plain IP addresses, at most 20.
alter table nas add column permanent_clients text[] not null default '{}' check (cardinality(permanent_clients) <= 20);
