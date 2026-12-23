-- Rows for the page budget test (PageBudgetTests): run once, before the pages are asked, with the id of the test person as $1.
-- Made-up data only (SEC-06). Every list of the app should have 10 000 rows here, so a page that asks in a loop or draws everything is red.
-- 10 000 entries spread over the seven kinds, a few a day, so Heute reads the newest of each kind and a list of one kind pages through about 1 400 rows.
with goals_of_the_person as (
  -- goals, so Heute draws its rings and the page of a kind its goal line (one statement: the script takes one parameter)
  insert into goals (user_id, kind, direction, target, target2)
  values ($1, 'steps', 'at_least', 8000, null), ($1, 'water', 'at_least', 2, null), ($1, 'weight', 'at_most', 80, null), ($1, 'bp', 'around', 120, 80), ($1, 'workout', 'at_least', 150, null)),
workouts_of_the_person as (
  -- 10 000 training, every 37 minutes back, so the current week is full and the page is bounded
  insert into workouts (id, user_id, type, started_at, day, minutes, distance_m, note)
  select gen_random_uuid(), $1, (array['run', 'walk', 'bike', 'strength', 'swim', 'yoga', 'other'])[1 + g % 7], now() - g * interval '37 minutes', (now() - g * interval '37 minutes')::date, 1 + g % 90, case when g % 2 = 0 then 1000 + g % 9000 end, case when g % 9 = 0 then 'A note ' || g end
  from generate_series(1, 10000) g),
routines_of_the_person as (
  -- a generous number of routines, all due today, so Heute draws a row for each (40 is far more than a person has)
  insert into routines (id, user_id, name, weekdays, position)
  select gen_random_uuid(), $1, 'Routine ' || g, 127, g from generate_series(1, 40) g),
imports_of_the_person as (
  -- earlier imports, so "Quellen" lists them; its table of the newest values reads the 10 000 rows below
  insert into imports (id, user_id, file_kind, state, zone, started_at, taken_at, counts, from_day, to_day)
  select gen_random_uuid(), $1, 'apple', 'taken', 'UTC', now() - g * interval '1 day', now() - g * interval '1 day', '{"weight": 100}'::jsonb, current_date - 400, current_date from generate_series(1, 50) g),
medicines_of_the_person as (
  -- a generous number of medicines with two times each, so the page and the card of Heute are walked full (30 is far more than a person has)
  insert into medicines (id, user_id, name, dose, weekdays, times, position)
  select gen_random_uuid(), $1, 'Medicine ' || g, '1 tablet', 127, array[480, 1200]::smallint[], g from generate_series(1, 30) g)
insert into entries (id, user_id, kind, at, day, value, value2, source, note)
select gen_random_uuid(), $1, k.kind, now() - g * interval '37 minutes', (now() - g * interval '37 minutes')::date,
       case k.kind when 'weight' then 70 + g % 15 when 'sleep' then 5 + (g % 40) / 10.0 when 'pulse' then 50 + g % 20 when 'bp' then 110 + g % 30
                   when 'steps' then 3000 + g % 9000 when 'water' then 1 + (g % 25) / 10.0 else 1 + g % 5 end,
       case when k.kind = 'bp' then 70 + g % 20 end, 'hand', case when g % 9 = 0 then 'A note ' || g end
from generate_series(1, 10000) g
cross join lateral (select (array['weight', 'sleep', 'pulse', 'bp', 'steps', 'water', 'mood'])[1 + g % 7] as kind) k;
