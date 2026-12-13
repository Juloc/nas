-- Rows for the page budget test (PageBudgetTests): run once, before the pages are asked, with the id of the test person as $1.
-- Made-up data only (SEC-06). The NAS app's pages are the settings forms of one row; the one list that grows is the history.
insert into events (at, kind, app, person, detail)
select now() - g * interval '1 minute', (array['wake', 'sleep', 'lease', 'refused', 'read_failed'])[1 + g % 5], 'files', 'Person ' || g, 'Detail ' || g from generate_series(1, 2000) g;
