-- The goals of a person: at most one per kind. Every row names its owner (DATA-03); a person's goals go with the person (AUTH-12).
create table goals (
  user_id    uuid not null references users (id) on delete cascade,
  -- the key of a kind of the fixed catalogue in code (Data/Entries/Kinds.cs)
  kind       text not null,
  direction  text not null check (direction in ('at_least', 'at_most', 'around')),
  -- the number aimed at, in the unit of the kind; for steps and water it counts per day
  target     numeric not null,
  -- blood pressure only: the lower value
  target2    numeric,
  -- the fixed columns of every table (DATA-05)
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  created_by uuid,
  updated_by uuid,
  primary key (user_id, kind)
);
