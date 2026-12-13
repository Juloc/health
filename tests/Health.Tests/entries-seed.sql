-- One entry of the person $1 with a made-up note, for the security tests of the entries (EntryTests). Made-up data only (SEC-06).
insert into entries (id, user_id, kind, at, day, value, source, note)
values ('00000000-0000-7000-8000-000000000e01', $1, 'weight', now(), current_date, 87.3, 'hand', 'note-of-the-owner-xyzzy');
