# health: plan (2026-12-11)

Status: **plan, the owner answered the form on 2026-12-12; not built.** Nothing is built, no repository exists. Building starts only after the owner's yes. Earlier draft: [SCOPE-QUESTIONS.md](SCOPE-QUESTIONS.md) (its first form was never answered; the form of this plan replaces it). Mockups: `mockup-*.png` in this folder.

## What the app is for

health is the person's **own record of body and routines**: what I did (training, steps), how I am (weight, sleep, resting pulse, blood pressure, mood) and which small routines I keep (water, stretching, vitamin). It shows the course over time against the person's own goals, and it lets the person decide, item by item, what anyone else may see.

It is a **record, not a doctor**: no diagnoses, no medical advice, no "your value is bad" judgement; values are shown against the person's own goal and own past only.

## Boundary with the other apps

Agreed between the two chiefs on 2026-11-27 (see `../life/HANDOVER.md` and `../life/docs/SCOPE-QUESTIONS.md`); the owner still confirms.

| App | Owns | Gets from health |
|---|---|---|
| **health** | all health data per person; goals and routines inside health; the releases | nothing |
| **life** (game layer) | XP, levels, streaks, quests, rewards | capability `health.progress` v1, per person and day: training done (yes/no, minutes), steps; "goal reached" later. Only items the person released. Never weight, sleep, pulse, blood pressure, mood or medication. |
| **calendar** | when a routine is planned | nothing in 1.0 (later maybe "training done" to tick a block off) |
| **JulOS** | sign-in, AI gateway, desk | a desk widget of the person's own values, on that person's own desk only |
| **cook** (with pantry and the shopping list in todo) | recipes, meal plan, nutrition per recipe, the family's likes and dislikes | nothing by default. cook writes "eaten: this meal, this portion" into health's meal log through a health write tool, only when the person presses it (proposal, see Decisions) |
| **AI app** (life agent) | the plan suggestions: healthier recipes, a week of meals, the shopping list | reads health through the read tools, only when the person turned them on; writes nothing itself, every change is a card the person presses |

Line between routines: **calendar plans the time, health records what was done.** "Routine done" for life comes from calendar; health's own routine ticks stay inside health unless released.

## Main screens

1. **Heute** (start page): today's goals as rings (steps, training minutes, water), the routines of the day as tick rows, the last body values with a small spark line each, one big "+ Eintrag" button. Phone: one column; wide: rings and routines left, values right.
2. **Verlauf** (one kind, e.g. weight): chart for week / month / year with the goal line, the numbers trio (now, change, average), the list of entries with their source (by hand, import, watch); edit and delete per row.
3. **Training**: list by week (kind, minutes, distance, note), week total against the goal.
4. **Freigaben** (who sees what): one table, rows = kinds of data, columns = the other person, life, the desk widget, the AI. Every switch off by default; a plain line on top says "Niemand sieht deine Werte" until something is on. Every change is listed with its date and can be taken back.
5. **Import**: drop a phone export file, see a preview (how many new, how many already there, which range), confirm; later: connected watch account with "last fetched".
6. **Einstellungen**: units, goals, which kinds show on Heute, export of all own data, **delete all my health data**.

Mockups made: Heute, Verlauf (weight), Freigaben; each at 375 px and 1440 px, light.

## Data (plain SQL, every person row has `user_id`, DATA-03)

