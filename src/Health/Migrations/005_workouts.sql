-- The training of a person. Every row names its owner (DATA-03); a person's rows go with the person (AUTH-12).
-- The weekly goal in minutes is a row of the table goals: kind 'workout' (no kind of body value has that key), direction 'at_least', target minutes a week.
create table workouts (
  id          uuid primary key,
  user_id     uuid not null references users (id) on delete cascade,
  -- a key of the fixed catalogue in code (Data/Workouts/Workout.cs)
  type        text not null,
  started_at  timestamptz not null,
  -- the day in the person's own time zone when it was written, as for the entries
  day         date not null,
  minutes     int not null check (minutes between 1 and 1440),
  distance_m  int check (distance_m > 0),
  note        text,
  version     int not null default 1,
  -- the fixed columns of every table (DATA-05) and the bin (decision 484)
  created_at  timestamptz not null default now(),
  updated_at  timestamptz not null default now(),
  created_by  uuid,
  updated_by  uuid,
  deleted_at  timestamptz
);
create index workouts_user_idx on workouts (user_id, started_at desc, id desc) where deleted_at is null;
create index workouts_day_idx on workouts (user_id, day) where deleted_at is null;
create index workouts_bin_idx on workouts (deleted_at) where deleted_at is not null;
