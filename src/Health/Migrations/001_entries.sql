-- The body values of a person, one row per measurement (docs/PLAN.md, "Data"). Every row names its owner (DATA-03); a person's rows go with the person (AUTH-12).
create table entries (
  id          uuid primary key,
  user_id     uuid not null references users (id) on delete cascade,
  -- the key of a kind of the fixed catalogue in code (Data/Entries/Kinds.cs): weight, sleep, pulse, bp, steps, water, mood
  kind        text not null,
  at          timestamptz not null,
  -- the day of the person's own calendar at that moment (a local date, so a night's sleep stays on the day it was written down)
  day         date not null,
  value       numeric not null,
  -- the second value of a kind that has two (blood pressure: value is the systolic, value2 the diastolic)
  value2      numeric,
  -- where the value came from: 'hand' now; later import and account sources
  source      text not null default 'hand',
  note        text,
  created_at  timestamptz not null default now()
);
-- Heute reads the newest values of each kind, a list of one kind reads newest first, both along this index
create index entries_user_kind_at_idx on entries (user_id, kind, at desc);