| Table | Holds |
|---|---|
| `kinds` | fixed catalogue (weight kg, sleep h, resting pulse bpm, blood pressure sys/dia, steps, water l, mood 1–5) plus own kinds of a person (name, unit, decimals) |
| `entries` | `user_id`, `kind`, `at` (UTC) and `day` (local date), `value` (and `value2` for blood pressure), `source` (`hand`, `import:<run>`, `account:<id>`), `note`; unique on (`user_id`, `kind`, `at`, `source`) so an import twice adds nothing |
| `workouts` | `user_id`, `day`, `start`, `type`, `minutes`, `distance_m`, `note`, `source` |
| `routines` / `routine_ticks` | a person's routine (name, days of the week or "x per week") and the day it was done |
| `goals` | `user_id`, `kind`, target, direction (at least / at most / around), period (day / week) |
| `import_runs` | `user_id`, source, file hash, range, counts, time; an import can be undone as a whole |
| `shares` | owner, the other person, kind, `read` (DATA-03 explicit share; never write) |
| `releases` | owner, consumer (`life`, `desk`, `ai`), item, since; the source of every capability answer |
| `release_log` | every switch on or off, with time (the person's own history, shown on Freigaben) |

| `medications` / `intakes` | a person's medicine (name, dose, times) and each intake taken or skipped; reminders with neutral text |
| `meals` | `user_id`, `at`, `name`, portion, kcal, protein, carbs, fat (from cook's recipe or typed), `source` (`hand`, `cook:<recipe>`) |

Medical side in 1.0 (owner, 2026-12-12): medication with reminders. Doctor dates stay in calendar, documents in `paper`.

## Privacy (the first rule of this app)

Health data is the most sensitive data of the family. What protects it, against whom:

**Who may see what**

| Who | Sees |
|---|---|
| the person | all own data |
| another family member | nothing; only kinds the person shared with exactly that member, read only, revocable at once |
| the administrator of health (the owner) | people and settings only; **no** values, counts or last-entry dates of other people; an admin role gives no read path to rows (tested like DATA-03) |
| life | per day only the items of `health.progress` the person released; without a release the answer is empty, not an error that reveals anything |
| the JulOS desk | a widget only on the person's own desk, only released kinds, with a "hide values" option (screen in a shared room) |
| the AI (the AI app, each person's life agent) | nothing, until the person turns on health's **read tools** for the AI in health (off by default). Then only through a provider marked trusted in the AI app, never as a fallback to another provider, and only the range a question needs; no copy of health data in the AI app. Each tool call is listed for the person on Freigaben. Decided by the owner on 2026-12-12 (AI app, `docs/VISION.md`). |
| a model through the tool door | the same read tools, the person's own data only, read only; no write tools for health in 1.0 |
| someone with the database or a backup | see "At rest" below |

**Paths where data leaks without anyone meaning it, and the rule for each**

- **Push and notifications:** never a value or a kind in the text ("Zeit für deine Routine", never "Gewicht 82 kg"); push passes through outside servers.
- **Logs, audit, errors:** ids and codes only, never a value, note or file content; import errors name a line number, not its content.
- **Page titles and URLs:** no values in titles (they show in the window bar and task switcher) and no values in a query string.
- **Imports:** the uploaded file is parsed and **deleted** after the import; only the parsed rows stay. The file never goes into the files part of base.
- **Export:** made on request, for the person only, streamed, not stored on the server.
- **Delete:** "delete all my health data" removes rows, shares, releases and imports of that person in one transaction; a removed person's data goes with them.
- **Caches:** pages with values are `no-store`; the service worker keeps no page with values (SEC-08 already keeps only assets).

**At rest (the honest part)**

The server must read the values to draw pages and charts, so whoever runs the server can in principle read them; no design here prevents that, and the plan does not pretend it does. What can be done:

- **Own database** for health instead of the shared PostgreSQL (owner, 2026-12-12: as always, the shared one by default, switchable to an own one): other apps' database users and a dump of the shared database never contain health rows.
- **Sealed values** (not chosen for 1.0; owner, 2026-12-12: "ganz normal"): `value`, `value2` and `note` stored encrypted with a key held by the app (like base's `SecretBox` for keys), so a database dump or backup alone shows dates and kinds but not values. Costs: no SQL sums over values (the app sums in memory, fine at family size), a key that must be kept and backed up apart from the data. Never own cryptography: it uses the same .NET primitive and key handling as `SecretBox` (C-13), and it should be a base part, not health's own code.

## Where the data comes from

| Way | 1.0? | Notes |
|---|---|---|
| **By hand** | yes | quick add on Heute (kind, value, time = now), phone first |
| **Phone export file** | yes (slice 5) | Apple Health export (`export.zip`, XML) and Android Health Connect / Google Takeout files where the phone offers an export; parsed on the server, preview, dedupe, undo per run |
| **Watch or scale account** | later | through base's "connect an outside account" (decision 367, token encrypted), only reading; which vendor depends on the owner's devices (form question) |
| **Live from the phone, Android** | yes (slice 8; the owner's phone) | Health Connect (the successor of Google Fit) lives only on the phone, there is no server door; the Google Fit API ends with 2026. Ways: a small door in health that takes values pushed by a phone app, fed by an existing bridge app (Home Assistant companion app reads Health Connect sensors; open-source bridges exist), or an own small Android app later. Google's new server-to-server "Google Health API" (successor of the Fitbit Web API) is for Google-account data, through base's outside-account part. Checked on the web 2026-12-11; check again before building (C-17). |
| **Live from the phone, iPhone** | yes (slice 8; the second person's phone) | Apple Health (HealthKit) also has no server door. A paid third-party iPhone app ("Health Auto Export") can post JSON to an own address on a schedule; else the export file. An own iPhone app would need an Apple developer account. |

Nothing is ever written back to a phone, watch or outside account.

## Base parts it uses

From `base` (MAP.md, GUIDE-CONTENTS.md, KIT-PARTS.md):

- `new-app.sh`, `BaseApp` four calls, `Service<TIn,TOut>` with area `User`, plain SQL with `Db` and migrations (DATA-01 to DATA-03), installed by JulOS (decision 370), sign-in through the hub.
- Pages and kit: `PageTitle`, `card`, `HeroCard` with `NumberTrio`, `dial` (goal rings), `Meter`, `spark`, the server chart `Chart.cs` (line with goal line), `Bars`, `RowList` / `ListRow`, `TickButton`, `WeekStrip`, `FormControl` with date and number, `FormSegmented` / `Capsule` (week / month / year), `Toast` with undo, `EmptyState`, `switch`, the explorer list (decision 421) for Verlauf and Training, the settings menu (decision 422).
- File drop field (`drop`) for the import page, without keeping the file.
- Desk widget (decision 402, SHELL-04).
- Notifications and phone push (decision 399, 403) for routine reminders, with neutral texts.
- Connect protocol (CONTRACT-03) for life's `health.progress` capability.
- Tool door (1.3, TOOL-01): health's **read tools** (values of a kind in a range, goals, routines, training) for the AI app; health itself does not call the AI (no HubAi in 1.0).

## What base or JulOS lacks (to report to the base chief, C-14)

1. **Per-person release of a capability.** CONTRACT-03 grants a connection app-to-app; health needs "this person releases item X to app Y", checked on every answer. Stopgap in health (`releases` table, checked in the capability service), then a base part.
2. **Sealed columns** (not chosen for 1.0, kept as an idea): a small helper to store a value encrypted with the app's key, on top of `SecretBox`'s primitive and key handling. Must be base, never app code.
3. **Admin without data access** as a stated pattern: base's admin role is per app; a rule or test helper "admin sees people, never rows of another person" for sensitive apps.
4. **Neutral push text** as a flag of a notification kind ("sensitive: never put values in the text"), checked in base.
5. **Goal ring with a number inside** (`dial` exists; a ring for "6 400 / 8 000" with the unit below may need a variant) and a **chart goal line** (to check against `Chart.cs`).
6. **JulOS AI:** a per-app "sensitive" class so the gateway refuses untrusted providers for health (the AI plan says so; needs to exist in the gateway).
7. **Hide-values option on desk widgets** (a privacy mode of the desk), JulOS side.

## Slices (small; Sonnet builds, Opus checks)

| # | Slice | Done when |
|---|---|---|
| 1 | App from `new-app.sh`, kinds catalogue, entries by hand, Heute with last values | own entry works; another person gets 404 on every read and write (test); 375 / 1440, light / dark looked at |
| 2 | Verlauf per kind: chart, trio, entry list, edit, delete with undo | chart with goal line; empty state |
| 3 | Goals and routines: rings on Heute, tick rows, week strip | a day's ticks; goal reached shown |
| 4 | Freigaben, shares to another person, release log, export, delete all | both directions tested (DATA-03); delete removes everything; admin sees no rows (test) |
| 5 | Import of phone export files: parse, preview, dedupe, undo per run, file deleted | a second import adds nothing; error names line, not content |
| 6 | Capability `health.progress` v1 for life, desk widget | without a release the answer is empty (test); widget shows only released kinds |
| 7 | Reminders with neutral push text; read tools for the AI, off by default, switch per person on Freigaben, call list | no value in any push text (test); with the switch off a tool answers nothing (test); a tool reads only the caller's own rows (test) |
| 8 | Phone door: an address with a per-person token that takes values pushed by a bridge app (Android or iPhone), with dedupe | a token reaches only its own person's rows (test); a wrong token stores nothing |
| 9 | Medication with reminders: list, times, taken or skipped, neutral push | no medicine name or dose in a push text (test) |
| 10 | Meal log: by hand, and the write tool for cook ("eaten"), day total of kcal against a goal | cook can write only for the person who pressed, never read (test) |
| 11 | Watch or scale account (later, if wanted) | through base's outside-account part, read only |

Opus reviews slices 1, 4, 5 and 6 with `review-light` (privacy and sign-in relevant); 2, 3, 7 get the plain look check.

## Out of scope

Diagnoses or medical advice, recipes and meal planning (cook and the AI app do that), people outside the family, a public profile or ranking, writing back to phones or watches, documents (belong to `paper`), an own phone app.

## Decisions of the owner

- 2026-12-12 (in the AI app's chat): body record and sharing stay in health; health offers read tools for the AI, off by default; data reaches the AI only after the person turns them on in health, only through a trusted provider, and only what a question needs. Weekly quests are made by the AI app and kept by life.

- 2026-12-12 (form on the mockups):
  - **What 1.0 holds:** body values, training, steps, goals, routines **plus the medical side** (medication with reminders).
  - **Meals and calories must be tracked too**, and connected with the cookbook (`cook`), which is connected with the shopping list (`todo`) and `pantry`, so the family has an overview; the AI makes recipes healthier, knows the family's likes, and plans everything automatically and simply. Proposal of this plan for the line: health keeps the **meal log** (what a person ate, kcal and nutrients, it is body data); cook keeps recipes, the meal plan and nutrition per recipe and writes "eaten" into health on the person's press; the AI app plans and suggests through the tools of cook, todo, pantry and health. Agreed by the owner on 2026-12-13 (through the coordinator): health keeps the meal log, cook writes "eaten" on the person's press.
  - **Phones:** the owner uses Android, the second person an iPhone. Both phone doors come in 1.0 (slice 8); first by hand and the export file.
  - **Who:** the owner and the second person, each private; sharing only by switch on Freigaben.
  - **Protection on the server:** "ganz normal, beide Optionen wie immer": the shared PostgreSQL by default, switchable per app to an own database, like every store app; no sealed values in 1.0.

Building starts only when the owner says so.
