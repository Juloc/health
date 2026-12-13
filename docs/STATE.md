# health: state (2026-12-13)

- **Done:** plan ([PLAN.md](PLAN.md)); mockups; repository from base 2.0.1-dev.8; slice 1 on branch `slice-1-entries` (not merged): table `entries`, the fixed catalogue of kinds, services `CreateEntry`, `ReadToday`, `ReadKindEntries`, `ReadEntry`, `DeleteEntry`, pages Heute (`/`), `/entries/new`, `/kind/{kind}`, the question before a delete; tests for DATA-03, the admin rule and the kind ranges.
- **Not done:** everything after slice 1 of PLAN.md (Verlauf chart, goals, routines, Freigaben, import, ...). Delete asks a plain question: no undo toast (the table has no bin).
- **Open for the owner:** (1) the line with cook for meals (proposal: health keeps the meal log, cook writes "eaten" on the person's press); (2) confirm the reading of "ganz normal, beide Optionen wie immer" as: shared PostgreSQL by default, switchable to an own database, no sealed values.
- **Next:** look at Heute at 375 px and wide, light and dark; slice 2 (Verlauf per kind).
