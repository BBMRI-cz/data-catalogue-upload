# Deploying and running the uploader

A runbook for deploying this repository onto the machines that hold the source data, and syncing
them into the MOLGENIS EMX2 data catalogue on a schedule. Follow it top to bottom the first time.

## 1. Three stacks

There is one compose file per stack, and each is deployable on its own machine.

| stack | compose file | services | needs |
|---|---|---|---|
| biobank | `compose.biobank.yml` | `biobank-db`, `biobank-api` | `/home/mou/patient_data`, and the checkout's `extraction-files/mmci.json` |
| sequencing | `compose.sequencing.yml` | `sequencing-db`, `sequencing-api` | `/muni-sc/OrganisedRuns`, `/muni-sc/Libraries`, `/home/export/pseudonymization_table` |
| uploader | `compose.uploader.yml` | `uploader-db`, `uploader` | the checkout's `mapping-files/` |

The two source stacks are tied to a machine because of what they read. A Docker bind mount resolves
on the host running the container and nowhere else, and pointing one at a path the host does not have
gets you an empty directory rather than an error, so the service starts, reads nothing and reports
zero records. Each therefore runs where its data already is.

The uploader reads no source data. It talks to both source APIs over HTTP, and the one file it
reads - the mapping file - comes from its own checkout, so it can sit on either source machine or on
a third.

Docker Compose only talks to its local Docker daemon. It cannot start a container on another machine,
so there is no single file orchestrating all of this. Check the repository out on each machine and
run the stacks it owns.

**All three on one machine works too.** Run all three compose files there. They stay three separate
Compose projects on three separate networks, which matters for one thing only: container names do not
resolve between them, so the uploader addresses the source APIs as `host.docker.internal` rather than
`biobank-api`. `.env.example` spells out both forms.

## 2. Before you start

On each machine:

- Docker Engine with the Compose plugin (`docker compose version`)
- Git, and read access to this repository
- The mount paths for the stacks that machine runs, readable by the Docker daemon

Between machines, if they are split:

- The uploader's machine must reach the biobank on TCP 8001 and sequencing on TCP 8002
- Ideally over a private network or VPN, for the reason in section 6

For the catalogue:

- An account on `https://data.bbmri.cz` that can write to the `FairGenomesTest` schema

Every machine gets the same checkout and the same `.env`, filled in for what it runs:

```bash
git clone git@github.com:BBMRI-cz/data-catalogue-upload.git
cd data-catalogue-upload
git checkout master
cp .env.example .env
```

## 3. The biobank stack

In `.env`, set the biobank section. `BIOBANK_BIND` is the address the uploader will reach this API
on: loopback if the uploader runs on this machine, a private address if it does not.

```
BIOBANK_BIND=127.0.0.1
BIOBANK_XML_EXPORT_DIR=/home/mou/patient_data
```

biobank_api reads the exports through the extraction engine, the way MMCI's extraction file says
([`extraction.md`](extraction.md)). `compose.biobank.yml` mounts that file, `extraction-files/mmci.json`,
from this checkout read-only beside the exports and names it in `BIOBANK_EXTRACTION_FILE`, so there is
nothing to set in `.env`. Without `BIOBANK_EXTRACTION_FILE` the API refuses to start. The file changes
only through pull requests: after pulling a change to it, restart the API (`up -d`) and start an ingest,
so the exports are read again with the new file.

Start it and load the export:

```bash
docker compose -f compose.biobank.yml up -d --build
curl -s http://127.0.0.1:8001/health
curl -X POST http://127.0.0.1:8001/admin/ingest
curl -s http://127.0.0.1:8001/admin/ingest
```

The `POST` starts the ingest in the background and answers `202` at once (`409` if one is already
running). The `GET` reports it: `running` until it is done, then `last_run` with how many patients
were stored, the records that failed and why in `errors`, and `failure` if it could not read the
exports at all. `extraction_file_hash` is the sha256 of the extraction file the ingest ran. Repeat the
`GET` until `running` is `false`. `GET /admin/extraction/gaps` then lists what the extraction file left
undone: columns it has no line for, and mapped lines that found nothing in any export.

