# health: scope questions, first draft (2026-11-27)

Status: **draft, not agreed.** Nothing is built and no repository exists. The answers go into `docs/SCOPE.md`.

## What health is (proposal)

health holds **the person's own health data and routines**: what was done (training, steps), how the body is (weight, sleep, values from a watch or a scale) and, if the owner wants it, the medical side (medication, doctor dates, findings). It shows the course over time and the person's own goals.

## Privacy: the first rule of this app

Health data is the most sensitive data in the family. Proposal for the scope, before any question:

- **Every row belongs to one person** (base rule DATA-03). Nobody else sees it: not the second person, not the family, not the admin of the installation.
- **Nothing is shared without an explicit choice** of that person, made in health, per kind of data (for example "steps to life: on", "weight to the second person: off"), and it can be taken back at any time.
- Other apps get only what the person released, through a small capability, never raw values they do not need.
- AI sees health data only if the person switches that on, only for that person's own data, and only through the JulOS gateway (with what is sent kept small).
- Backups and exports stay as private as the app; no health data in a repository, a log line or an audit text.

## Boundaries with the other apps (life: agreed 2026-11-27; the rest: proposal)

| App | Owns | Takes from health |
|---|---|---|
| **health** | all health data, per person; goals and routines inside health | nothing |
| **life** (game layer) | XP, levels, streaks, quests, rewards | a small capability (working name `health.progress` v1): per person and day "training done, minutes", "steps", later "goal reached yes/no"; only what the person released; no weight, sleep or medication |
| **calendar** | when a routine is planned (training 3x a week as a block) | nothing at first; later maybe "training done" so a block can tick itself off |
| **JulOS** | sign-in, AI gateway, home screen | one tile, only with values the person released for it |
| **cook / pantry** | recipes, food in the house | open: nutrition is out of scope at first (proposal) |

**Agreed with the life chief (2026-11-27):**

- life owns no data of another app; all fitness and health data (training, steps, weight, sleep) lives in health. health records what was done; calendar plans when.
- life 1.0 takes only `health.progress` v1: per person and day, training done (yes/no, minutes) and steps; "goal reached" later. No weight, sleep or medication; sleep would be a v2 item asked by life. "Routine done" comes from calendar, not health.
- Each person releases each item to life in health; without the binding the health area in life is empty. This holds for the second player as well.
- life compares **level totals** of the two players by default (life's own data). Health details (minutes, steps, a breakdown like "XP from training") reach the other player only if that person released them.
- XP, levels, streaks, quests and rewards (including XP for training) are life's questions; health asks about data, sources, routines and goals inside health, family sharing and AI on health data.

## Questions

### Asked first (form, 2026-11-27)

1. **What belongs in health?** Training log / body values (weight, sleep, pulse) / the medical side (medication, doctor dates, findings) / daily habits (water, steps, mood).
2. **Where do the values come from?** By hand / a watch or fitness tracker / a scale / the phone's health store (Health Connect or Apple Health).
3. **Who uses it?** Only the owner / the owner and the second person, each private / the family, each private, with sharing on request.
4. **What may the AI do with health data?** Nothing / answer when asked / a weekly look back with hints.

### Next round

5. **Which device and which service exactly?** (Watch brand, scale, phone system.) This decides the first import and whether a connection to an outside account is needed (encrypted token, base Services).
6. **Goals and routines inside health:** goals as numbers (weight, steps per day) / routines ticked off here / both. And where the line to calendar's routines runs (proposal: calendar plans the time, health records what was done).
7. **Medical side, if wanted:** medication with reminders, doctor dates (into calendar?), documents (with `paper`?).
8. **Reminders:** push through the hub, each switchable, and never with a health value in the message text (proposal).
9. **What first?** Proposal: training log and steps by hand, plus the capability for life; imports after that.
10. **Sharing in the family:** what may a person show to whom (the second person, a doctor as an export)?

## Out of scope for now (proposal)

Diagnoses or medical advice by the app or the AI, nutrition and calorie counting (unless the owner wants it, then with cook/pantry), people outside the family, a public profile or leaderboard, writing back into Google Fit, Health Connect or Apple Health.

## What is clear already (from the family plan)

- An app of its own, created from `base`; works without JulOS and without the other apps.
- Plain SQL, no ORM; every API needs a session; settings in the app.
- AI only through the JulOS gateway, with a key the owner types in himself.
- Nothing private in the repository.
