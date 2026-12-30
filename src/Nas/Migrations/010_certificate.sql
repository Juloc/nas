-- The certificate of the NAS (DECISIONS 11): the fingerprint seen at the first connection stays; a different one is refused and kept in cert_seen until an
-- administrator says to trust it.
alter table nas add column cert_pin  text not null default '' check (length(cert_pin) <= 120 and cert_pin !~ '[[:space:][:cntrl:]]');
alter table nas add column cert_seen text not null default '' check (length(cert_seen) <= 120 and cert_seen !~ '[[:space:][:cntrl:]]');
