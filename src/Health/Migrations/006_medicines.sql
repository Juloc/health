-- The medicines of a person, the intakes they ticked and the reminders that were sent. Every row names its owner (DATA-03); a person's rows go with the person (AUTH-12).
create table medicines (
  id          uuid primary key,
  user_id     uuid not null references users (id) on delete cascade,
  name        text not null,
  -- free text, as the person says it ("1 tablet")
  dose        text not null default '',
  -- one bit per weekday (bit 0 is Monday); 127 is daily
  weekdays    smallint not null check (weekdays between 1 and 127),
  -- the times of a day as minutes after midnight in the person's own zone, ascending, 1 to 8
  times       smallint[] not null check (cardinality(times) between 1 and 8),
  from_day    date,
  to_day      date,
  -- false: paused, so nothing is due
  active      boolean not null default true,
  note        text not null default '',
  -- the order in the lists, the oldest first
  position    int not null,
  -- the fixed columns of every table (DATA-05) and the bin (decision 484)
  created_at  timestamptz not null default now(),
  updated_at  timestamptz not null default now(),
  created_by  uuid,
  updated_by  uuid,
  deleted_at  timestamptz,
  check (from_day is null or to_day is null or to_day >= from_day)
);
create index medicines_user_idx on medicines (user_id, position);
create index medicines_bin_idx on medicines (deleted_at) where deleted_at is not null;

-- One row per medicine, local day and time slot (minutes after midnight) that was taken or skipped; an open one has no row. A change of the times of a medicine leaves these as they are.
create table intakes (
  medicine_id uuid not null references medicines (id) on delete cascade,
  user_id     uuid not null references users (id) on delete cascade,
  day         date not null,
  slot        smallint not null check (slot between 0 and 1439),
  state       text not null check (state in ('taken', 'skipped')),
  -- when it was said
  at          timestamptz not null,
  created_at  timestamptz not null default now(),
  updated_at  timestamptz not null default now(),
  created_by  uuid,
  updated_by  uuid,
  primary key (medicine_id, day, slot)
);
create index intakes_user_idx on intakes (user_id, day);

-- "Once" of the reminders: the row is written before the notification is sent, so a second round, a second worker or a restart sends nothing twice.
create table intake_reminders (
  user_id     uuid not null references users (id) on delete cascade,
  day         date not null,
  slot        smallint not null,
  sent_at     timestamptz not null,
  primary key (user_id, day, slot)
);
