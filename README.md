# Gesundheit

Gesundheit is your own health record, kept on your own server: body values, training, routines and medicines, private by default. You write down a value (weight, sleep, resting pulse, blood pressure, steps, water, mood) in a few seconds, and the start page "Heute" shows your latest values with a small line of the last few. Only you see your values; nobody else, not even the person who runs the app, reads them through it.

## What it does

- **Write a value down.** Pick the kind, type the value, and the day and time are filled in for now. Blood pressure takes both numbers; sleep can be typed as 7:10.
- **Change or delete a value.** Open a value from the list of its kind to change it. Delete moves it to the bin for 30 days; "Undo" in the message that follows brings it back.
- **See today at a glance.** "Heute" lists the latest value of each kind, one line each, with a small line of the last seven, and leads to the page of that kind.
- **Tick off your routines.** A routine has weekdays or a number per week. "Heute" lists the ones that are due today; one press ticks it off, a second press takes it back. A routine has its own page with this week and this year, and can be paused, changed or deleted (with "Undo").
- **Keep your medicines.** Name, dose and up to 8 times a day, daily or on some weekdays, if you like from and to a day, with a pause. "Medikamente" shows today's intakes by time: tick one as taken or skip it. "Heute" has one row per time. At the time you get a notification that only says it is time for your intake, never a name, dose or time; if the server was off for more than an hour, the old ones are not sent. Gesundheit gives no advice about medicines.
- **See the course.** The page of a kind draws your values over 7, 30 or 90 days, a year or all, with the latest value, the change and the average, and says whether they rise, fall or stay (steps and water: today, the average day and the highest day). It judges nothing. "Verlauf" opens the kind you chose last, and you choose another one in the menu beside its name. Under the chart stand your entries by day.
- **Record your training.** Run, walk, bike, strength, swim, yoga or other: the minutes, a distance if you like and a note. "Training" shows one week, Monday to Sunday, with the minutes of each day and the list by day, and leads to the week before and after. A deleted training can be brought back with "Undo".
- **Set a weekly goal for training.** At least so many minutes a week. "Training" shows the week against it, and "Heute" shows a ring for it.
- **Set your own goals.** For any kind: at least, at most or around a number (steps and water per day). The page of the kind says the goal in words; with a goal for steps or water, "Heute" shows a ring for today.
- **Let your AI help.** An AI you connect (Settings, Access tokens) can record, list, sum up, change and delete your values, record your training, set your goals, add and tick your routines and keep your medicines and intakes like you can; writing and deleting ask you first unless you free them.
- **Bring your values from Apple Health.** "Sources" takes the export file from your iPhone (Health app, your picture, "Export All Health Data"). You see first what is in it: how many values are new, from when and from which devices, and you choose the kinds. Nothing is added twice, what you typed stays, and for 30 days an import can be taken back. The file is deleted after it is read. Every value says where it came from.
- **Let your values come in from Google Health.** Connect your Google account once under "Sources" and steps, sleep, weight, resting pulse, water and training arrive by themselves, every 30 minutes, the first time one year back. Gesundheit only reads. The app "Google Health" on your phone brings in what Apple Health (iPhone) or Health Connect (Android) collects; blood pressure and mood are not in Google's interface and stay by hand or from the Apple file. Nothing is doubled: what you typed counts before Google, and Google before the file. Naps do not count as a night. A value you changed or deleted stays as you left it. If you connect another Google account, what the first one brought stays as it is, and the new one only fills days that have no value yet. You choose which kinds are fetched, and when you disconnect you keep the values or move them to the bin (30 days).
- **Keep it private.** Every value belongs to the person who wrote it. In the database your values, notes, medicines, goals and device names are sealed: whoever holds only the database, or a dump or backup of it, cannot read them.
- **Use it like an app.** Install it on the home screen of your phone; it follows your light or dark setting and speaks German and English.

## Install

