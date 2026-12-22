-- The fixed columns of every table (DATA-05) and the bin (decision 484): an entry that is deleted goes to the bin for 30 days instead of being removed.
alter table entries
  add column updated_at timestamptz not null default now(),
  -- who made and who last changed the row: the person themself now, the account or an import later (null: the system)
  add column created_by uuid,
  add column updated_by uuid,
  -- null: live; a time: in the bin (every read says deleted_at is null)
  add column deleted_at timestamptz;
update entries set created_by = user_id, updated_by = user_id, updated_at = created_at;
create index entries_bin_idx on entries (deleted_at) where deleted_at is not null;
