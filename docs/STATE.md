# State

Version 0.1.0-dev.11 (`Directory.Build.props`).

## What works

- Values with history, charts and goals, training with a weekly goal, routines, medicines with reminders, import of an Apple Health export, AI tools.
- Values, notes and names are sealed in the database.

## Open

- Meals (the next step; cook writes "eaten" on the person's press).
- Not built: sharing, widget, Google connection, an undo tool for changing a value.
- A later migration drops the emptied plain columns and the plain read; until then the walkthrough and budget seeds write plain rows.
- Waiting for base: choice tiles for more than four with icon and colour, a week in `PeriodStepper`, switching one kind of notification off, training icons.

## Not checked

- A real export file.

[PLAN.md](PLAN.md) is the plan the build followed; code comments point to it.