**Never prune the export directory.** Each weekly file lists only the last ~60 days of a patient's
samples, so the API merges every file a patient ever had
([`docs/patient-data-report.md`](patient-data-report.md#how-a-patients-files-relate)). Deleting old
files to free space silently deletes their samples on the next ingest.

Confirm real data is being served:

```bash
curl -s http://127.0.0.1:8001/patients | head -c 400
```

An empty list means the bind mount is wrong — see section 10.

Ingestion also runs weekly on its own schedule. The manual POST is for the first load and for
re-reading after the export changes.

## 4. The sequencing stack

In `.env`, set the sequencing section. Same rule for `SEQUENCING_BIND` as for the biobank.

```
SEQUENCING_BIND=127.0.0.1
SEQUENCING_RUNS_DIR=/muni-sc/OrganisedRuns
SEQUENCING_LIBRARIES_DIR=/muni-sc/Libraries
SEQUENCING_MAPPING_DIR=/home/export/pseudonymization_table
```

```bash
docker compose -f compose.sequencing.yml up -d --build
curl -s http://127.0.0.1:8002/health
curl -X POST http://127.0.0.1:8002/admin/ingest
curl -s http://127.0.0.1:8002/admin/ingest
```

As for the biobank, the `POST` only starts the ingest and the `GET` reports it. The sequencing ingest
walks the whole run tree and takes a while on the first pass. If `running` stays `true` for hours,
see section 10.

### Redeploying after the sequencing data model changed

**Run `POST /admin/ingest` right after deploying, and let it finish before the uploader's next sync.**
The migration that moved sequencing_api to the run-owned model (#154) keeps no sequencing data: it
empties the run tables and creates `library` and `predictive_mapping` empty, because the next ingest
refills everything from the source. Until that ingest has run, `GET /sequencing` answers every
predictive number with an empty `samples`, and a sync that ran in that window would delete every
published sequencing row as withdrawn.

**Deploy the uploader in the same window.** The same change renamed the `GET /sequencing` fields to
the model's names (`pseudonymized_predictive_number`, `run_samples`, `library` with its `genes`, and a
single `analysis`). An uploader from before it reads the new response - and a new uploader the old
response - as a number with no run-samples, which deletes the published rows just the same.

The uploader syncs on Mon/Wed/Fri at 02:00 UTC (section 8), so deploy both and ingest outside that
slot:

```bash
docker compose -f compose.sequencing.yml up -d --build
curl -X POST http://127.0.0.1:8002/admin/ingest
curl -s http://127.0.0.1:8002/admin/ingest   # repeat until "running": false, then check last_run
docker compose -f compose.uploader.yml up -d --build   # on the uploader's host
```

The last run's `ingested_runs`, `ingested_run_samples`, `ingested_libraries` and
`ingested_mapping_entries` should all be well above zero. Earlier `ingest_run` rows are kept, with
the last three counts at zero, since they were not recorded then.

## 5. The uploader stack

Put this wherever you like. If the machines are split, the sequencing machine is the better host: the
uploader makes one request per sequenced sample, so that traffic is many small round trips, while the
biobank is a single large response that costs bandwidth once rather than latency repeatedly.

In `.env`, point it at both source APIs. Both are required — an empty value means "not deployed", so
a blank would upload nobody without complaining, and Compose refuses to start rather than allow it.

```
# both source stacks on this same machine
BIOBANK_API_URL=http://host.docker.internal:8001
SEQUENCING_API_URL=http://host.docker.internal:8002

# or, biobank on another machine
BIOBANK_API_URL=http://10.0.0.11:8001
```

Fill in the catalogue section too — section 7 covers the token. Then start the database and check the
uploader can see both sources before running anything:

```bash
docker compose -f compose.uploader.yml up -d uploader-db
curl -s http://10.0.0.11:8001/patients | head -c 200
```

If that hangs or is refused, the firewall or the bind address is wrong. Fix it before going on: the
uploader treats an unreachable biobank as fatal, since every patient comes from it.

The uploader resolves ontology terms through **the mapping file**, `mapping-files/mmci.json` in this
checkout. `compose.uploader.yml` mounts the checkout's `mapping-files/` folder read-only at
`/data/mapping-files` and sets `UPLOADER_MAPPING_FILE` to `/data/mapping-files/mmci.json`, so there is
nothing to put in `.env` - but run the compose file from the checkout, since the mount is relative to
it. It mounts the folder rather than the file on purpose: `git pull` replaces a changed file rather
than rewriting it, and a container that mounted the file alone would go on reading the old one until
it was recreated. The uploader refuses to start without the
variable, and reads the file afresh at the start of every sync, so a mapping merged and pulled reaches
the next sync without a restart ([`ontology-mapping.md`](ontology-mapping.md)).

## 6. The network between machines

Neither source API has any authentication. `/patients` is an anonymous GET that returns real patient
identifiers, birth years, sex and ICD-10 diagnoses, before any pseudonymization, and `/admin/ingest`
is an anonymous POST that anyone able to reach it can fire.

The uploader's `/admin/sync` is unauthenticated too, and it writes to the real catalogue. That is why
`compose.uploader.yml` publishes it on `127.0.0.1:8003` with no bind variable to widen it: trigger a
sync from the uploader's own machine, over SSH from anywhere else. `/admin/ontology/unmapped` is on
the same port, so it is loopback-only as well; whoever reads it for the mapping student does so from
that machine or through an SSH tunnel.

On a single locked-down host that is containable. Across a network it is not. At minimum:

- the bind variables name a private or VPN address, never `0.0.0.0` and never a public one
- a firewall rule allows the port **only** from the uploader's machine:

```bash
sudo ufw allow from 10.0.0.12 to any port 8001 proto tcp
sudo ufw deny 8001
```

Better, if you have it: put the machines on a WireGuard interface and bind to that address. Adding
authentication to the source APIs is tracked separately and is not part of this deployment.

## 7. A catalogue token

Sign in at `https://data.bbmri.cz`, open the account menu, choose **Manage tokens**, and create one
scoped to **Editor on `FairGenomesTest`**. Do not use an admin token: it reaches every schema on the
host, which is far more than a scheduled job should hold.

Put it in `.env` on the uploader's machine:

```
CATALOGUE_API_URL=https://data.bbmri.cz
CATALOGUE_SCHEMA=FairGenomesTest
CATALOGUE_TOKEN=<the token>
CATALOGUE_STUDY_ID=mmci_biobank
CATALOGUE_STUDY_NAME=MMCI Biobank
```

Check it before running anything:

```bash
curl -s -X POST https://data.bbmri.cz/FairGenomesTest/api/graphql \
  -H "x-molgenis-token: $CATALOGUE_TOKEN" \
  -H "Content-Type: application/json" \
  -d '{"query":"{_session{email roles}}"}'
```

Your email and roles come back if the token is good. `Cannot parse token` means it is not — see
section 10.

`.env` is git-ignored. The token belongs there and nowhere else.

## 8. Starting the uploader, and the first sync

```bash
docker compose -f compose.uploader.yml up -d --build
curl -s http://127.0.0.1:8003/health
```

The uploader is a long-running service, like the two source APIs: it applies its own database
migrations on start, then waits. Nothing is synced at startup - a restart or a redeploy must not start
an upload nobody asked for - so start the first one by hand:

```bash
curl -X POST http://127.0.0.1:8003/admin/sync
```

It answers `202` at once and syncs in the background, or `409` if a sync is already running. A first
run over the full export takes about an hour and a half. Follow it with:

```bash
curl -s http://127.0.0.1:8003/admin/sync
```

```json
{
  "running": false,
  "last_run": {
    "run_id": "…",
    "started_at": "2026-10-26T02:00:00+00:00",
    "finished_at": "2026-10-26T03:31:12+00:00",
    "failure": null,
    "scanned": 812,
    "changed": 812,
    "uploaded": 812,
    "deleted": 0,
    "skipped": 0,
    "failed": 0,
    "source_unavailable": 0,
    "unmapped": 29,
    "mapping_file_hash": "9f2c…",
    "mapping_file_source": "mmci"
  }
}
```

`running` says whether a sync is in progress now; `last_run` is the most recently started one -
`null` before the first. How it ended:

| `last_run` | meaning |
|---|---|
| `finished_at` set, `failure` null | it ran to the end; the counters say how it went |
| `finished_at` set, `failure` set | it stopped before syncing anything, and `failure` says why |
| `finished_at` null, `running` true | it is still going |
| `finished_at` null, `running` false | it was cut short by a crash or a restart - the log has the reason |

| counter | meaning |
|---|---|
| `scanned` | patients read from the biobank |
| `changed` | aggregates whose fingerprint differed from the last run |
| `uploaded` | aggregates written to the catalogue |
| `deleted` | aggregates removed from the catalogue |
| `skipped` | aggregates unchanged since the last run, or not eligible to publish |
| `failed` | a payload the catalogue rejected, or a source that answered with something unreadable |
| `source_unavailable` | a configured source that could not be reached at all |
| `unmapped` | distinct values left out because no ontology term was found for them - not a failure, the rest of the row still went out |

`mapping_file_hash` and `mapping_file_source` say which mapping file the run resolved its terms
through: the sha256 of the file's bytes and its `source`. They are recorded as the file loads, so a
run still going, or one cut short, has them too; a run that stopped before loading it has neither
(`null`). `sha256sum mapping-files/mmci.json` in the checkout gives the hash the next sync will
record.

`failed` and `source_unavailable` are deliberately separate: the first means fix a payload, the
second means chase an outage. A source with no URL is not deployed, is never contacted, and is
counted in neither — radiology and WSI are blank by design, because no such service exists yet.

An aggregate is a patient, a sample or a sequencing run, so the counters exceed the patient count.
A run that ends with `failed` or `source_unavailable` above zero is also logged at error level
(`docker compose -f compose.uploader.yml logs uploader`).

The values behind `unmapped` are served, with how many catalogue rows hold each, for the
ontology-mapping student to propose mappings for:

```bash
curl -s http://127.0.0.1:8003/admin/ontology/unmapped
```

```json
[
  {
    "field": "Biospecimens.storageConditions",
    "value": "PS",
    "context": { "sample_type": "genome" },
    "hints": { "label": "Whole blood with DNA stabiliser" },
    "count": 412,
    "first_seen_at": "2026-11-23T02:00:04+00:00"
  },
  {
    "field": "SamplePreparation.libraryPreparationKit",
    "value": "KAPA HyperPlus Kit",
    "context": {},
    "hints": {},
    "count": 2075,
    "first_seen_at": "2026-10-26T02:00:04+00:00"
  }
]
```

It is read from the uploader's database, so it answers between runs - `[]` before the first. A run
that heard from every source replaces the list; one that a source did not answer only adds to it, so
an outage does not empty it. Each item is a field, a value as the source served it, its context -
with the field and the value, the key a mapping is written under - its hints (the biobank's label for
a material code, never part of the key), a count and the first sighting - never an identifier.
[`ontology-mapping.md`](ontology-mapping.md) covers how values get there and how a mapping takes them
off.

The deploy that moved the label out of the key (#175) empties the list once, as its migration runs
at start-up: it answers `[]` until the next sync refills it, and every `first_seen_at` starts over.
Nothing else needs doing - no published row changes.

### Changing a mapping

A mapping is an edit to `mapping-files/mmci.json`, merged through a pull request
([`ontology-mapping.md`](ontology-mapping.md#adding-a-mapping) walks through one). To put it live, pull
it into the uploader's checkout:

```bash
git pull   # in the checkout compose.uploader.yml runs from
```

No restart and no rebuild: the next sync - scheduled, or `POST /admin/sync` - reads the file afresh,
and its `last_run.mapping_file_hash` matches `sha256sum mapping-files/mmci.json`. Every row holding a
newly mapped value is re-sent, and the value drops off `/admin/ontology/unmapped` at the next run that
heard from every source. A file that fails its checks stops that sync before its first patient with
every problem in `failure` (section 10); fix it in a pull request, and the catalogue is untouched
meanwhile.

### Deploying the mapping file (#176)

The first deploy with the mapping file replaces the C# rules it carries over, and is meant to change
no published row. To check that, sync once on the old version, deploy, and sync again:

```bash
curl -X POST http://127.0.0.1:8003/admin/sync     # on the old version; wait for it to finish
git pull && docker compose -f compose.uploader.yml up -d --build
curl -X POST http://127.0.0.1:8003/admin/sync     # wait, then:
curl -s http://127.0.0.1:8003/admin/sync
```

The second run should upload nothing (`uploaded` at `0`, with nothing changed in the sources between
the two), have `failure` null and `mapping_file_source` `mmci`, and leave `unmapped` where it was. A
row uploaded is a value the file answers differently from the old rules: look its field up in the
warning log and on `/admin/ontology/unmapped`, and fix the file. The migration adds the
`sync_run_mapping_file` table and touches nothing else.

### The schedule, and why it runs in-process

After the first sync the uploader keeps the catalogue current by itself: **Mondays, Wednesdays and
Fridays at 02:00 UTC**. Monday's run is the one that matters - both source APIs ingest on Sundays at
17:00 UTC, so it publishes that week's data. Wednesday's and Friday's mostly find nothing changed and
skip everything (about 18 minutes against the full export), but they retry anything that failed and
publish a source re-ingested by hand mid-week. To change the schedule, set `UPLOADER_SYNC_CRON` in
`.env` to a Quartz cron expression - always read as UTC - and recreate the container.

The schedule lives inside the uploader, as an in-process Quartz job, rather than in a cron entry or a
systemd timer on the host:

- **It is the pattern the source APIs already use.** Both run their weekly ingest as an in-process
  Quartz job with the cron in an environment variable; the uploader now works the same way, so all
  three stacks are deployed, scheduled and inspected alike.
- **It behaves the same on any host.** The schedule ships inside the image, so it is identical on
  Linux and on Windows, and there is no crontab or unit file on the host to set up or forget.
- **The manual trigger cannot collide with it.** `POST /admin/sync` and the schedule start a sync
  through the same lock in the same process, so the two never run at once - a scheduled turn that
  finds a sync running is skipped. A `docker compose run` launched by a host timer would be a second
  process that nothing stops from overlapping.
- **A failed run stays visible without anyone watching.** Every run is recorded as it starts and
  completed as it ends, and `GET /admin/sync` reports the latest - including one that failed outright
  or never finished. A one-shot job's exit code is gone the moment it exits.

The cost is a process that stays up between runs, and that a turn missed while the container is down
is not caught up: the next scheduled turn - or a `POST` - covers it.

## 9. Checking the catalogue, and running it again

Open `https://data.bbmri.cz/FairGenomesTest/` and look at the tables the uploader writes: `Study`,
`Personal`, `IndividualConsent`, `Clinical`, `Material`, `Biospecimens`, `SamplePreparation`,
`Sequencing`, `Analysis`.

Check three things:

1. **Rows appeared** in each table that had source data behind it.
2. **References resolve.** A `Material` shows its `collectedFromPerson` as a real `Personal` row, not
   a broken key.
3. **No real identifier is present.** Every identifier starts with `mmci_`. A bare biobank id such as
   `271801` or `BBMs:2022:3249:SD` is a leak: stop and report it.

`Clinical.diagnosis` holds the patient's ICD-10 codes (`C50.9`, `Z12.9`). A patient without one -
about a third of them - has the column empty.

Now sync a second time with nothing changed:

```bash
curl -X POST http://127.0.0.1:8003/admin/sync
curl -s http://127.0.0.1:8003/admin/sync
```

Once `running` is `false`, everything should land on `skipped`, with `uploaded` at zero. That is the fingerprint comparison
working: the catalogue is written only when the source actually changed.

To leave the test schema as you found it, delete the rows through the EMX2 UI, child tables first —
`Analysis`, `Sequencing`, `SamplePreparation`, `Biospecimens`, `Material`, `Clinical`,
`IndividualConsent`, `Personal`, `Study`. The catalogue refuses to delete a row another row still
references, so any other order fails.

If you also want the next sync to re-upload everything, clear the uploader's sync state:

```bash
docker compose -f compose.uploader.yml down -v
```

This destroys the `uploader_db_data` volume, which holds the pseudonym map. Every patient is then
re-pseudonymized under a **new** identifier, so do this only against a test schema you have emptied.

## 10. Troubleshooting

**`/patients` returns an empty list, and the ingest reported zero.** The bind mount points at a path
this host does not have, and Docker created an empty directory rather than failing. Check with
`docker compose -f compose.biobank.yml exec biobank-api ls /data/exports`.

**`biobank-api` exits at startup with `BIOBANK_EXTRACTION_FILE is not set`.** The compose file in this
checkout predates the extraction engine, or the environment was overridden. `compose.biobank.yml` sets it
and mounts `extraction-files/mmci.json`; check with `docker compose -f compose.biobank.yml config`.

**The biobank ingest's `failure` reads `extraction file not found: ...`, or names checks the extraction
file failed.** The mount of `extraction-files/mmci.json` is wrong, or the file in this checkout does not
pass its load checks against the API's target schema - every failed check is listed. Nothing was read, and
the stored patients are unchanged. Check with
`docker compose -f compose.biobank.yml exec biobank-api ls -l /data/extraction-files`.

**`uploader` exits at startup with `UPLOADER_MAPPING_FILE is not set`.** The compose file in this
checkout predates the mapping file, or the environment was overridden. `compose.uploader.yml` sets it
and mounts `mapping-files/`; check with `docker compose -f compose.uploader.yml config`.

**`last_run.failure` reads `Cannot load the mapping file: ...`.** `mapping file not found: ...` means
the mount is wrong - check with `docker compose -f compose.uploader.yml exec uploader ls -l
/data/mapping-files`. Anything else names every check the file in this checkout failed, each with the
path to where it sits. The sync stopped before its first patient, so the catalogue and the unmapped
list are unchanged; fix the file in a pull request and pull it (section 8).

**The sequencing ingest starts and never finishes.** The `/muni-sc` trees are NFSv3 and their lock
manager does not answer, so a file open blocks forever with no timeout and no error.
`DOTNET_SYSTEM_IO_DISABLEFILELOCKING=1` is already set in the compose file for exactly this; confirm
it reached the container with
`docker compose -f compose.sequencing.yml exec sequencing-api env | grep DISABLEFILELOCKING`.
Mounting these trees over NFSv4 avoids the problem at its source, since v4 has locking built into the
protocol and no separate lock daemon.

**The uploader cannot reach a source that is running on the same machine.** The three stacks are
three Compose projects on three networks, so `http://biobank-api:8001` does not resolve from the
uploader. Use `http://host.docker.internal:8001`, which the uploader's `extra_hosts` entry provides.

**`Cannot parse token`.** The token's signature no longer verifies. This happens when the EMX2
instance is restarted or rekeyed, and it invalidates every token issued before, regardless of expiry
date. Mint a new one (section 7). A token that has merely expired reports differently.

**`required variable BIOBANK_API_URL is missing a value`.** `.env` on the uploader's machine has no
`BIOBANK_API_URL`, or no `SEQUENCING_API_URL`. This is deliberate: an empty value would mean "source
not deployed" and the run would upload nobody without complaining.

**`source_unavailable` is non-zero.** A configured source could not be reached. The run still
completes and each patient keeps the data from the sources that did answer. Rows a failed source
would have reported are left alone rather than deleted, so a re-run after the outage repairs itself.

**`last_run.failure` reads `Cannot list patients: ...`.** The biobank could not be listed. Every
patient comes from it, so there is no run to have. Check the firewall, the bind address, and
`BIOBANK_API_URL`. `Cannot publish the study: ...` means the catalogue refused the `Study` row - check
the token (section 7) and `CATALOGUE_SCHEMA`.

**`last_run` has no `finished_at`, and `running` is `false`.** The sync was cut short - the container
was restarted or stopped mid-run, or the sync crashed. `docker compose -f compose.uploader.yml logs
uploader` has the reason for a crash. Nothing is lost: the sync state is saved after every upload, so
the next run picks up where this one stopped, and patients that left the source are deleted only by a
run that reaches the end. Start one with `POST /admin/sync`, or leave it to the schedule.

**`POST /admin/sync` answers `409`.** A sync is already running - the scheduled one, or an earlier
`POST`. Follow it with `GET /admin/sync` rather than starting another.

## 11. Known gaps

- Neither source API authenticates callers, and neither does the uploader's `/admin/sync` or
  `/admin/ontology/unmapped`. Section 6 is the mitigation, not a fix.
- `Clinical.diagnosis` goes out empty until ICD-10 terms are loaded into the catalogue's `Diagnosis`
  ontology, which is the schema owner's decision.
- Radiology and whole-slide imaging have no source service. Their URLs are blank, they are never
  contacted, and nothing of theirs is published.
- The production `FairGenomes` schema is still the older v1.3 model and cannot receive these
  payloads. `FairGenomesTest` is the only valid target today.

## See also

- [`catalogue-api-contract.md`](catalogue-api-contract.md) — what the catalogue accepts and why
- [`pseudonymization.md`](pseudonymization.md) — which identifier every published field carries
- [`../ARCHITECTURE.md`](../ARCHITECTURE.md) — how the services fit together
- [`../DEVELOPMENT.md`](../DEVELOPMENT.md) — building and testing from source
