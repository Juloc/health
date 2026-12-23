-- The sync with Google Health: what is fetched, how far back it has read, what the last runs brought. The account and its tokens are the base's (outside_accounts). Nothing here holds a value, the name of a device or the account.

-- The Google accounts a person has connected, told apart by a number of their own. Google's id of an account is held here only as a fingerprint (SHA-256 of the person and the id), never an address.
create table google_accounts (
  user_id      uuid not null references users (id) on delete cascade,
  no           int not null,
  fingerprint  text not null,
  primary key (user_id, no),
  unique (user_id, fingerprint)
);

-- the account a fetched row came from: a fetch changes and removes only rows of the account that is connected
alter table entries add column google_account int;
alter table workouts add column google_account int;

create table google_sync (
  user_id        uuid primary key references users (id) on delete cascade,
  -- the kinds the person has switched on
  kinds          text[] not null default array['steps', 'sleep', 'weight', 'pulse', 'water', 'workout'],
  -- the number (google_accounts) the reading so far was made with: another account begins anew
  account_no     int,
  -- the first day the first reading goes back to; per kind the oldest day read so far (a reading that was stopped, or a kind that failed, goes on from there) and the last day its recent days were read
  first_day      date,
  back           jsonb not null default '{}',
  fresh          jsonb not null default '{}',
  -- the kinds the last run could not read
  failed         text[] not null default '{}',
  next_run_at    timestamptz not null default now(),
  -- one run of a person at a time: the run that holds the lease may write; a run that died is over when lease_until has passed
  lease          uuid,
  lease_until    timestamptz,
  -- the last press of "fetch now"
  asked_at       timestamptz,
  last_run_at    timestamptz,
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
  -- the kinds that brought something, and the ones that could not be read
  kinds    text[] not null default '{}',
  failed   text[] not null default '{}',
  error    text check (char_length(error) <= 40)
);
create index google_runs_user_idx on google_runs (user_id, at desc);
