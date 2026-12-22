-- The routines of a person and the days they were done. Every row names its owner (DATA-03); a person's rows go with the person (AUTH-12).
create table routines (
  id          uuid primary key,
  user_id     uuid not null references users (id) on delete cascade,
  name        text not null,
  -- due on these weekdays, one bit each (bit 0 is Monday, bit 6 is Sunday), or a number of times per week: exactly one of the two
  weekdays    smallint check (weekdays between 1 and 127),
  per_week    smallint check (per_week between 1 and 7),
  -- false: paused, so it is never due
  active      boolean not null default true,
  -- the order in the lists, the oldest first
  position    int not null,
  -- the fixed columns of every table (DATA-05) and the bin (decision 484)
  created_at  timestamptz not null default now(),
  updated_at  timestamptz not null default now(),
  created_by  uuid,
  updated_by  uuid,
  deleted_at  timestamptz,
  check ((weekdays is null) <> (per_week is null))
);
create index routines_user_idx on routines (user_id, position);
create index routines_bin_idx on routines (deleted_at) where deleted_at is not null;

-- One tick per routine and day of the person's own calendar. The ticks stay while the routine is in the bin and go with it.
create table routine_days (
  routine_id  uuid not null references routines (id) on delete cascade,
  user_id     uuid not null references users (id) on delete cascade,
  day         date not null,
  created_at  timestamptz not null default now(),
  updated_at  timestamptz not null default now(),
  created_by  uuid,
  updated_by  uuid,
  primary key (routine_id, day)
);
