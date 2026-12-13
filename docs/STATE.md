# health: state (2026-12-13)

- **Done:** plan ([PLAN.md](PLAN.md)); mockups; repository from base 2.0.1-dev.8; slice 1 merged into `dev`: table `entries`, the fixed catalogue of kinds, services `CreateEntry`, `ReadToday`, `ReadKindEntries`, `ReadEntry`, `DeleteEntry`, pages Heute (`/`), `/entries/new`, `/kind/{kind}`, the question before a delete; tests for DATA-03, the admin rule and the kind ranges.
- **Not done:** everything after slice 1 of PLAN.md (Verlauf chart, goals, routines, Freigaben, import, ...). Delete asks a plain question: no undo toast (the table has no bin).
- **Decided by the owner (2026-12-13, through the coordinator):** build now; health keeps the meal log and cook writes "eaten" on the person's press; shared PostgreSQL by default, switchable to an own database, as in every app.
- **Open for the owner:** making the repository public (then the full test runs on GitHub).
- **Checked 2026-12-13 23:20:** `base/tools/check.sh` green (build, tests, budgets, walkthrough); Heute and the new-entry page looked at, 375 px light and 1440 px dark.
- **Next step (in this order):** (1) Heute at 375 px: the value wraps under the row because the spark takes the width; put the spark smaller or under the name on the phone; (2) hide the lower-value field unless the kind is blood pressure; better icons for pulse, steps, water and mood; (3) slice 2 of PLAN.md (Verlauf per kind with chart). Base dev.9 exists; sync before slice 2.