There is no released image yet. A version tag will publish `ghcr.io/juloc/health`; the stack file for it is [deploy/stack/docker-compose.yml](deploy/stack/docker-compose.yml) (with its own database) and the block for the family's store is [store/install.json](store/install.json) (on the shared PostgreSQL server).

To build it from this repository you need Docker with Compose. In the folder of this repository:

```bash
docker compose up -d --build
```

```bash
docker compose logs app
```

Open `http://localhost:8080`. At the first start the setup asks for the setup code from the log, then creates the first account
(password, authenticator app, recovery codes). There is nothing to configure in files: the settings live in the app.

For anything but this machine, put a reverse proxy with HTTPS in front and set its address in the app (Settings, Installation, trusted proxies).

**If nobody can sign in** (for example the hub took the administrator's role): create an empty file `emergency` in the data folder and restart the app, `docker compose exec app touch /data/emergency && docker compose restart app`. Read the emergency code in the log (`docker compose logs app`), open `/emergency` within 30 minutes and make a new administrator. The file is deleted at the start and the code works once.

**Update:** get the new version of the repository and run `docker compose up -d --build` again; the database is brought up to date at the start.

**Backup:** everything worth keeping is in two volumes, `db` (the database) and `data` (the server's key file `secret.key`). Back up both, **together**, and keep the backup as safe as the data: whoever has both can read it.

- **The key is lost: the values are lost.** Nothing can open them without `secret.key`. There is no way around it and no second copy inside the app.
- **Going back to an older version:** only together with the backup from before the update. An older version cannot read sealed values: its pages fail, although it still saves.
- **Restoring:** put back the database and the data folder of the same moment. If the key is missing or does not fit the data, the app shows one page that says so, changes nothing and makes no new key; put the right `secret.key` into the data folder and restart.
- **What stays readable in the database:** who a row belongs to, its kind, day and time, where it came from, a training's type, a medicine's days and times, whether an intake was taken, routines with their names and ticks, and how many values an import brought.
- **After the update that brought the sealing:** the values that were there before are sealed at the first start. Backups made before that update, and the database's write-ahead log for a while after it, still hold them readable.

## Set up Google Health (once, by whoever runs the server)

Gesundheit needs a Google client. With JulOS the hub's one client can be used: then do steps 2 to 4 in the Google project of that client and give Gesundheit the right "google" (Settings, Connect); steps 5 and 6 are not needed. Without JulOS, or with a client of its own:

1. Open the [Google Cloud console](https://console.cloud.google.com/) with a private Google account and make a project (or use the family's one).
2. Switch on the [Google Health API](https://console.cloud.google.com/apis/library/health.googleapis.com) for the project.
3. Under [Audience](https://console.cloud.google.com/auth/audience) choose "External" and publish the app ("In production"). In "Testing" a connection ends after seven days.
4. Under [Data access](https://console.cloud.google.com/auth/scopes) add the four scopes of the Google Health API that end in `activity_and_fitness.readonly`, `health_metrics_and_measurements.readonly`, `sleep.readonly` and `nutrition.readonly`. Add no other.
5. Under [Credentials](https://console.cloud.google.com/apis/credentials) make an OAuth client of the type "Web application" with the redirect address `https://gesundheit.example.com/outside/google/callback` (your own address of Gesundheit). With the hub's client, the hub's one return address is already there.
6. In Gesundheit, signed in as an administrator: the person menu, "Outside accounts". The guide there takes the downloaded JSON file of the client.

Google does not check a private app with fewer than 100 people; each person clicks once through the page "Google hasn't verified this app". Only private Google accounts can use the Health API, not those of a company or school. The privacy page Google asks for is `https://gesundheit.example.com/quellen/datenschutz` (it needs a sign-in).

Each person then, once: open the app "Google Health" on the phone with the same Google account and allow Apple Health or Health Connect there; then "Sources" in Gesundheit, "Agree and connect with Google".

## More

- Working on Gesundheit: [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md)
- What changed in each version: [CHANGELOG.md](CHANGELOG.md)
- The rules of the app family: [base/RULES.md](base/RULES.md)
