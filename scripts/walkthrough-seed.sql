-- Rows for the walkthrough (tools/walkthrough.sh): run once in its throwaway database, after the test account exists.
-- Made-up data only (SEC-06). Every list and table is walked with rows in it, one title long enough to wrap on a phone, and notes on some.
-- Body values of the first person for Heute and the list of a kind: all seven kinds, several rows each, a note on some, one note long enough to wrap on a phone, a day with more than one entry. Made-up values.
insert into entries (id, user_id, kind, at, day, value, value2, source, note)
select gen_random_uuid(), u.id, k.kind, t.at, t.at::date,
       case k.kind when 'weight' then 81.2 - g.n * 0.3 when 'sleep' then 6 + (g.n % 4) * 0.5 when 'pulse' then 62 - g.n % 5 when 'bp' then 118 + g.n % 7
                   when 'steps' then 4000 + g.n * 610 when 'water' then 1.2 + (g.n % 5) * 0.2 else 1 + g.n % 5 end,
       case when k.kind = 'bp' then 76 + g.n % 5 end,
       case when g.n % 6 = 5 then 'import:walkthrough' else 'hand' end,
       case when g.n % 4 = 1 then 'A note with a few words.'
            when g.n = 3 then 'A long note that has to wrap on a phone because it says rather more than a note usually does, with enough words to need a third line.' end
from unnest(array['weight', 'sleep', 'pulse', 'bp', 'steps', 'water', 'mood']) with ordinality as k(kind, ord)
cross join generate_series(0, 8) as g(n)
cross join lateral (select now() - make_interval(hours => g.n * 22 + k.ord::int) as at) t
cross join (select id from users order by created_at limit 1) u;

-- Three more people for the people pages: one active, one blocked, one invited who has no link any more (a link is a secret nobody can write into a file). Made-up names, no password and no key that anybody could use.
insert into users (id, name, password_hash, totp_secret, totp_confirmed, roles, state) values
  ('00000000-0000-7000-8000-0000000000a1', 'ines', '', '', true, array['member'], 'active'),
  ('00000000-0000-7000-8000-0000000000a2', 'noor', '', '', true, array['viewer'], 'blocked'),
  ('00000000-0000-7000-8000-0000000000a3', 'omar', '', '', false, array['member'], 'invited');

-- What this app is connected to (CONTRACT-03, the asking half; the page /settings/connect): the hub (with the sign-in client and the AI connection its connect made) and another app. Made-up names and addresses; no key (the hub's key is the hub's setting).
insert into app_connections (id, origin, kind, name, base_url, key_sealed, scopes, app_id, signin_issuer, ai_base, linked_at) values
  ('00000000-0000-7000-8000-0000000000d1', 'https://hub.example', 'hub', 'hub.example', 'https://hub.example', null, array['ai', 'signin'], 'app-seed-1', 'https://hub.example', 'https://ai.example', now() - interval '2 days'),
  ('00000000-0000-7000-8000-0000000000d2', 'https://notes.example', 'app', 'notes.example', 'https://notes.example', null, array['notes.read'], 'app-seed-2', null, null, now() - interval '5 hours');

-- Four access tokens for the page of the tokens (1.3): a live one with all rights that was used, a live read-only one made by the administrator for another person, one that has ended, one that was taken back. Made-up names; the hashes are filler no token hashes to.
insert into access_tokens (id, user_id, name, hash, read_only, created_at, created_by, expires_at, last_used_at, revoked_at)
select t.id::uuid, coalesce(t.person_id, u.id), t.name, 'seed-filler-hash-not-a-token-' || t.n, t.read_only, now() - interval '20 days', u.id, now() + t.ends, t.used, t.revoked
from (values
  (1, '00000000-0000-7000-8000-0000000000e1', null::uuid, 'Claude on the laptop, with a name long enough to wrap on a phone', false, interval '70 days', now() - interval '3 hours', null::timestamptz),
  (2, '00000000-0000-7000-8000-0000000000e2', '00000000-0000-7000-8000-0000000000a1'::uuid, 'Reading list sync', true, interval '160 days', null::timestamptz, null::timestamptz),
  (3, '00000000-0000-7000-8000-0000000000e3', null::uuid, 'Old script', false, interval '-2 days', now() - interval '12 days', null::timestamptz),
  (4, '00000000-0000-7000-8000-0000000000e4', null::uuid, 'Test token', true, interval '30 days', null::timestamptz, now() - interval '1 day')
) as t(n, id, person_id, name, read_only, ends, used, revoked)
cross join (select id from users order by created_at limit 1) as u;

