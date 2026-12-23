-- The rules are there to save power, not to refuse work: the backup and the AI may wake the NAS at any hour (the least time between two wakes and the daily cap stay), and the AI may hold it up to two hours.
-- Only where the owner has not changed the values.
update rules set hours_from = 0, hours_to = 0 where app = 'docker' and hours_from = 180 and hours_to = 300;
update rules set hours_from = 0, hours_to = 0 where app = 'ai' and hours_from = 420 and hours_to = 1380;
update rules set lease_max = 120 where app = 'ai' and lease_max = 15;
