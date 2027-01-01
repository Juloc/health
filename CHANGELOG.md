# Changelog

Versions follow SemVer. The version stands in `Directory.Build.props`.

## Unreleased

- Long windows scroll on a phone, a loading bar in the JulOS window, right click wherever there is a menu, no letter behind app pictures
- The icon of the app is the family's picture everywhere, and the bar over its window has the page's colour (base 2.0.1-dev.192)
- Whoever loses access loses it here at once: devices, keys, links and what runs in the background
- Nobody is reminded of an intake whose access has ended

- The store entry starts the app without any Linux capability and without a way to gain one

- Several accounts on one computer: switch between them from the desk; every app shows only the person at the desk
- A page no longer fails now and then right after somebody clicked on; the newest shared parts
- A turned phone keeps the phone view, ways out of an app stay inside the desk, an open page notices a new version
- Language, light or dark, colour, density and time zone come from JulOS; each may still be set here
- In JulOS on a phone a reload brings back this page, pulling down reloads only this app; a search in a list starts with Enter or the magnifier
- New framework: calmer pages that no longer move while they load; in training the week stays between its arrows on a phone
- Training on a phone: the week stays on one line between its arrows, also with a long date
- Every page has one list of actions at every width, no press changes a page by script, dialogs are windows over the page, phone messages arrive at once
- Pages no longer move while they load on a slow connection, and no page goes through a service worker any more; notifications stay.
- The app keeps its bar of places inside JulOS on a phone; wide windows on a computer.
- The newest shared base (2.0.1-dev.135): one look with the other apps, back leads where you came from, and a refused permission says why.
- Values, notes, medicines, goals and the names of devices are sealed in the database: a copy of the database alone reads nothing. The key is the file `secret.key` in the data folder; back up both together, and without the key the values are lost. What was there before is sealed at the first start. If the key does not fit the data, the app says so on one page and changes nothing.
- Body values by hand: weight, sleep, resting pulse, blood pressure, steps, water and mood; "Heute" shows the latest value of each kind with a small line of the last seven; the list of a kind with delete. Every entry is only ever seen by the person who wrote it.
- A value is added and changed in a dialog; Delete is set apart in the dialog, moves the value to the bin and the message has Undo. What stays in the bin for 30 days is removed.
- Heute shows each kind as one line at 375 px; the value stays at the end and does not wrap.
- Tools for an AI: today, kinds, list, read, add, change, delete and restore a value. Delete always asks; a token that only reads cannot write.
- The example list of the base is gone.
- The app is neutral in colour; each kind has its own colour and icon; a value stands with a blank before its unit; the hint under the value speaks of the chosen kind only; in the list of a kind the whole row opens the entry.
- The page of a kind shows its course over 7, 30 or 90 days, a year or all: three numbers (steps and water: today, the average day, the highest day), a chart with one value per day (steps and water: the day's sum) and the entries by day. An AI can read the same.
- "Verlauf" holds the pages of all kinds: a choice of the kind keeps the span, and the menu opens the kind chosen last. On a wide screen the entries stand beside the chart.
- Routines with weekdays or a number per week: a card on "Heute" with a tick for each one due today, a page per routine with this week and this year, pause, change and delete with "Undo". An AI can list, add, change, delete and tick them.
- The other kind is chosen in a menu beside the kind's name; the select with the "Show" button is gone.
- The app has its own icons, and can be built into an image with a stack file and a store block.
- A goal per kind (at least, at most or around), set and removed in a dialog. With a goal for steps or water, "Heute" shows "Goals today" with a ring for each. An AI can list, set and remove goals; removing asks first.
- Training: type, minutes, distance and note, one week at a time with the minutes per day and the list by day, delete with "Undo", and a weekly goal in minutes with a ring on "Training" and "Heute". An AI can list, add, change, delete and restore training and set or remove the goal; deleting and removing ask first. The menu has "Training" after "Verlauf".
- Medicines with dose, times, weekdays, from and to, and a pause; "Medikamente" with today's intakes to tick or skip, a card on "Heute", delete with "Undo", and a reminder at each time that names no medicine, dose or time. An AI can list, add, change, delete and record intakes; deleting asks first. The menu has "Medikamente" after "Training".
- The chart of a kind shows the goal as a named line; weight, sleep, pulse, blood pressure and mood keep the scale close to the values, steps and water start at zero.
- "Sources" (in the settings and in the menu of "Heute" and "Verlauf"): where each value comes from, and the values that came in last. Upload the export file of Apple Health there (weight, resting pulse, blood pressure, steps, water, sleep and training): you see what is new, choose the kinds, take them over without doubles and can take a whole import back within 30 days. Entries say "by hand" or "Apple file" and the device. For steps and water one source counts per day: entered by hand before imported. An AI can show an import and take it back (asks first).
- An AI's change to a value, training, medicine, routine or goal now always asks, because the old state is not kept. An AI can bring a routine or a medicine back from the bin, and its view of today also holds goals, routines and medicines.
- "New value" shows day and time side by side and leads to "New training". The dialogs that change something say when it was made and changed.
- The change on the page of a kind is green when the value came closer to the goal.
- On a wide screen "Routinen" and "Medikamente" use two columns.

## 0.1.0

- Made from base 2.0.1-dev.8 with `new-app.sh`.