-- Notifications of the first person (SHELL-05, decision 399): three apps, one read, a warning and a danger one, a link and one without, one long body, so the page, the centre and the sheet are walked with a list in it. Made-up text.
insert into notifications (user_id, app, kind, title, body, link, level, created_at, read_at)
select u.id, t.app, t.kind, t.title, t.body, t.link, t.level, now() - t.ago, t.read_at
from (select id from users order by created_at limit 1) as u, (values
  ('health', 'entry.saved', 'An entry was saved', 'Made up for the walkthrough.', '/', 'ok', interval '5 minutes', null::timestamptz),
  ('health', 'backup.late', 'The backup is late', 'It has not run since yesterday evening; a long line so the row has to wrap on a phone and still reads well.', '/settings', 'warn', interval '3 hours', null),
  ('calendar', 'sync.failed', 'The calendar could not be read', 'The address answered with an error.', 'https://calendar.example/status', 'danger', interval '1 day', null),
  ('notes', 'note.shared', 'A note was shared with you', '', null, 'info', interval '2 days', now() - interval '1 day')
) as t(app, kind, title, body, link, level, ago, read_at);

-- Goals of the first person, so Heute shows "Ziele heute" and the page of a kind its goal line; the weight rises towards its goal, so its change is drawn in the good colour. Made-up values.
insert into goals (user_id, kind, direction, target, target2)
select u.id, g.kind, g.direction, g.target, g.target2
from (select id from users order by created_at limit 1) as u,
  (values ('steps', 'at_least', 8000, null::numeric), ('water', 'at_least', 2, null), ('weight', 'at_least', 85, null), ('bp', 'around', 120, 80)) as g(kind, direction, target, target2);

-- Routines of the first person: a daily one ticked today, one on some weekdays with a long name that wraps on a phone, one per week, a paused one; some ticks of earlier days for the week strip and the year grid. Made-up names.
insert into routines (id, user_id, name, weekdays, per_week, active, position)
select r.id::uuid, u.id, r.name, r.weekdays, r.per_week, r.active, r.position
from (select id from users order by created_at limit 1) as u, (values
  ('00000000-0000-7000-8000-0000000000f1', 'Stretch ten minutes', 127, null::int, true, 1),
  ('00000000-0000-7000-8000-0000000000f2', 'A walk after dinner, with a name long enough to need a second line on a phone', 21, null, true, 2),
  ('00000000-0000-7000-8000-0000000000f3', 'Water the plants', null, 3, true, 3),
  ('00000000-0000-7000-8000-0000000000f4', 'Cold shower', 127, null, false, 4)
) as r(id, name, weekdays, per_week, active, position);
insert into routine_days (routine_id, user_id, day)
select r.id, r.user_id, current_date - g.n
from routines r cross join generate_series(0, 120) as g(n)
where (r.position = 1 and g.n % 3 = 0) or (r.position = 3 and g.n % 9 = 1);

-- Training of the first person: several types over this week and the last, one long note that wraps on a phone, and the weekly goal. Made-up values.
insert into workouts (id, user_id, type, started_at, day, minutes, distance_m, note)
select gen_random_uuid(), u.id, t.type, now() - make_interval(hours => t.hours), (now() - make_interval(hours => t.hours))::date, t.minutes, t.distance_m, t.note
from (select id from users order by created_at limit 1) as u,
  (values (1, 'run', 30, 5200, 'A note with a few words.'), (2, 'yoga', 20, null::int, null::text), (26, 'bike', 75, 24000, null),
          (50, 'strength', 45, null, 'A long note that has to wrap on a phone because it says rather more than a note usually does, with enough words to need a third line.'),
          (75, 'swim', 40, 1500, null), (100, 'walk', 60, 4300, null), (190, 'other', 25, null, null)) as t(hours, type, minutes, distance_m, note);
insert into goals (user_id, kind, direction, target)
select id, 'workout', 'at_least', 150 from users order by created_at limit 1;

-- Medicines of the first person: two times a day, one on some weekdays with a long name that wraps on a phone, a paused one; one intake of today taken, one skipped. Made-up names.
insert into medicines (id, user_id, name, dose, weekdays, times, active, position)
select m.id::uuid, u.id, m.name, m.dose, m.weekdays, m.times::smallint[], m.active, m.position
from (select id from users order by created_at limit 1) as u, (values
  ('00000000-0000-7000-8000-0000000000b1', 'Example tablet', '1 tablet', 127, '{480,1200}', true, 1),
  ('00000000-0000-7000-8000-0000000000b2', 'Made-up drops with a name long enough to need a second line on a phone', '10 drops', 127, '{480}', true, 2),
  ('00000000-0000-7000-8000-0000000000b3', 'Old example', '', 21, '{720}', false, 3)
) as m(id, name, dose, weekdays, times, active, position);
insert into intakes (medicine_id, user_id, day, slot, state, at)
select m.id, m.user_id, current_date, 480, case when m.position = 1 then 'taken' else 'skipped' end, now() from medicines m where m.position <= 2;

-- The sources of the first person: values that came from a file (a device name each), a taken import that can still be taken back, a failed one and one that waits to be taken, with what it would bring. All made up.
-- (A run that is still being read cannot stand in a seed: the worker takes it at once. SourcesTests covers that state.)
-- The waiting one is dated behind the three newest, so "Quellen" is walked with its drop area while the page of that run is still walked too.
insert into imports (id, user_id, file_kind, state, zone, started_at, finished_at, taken_at, counts, from_day, to_day, error)
select i.id::uuid, u.id, 'apple', i.state, 'Europe/Berlin', now() - make_interval(days => i.age), case when i.state = 'ready' then now() else now() - make_interval(days => i.age) end, case when i.state = 'taken' then now() - make_interval(days => i.age) end,
       case when i.state = 'taken' then '{"weight": 212, "steps": 1702, "sleep": 640}'::jsonb end, case when i.state = 'taken' then current_date - 2100 end, case when i.state = 'taken' then current_date end, i.error
