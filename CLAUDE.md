# Gesundheit: start here

A person's own health record on their own server: body values, training, routines and medicines, private by default.

Built on the shared framework.

`base/` is a copy and is never edited here; a fault or a missing part is mended in the base repository. How an app is built: [base/START.md](base/START.md). What runs and what is open: [docs/STATE.md](docs/STATE.md).

## Special here

- Health data is the most private there is: values, notes and names are sealed in the database; a lost or wrong key loses them (`Workers/KeyFit.cs`, `WrongKeyApp.cs` guard the start).
- Open in the database only what is needed to find and sort (person, kind, day, source); sums and series are computed in C#.
- Upload of an Apple Health export is the only address with a 500 MB body; the limits stand in `ImportLimits`.
- A tool that overwrites without keeping the old state is marked dangerous; deleted values go to the bin for 30 days.
- The app's colour is neutral (near black, near white in dark).

## Where things are

| Path | What |
|---|---|
| `src/Health/Data/Entries` | values and `Kinds.cs`, the fixed catalogue with ranges |
| `src/Health/Logic` | rules, the day rule, sealing |
| `src/Health/Service` | one class per operation, also the AI tools |
| `src/Health/Workers` | key check, sealing of old rows, import |
| `src/Health/Migrations` | numbered SQL, only added |
| `tests/Health.Tests` | tests, `BigExport.cs` makes a large made-up export |
| `deploy/stack` | the Compose stack |
| `store/install.json` | the store entry |

## Look up when needed

- [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md): build and test
- [docs/PLAN.md](docs/PLAN.md): the plan and boundaries to other apps; code comments point to it
- [docs/LESSONS.md](docs/LESSONS.md): mishaps

## Run and check

- Run: `docker compose up -d --build`; without Docker see [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md).
- Test what you changed: `devq nice -n 10 dotnet test --project tests/Health.Tests/Health.Tests.csproj -- --filter-class "*<Name>*"` with `BASE_TEST_DB` set. All checks run on GitHub on every push to `dev`.
- Quick to the dev server, tests run beside it on GitHub; only what touches data, database, sign-in or rights, and a release, waits for green.
