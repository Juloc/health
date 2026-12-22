-- Where a value came from, and the imports of a file (the plan "Abgleich: Google Health und Apple Health").
alter table entries
  -- the device or app a fetched value came from
  add column source_name text check (char_length(source_name) <= 100),
  -- the identity of a fetched value; one per person, also for rows in the bin, so a deleted value never comes back
  add column external_key text,
  add column import_id uuid,
  -- the person changed a fetched value: nothing overwrites it
  add column edited boolean not null default false,
  -- when "undo the import" moved the row to the bin: a row with deleted_at = undone_at may be taken again, a row the person deleted may not
  add column undone_at timestamptz;
alter table workouts
  add column source text not null default 'hand',
  add column source_name text check (char_length(source_name) <= 100),
  add column external_key text,
  add column import_id uuid,
  add column edited boolean not null default false,
  add column undone_at timestamptz;
create unique index entries_external_idx on entries (user_id, external_key) where external_key is not null;
create unique index workouts_external_idx on workouts (user_id, external_key) where external_key is not null;
create index entries_import_idx on entries (import_id) where import_id is not null;
create index workouts_import_idx on workouts (import_id) where import_id is not null;
-- the rule "one source counts per day" looks here (Data/Entries/DayRule.cs)
create index entries_user_kind_day_idx on entries (user_id, kind, day) where deleted_at is null;

create table imports (
  id           uuid primary key,
  user_id      uuid not null references users (id) on delete cascade,
  -- the kind of file: 'apple'
  file_kind    text not null check (file_kind in ('apple')),
  state        text not null check (state in ('reading', 'ready', 'taken', 'failed', 'cancelled', 'undone')),
  -- a stable code, never a message, a value or a name
  error        text,
  -- the person's time zone when the file came in: the days are counted in it
  zone         text not null,
  -- after taking: the rows taken per kind
  counts       jsonb,
  from_day     date,
  to_day       date,
  started_at   timestamptz not null,
  finished_at  timestamptz,
  taken_at     timestamptz,
  undone_at    timestamptz,
  created_at   timestamptz not null default now(),
  updated_at   timestamptz not null default now(),
  created_by   uuid,
  updated_by   uuid
);
-- at most one run per person at a time
create unique index imports_one_run_idx on imports (user_id) where state in ('reading', 'ready');
create index imports_user_idx on imports (user_id, started_at desc);

-- What a file would bring, between reading and taking: emptied when the run is taken or cancelled.
create table import_items (
  import_id    uuid not null references imports (id) on delete cascade,
  user_id      uuid not null references users (id) on delete cascade,
  -- a kind of body value, or 'workout'
  kind         text not null,
  -- the type of a training
  type         text,
  at           timestamptz not null,
  day          date not null,
  value        numeric,
  value2       numeric,
  minutes      int,
  distance_m   int,
  source_name  text,
  external_key text not null,
  primary key (import_id, external_key)
);

-- The identities of fetched values the person deleted and the bin has removed for good: they do not come back.
create table import_gone (
  user_id      uuid not null references users (id) on delete cascade,
  external_key text not null,
  created_at   timestamptz not null default now(),
  primary key (user_id, external_key)
);
create function import_keep_gone() returns trigger language plpgsql as $$
begin
  -- not for a row that only "undo the import" moved to the bin, and not while the person's account is being removed
  if old.external_key is not null and old.deleted_at is not null and old.deleted_at is distinct from old.undone_at
     and exists (select 1 from users where id = old.user_id) then
    insert into import_gone (user_id, external_key) values (old.user_id, old.external_key) on conflict do nothing;
  end if;
  return null;
end $$;
create trigger entries_keep_gone after delete on entries for each row execute function import_keep_gone();
create trigger workouts_keep_gone after delete on workouts for each row execute function import_keep_gone();