from (select id from users order by created_at limit 1) as u, (values
  ('00000000-0000-7000-8000-000000000a01', 'taken', 3, null::text),
  ('00000000-0000-7000-8000-000000000a02', 'failed', 4, 'import.not_health'),
  ('00000000-0000-7000-8000-000000000a03', 'ready', 20, null),
  ('00000000-0000-7000-8000-000000000a04', 'taken', 8, null),
  ('00000000-0000-7000-8000-000000000a05', 'taken', 12, null)
) as i(id, state, age, error);
insert into entries (id, user_id, kind, at, day, value, source, source_name, external_key, import_id)
select gen_random_uuid(), u.id, v.kind, now() - make_interval(hours => v.hours), (now() - make_interval(hours => v.hours))::date, v.value, 'apple', v.device, 'seed-' || v.hours, '00000000-0000-7000-8000-000000000a01'
from (select id from users order by created_at limit 1) as u,
  (values ('weight', 30, 82.4, 'Made-up scale'), ('pulse', 31, 58, 'Made-up watch'), ('steps', 32, 6412, 'A made-up watch with a name long enough to be cut on a phone'), ('sleep', 33, 7.17, 'Made-up watch')) as v(kind, hours, value, device);
insert into import_items (import_id, user_id, kind, type, at, day, value, value2, source_name, external_key)
select '00000000-0000-7000-8000-000000000a03', u.id, k.kind, case when k.kind = 'workout' then 'run' end, (current_date - g * k.every) + time '07:00', current_date - g * k.every,
       case k.kind when 'weight' then 80 + (g % 9) * 0.6 + g / 25.0 when 'steps' then 4000 + g % 7000 when 'sleep' then 6 + (g % 20) / 10.0 when 'bp' then 118 + g % 14 when 'pulse' then 54 + g % 10 else 20 + g % 40 end,
       case when k.kind = 'bp' then 76 + g % 8 end, k.device, k.kind || '-' || g
from (select id from users order by created_at limit 1) as u,
  (values ('weight', 90, 21, 'Made-up scale'), ('steps', 300, 6, 'Made-up iPhone'), ('sleep', 100, 9, 'Made-up watch'), ('bp', 24, 40, 'Made-up cuff'), ('pulse', 80, 20, 'Made-up watch'), ('workout', 30, 30, 'Made-up watch')) as k(kind, n, every, device)
cross join lateral generate_series(1, k.n) as g;

-- A few older weights by hand inside the span of the waiting file, so its course has both lines.
insert into entries (id, user_id, kind, at, day, value, source)
select gen_random_uuid(), u.id, 'weight', (current_date - g * 45) + time '07:00', current_date - g * 45, 84 - g % 4 * 0.5, 'hand'
from (select id from users order by created_at limit 1) as u cross join generate_series(2, 14) as g;

-- Google Health of the first person: connected, the first year still being read, the last three fetches, so the card of "Quellen" and its dialogs are walked. No token (nothing is ever asked at Google) and the next run far off. Made up.
insert into outside_accounts (user_id, provider, account_label, scopes, state)
select u.id, 'google', 'made-up-account-4711', 'https://www.googleapis.com/auth/googlehealth.sleep.readonly', 'connected'
from (select id from users order by created_at limit 1) as u;
insert into google_sync (user_id, first_day, back, next_run_at, last_run_at)
select u.id, current_date - 365, (select jsonb_object_agg(k, current_date - 126) from unnest(array['steps', 'sleep', 'weight', 'pulse', 'water', 'workout']) as k), now() + interval '6 hours', now() - interval '12 minutes'
from (select id from users order by created_at limit 1) as u;
insert into google_runs (id, user_id, at, added, changed, removed, kinds, error)
select gen_random_uuid(), u.id, now() - r.ago, r.added, r.changed, 0, r.kinds, r.error
from (select id from users order by created_at limit 1) as u,
  (values (interval '12 minutes', 3, 0, array['steps', 'weight', 'pulse'], null::text), (interval '42 minutes', 0, 0, array[]::text[], 'google.rate_limited'), (interval '6 hours', 0, 0, array[]::text[], null)) as r(ago, added, changed, kinds, error);
insert into entries (id, user_id, kind, at, day, value, source, source_name, external_key)
select gen_random_uuid(), u.id, v.kind, now() - make_interval(hours => v.hours), (now() - make_interval(hours => v.hours))::date, v.value, 'google', v.device, 'seed-google-' || v.hours
from (select id from users order by created_at limit 1) as u,
  (values ('steps', 2, 6412, null::text), ('weight', 3, 82.4, 'Made-up scale'), ('sleep', 4, 7.17, 'Made-up watch')) as v(kind, hours, value, device);
