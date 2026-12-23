-- The sync with Google Health: what is fetched, how far back it has read, what the last runs brought. The account and its tokens are the base's (outside_accounts). Nothing here holds a value, the name of a device or the account.
create table google_sync (
  user_id        uuid primary key references users (id) on delete cascade,
  -- the kinds the person has switched on
  kinds          text[] not null default array['steps', 'sleep', 'weight', 'pulse', 'water', 'workout'],
  -- the first day the first reading goes back to, and the oldest day read so far (a reading that was stopped goes on from there)
  first_day      date,
  back_to        date,
  next_run_at    timestamptz not null default now(),
  -- one run of a person at a time: the run that holds the lease may write; a run that died is over when lease_until has passed
  lease          uuid,
  lease_until    timestamptz,
  -- the last press of "fetch now"
  asked_at       timestamptz,
  last_run_at    timestamptz,
  last_ok_at     timestamptz,
  last_error     text check (char_length(last_error) <= 40),
  fail_streak    int not null default 0,
  -- the one notification "connect again" for this connection has been sent
  told_reconnect boolean not null default false,
  -- the moments at which a disconnect moved fetched values to the bin: each can be brought back for 30 days
  binned         timestamptz[] not null default '{}'
);
create index google_sync_due_idx on google_sync (next_run_at);

create table google_runs (
  id       uuid primary key,
  user_id  uuid not null references users (id) on delete cascade,
  at       timestamptz not null,
  added    int not null,
  changed  int not null,
  removed  int not null,
  -- the kinds that brought something
  kinds    text[] not null default '{}',
  error    text check (char_length(error) <= 40)
);
create index google_runs_user_idx on google_runs (user_id, at desc);
