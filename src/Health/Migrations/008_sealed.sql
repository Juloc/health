-- The private part of a row is one sealed text (the base's RowSecret): values, notes, medicines, goals and the names of devices. The server seals the rows it finds at its start, in C#, before it answers, and empties the plain columns; a later
-- migration drops them. Open stay the person, ids, kinds, types, days and times, sources, keys, flags and dates. A row is either plain or sealed: the checks hold that.
alter table entries
  add column sealed text,
  alter column value drop not null,
  add constraint entries_sealed_or_plain check (case when sealed is null then value is not null else value is null and value2 is null and note is null and source_name is null end);

alter table workouts
  add column sealed text,
  alter column minutes drop not null,
  add constraint workouts_sealed_or_plain check (case when sealed is null then minutes is not null else minutes is null and distance_m is null and note is null and source_name is null end);

alter table goals
  add column sealed text,
  alter column target drop not null,
  add constraint goals_sealed_or_plain check (case when sealed is null then target is not null else target is null and target2 is null end);

alter table medicines
  add column sealed text,
  alter column name drop not null,
  alter column dose drop not null,
  alter column dose drop default,
  alter column note drop not null,
  alter column note drop default,
  add constraint medicines_sealed_or_plain check (case when sealed is null then name is not null else name is null and dose is null and note is null end);

alter table import_items
  add column sealed text,
  alter column value drop not null,
  add constraint import_items_sealed_or_plain check (case when sealed is null then value is not null else value is null and value2 is null and minutes is null and distance_m is null and source_name is null end);

-- Whether old versions of rows may still lie in the table files: the start then runs a vacuum, also after a start that was stopped in between.
create table sealing (
  one      boolean primary key default true check (one),
  unclean  boolean not null
);
insert into sealing (unclean) values (true);
