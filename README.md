# data-catalogue-upload

A **.NET solution** for the data-catalogue sync system: the sync job and the source API
services it reads from. The solution is [`DataCatalogueUpload.slnx`](DataCatalogueUpload.slnx) at the repo root.

| Service | Projects | What it is |
|---------|----------|------------|
| uploader | [`src/Uploader`](src/Uploader) | Sync service: on an in-process Quartz schedule (and on demand), aggregates per-patient data from the source APIs and saves it into a MOLGENIS EMX2 catalogue, resolving ontology terms through MMCI's mapping file (`mapping-files/`). |
| biobank_api | [`src/BiobankApi`](src/BiobankApi) | Source API service: parses biobank XML exports and serves the patient/sample/clinical endpoints the uploader consumes. |
| sequencing_api | [`src/SequencingApi`](src/SequencingApi) | Source API service for sequencing data (domain model landed; persistence and endpoints land with #55/#58). Same Clean Architecture layering and in-process Quartz ingestion as biobank_api. |
| extraction engine | [`src/ExtractionEngine`](src/ExtractionEngine) | Not a service: the shared library that reads a source the way an extraction file says, against the target schema an API publishes. biobank_api and sequencing_api each serve their target schema at `GET /admin/extraction/schema`; biobank_api reads its exports' patients, samples and specimens only through the engine and MMCI's extraction file (`extraction-files/`). No domain, referenced only from an API's Infrastructure. |

Each service is its own set of projects (Domain / Application / Infrastructure / host) following
**Clean Architecture + DDD**: a rich domain with aggregates and domain services that enforce their
own invariants (factories return `ErrorOr` validation errors), a CQRS
application layer dispatched through the free [`Mediator`](https://github.com/martinothamar/Mediator)
source generator with handlers returning `ErrorOr` and FluentValidation request validators, EF Core
for persistence, and ASP.NET Core Minimal API for the HTTP surface. Each service owns its own PostgreSQL database and EF Core migrations.

## Quickstart

```bash
dotnet restore DataCatalogueUpload.slnx
dotnet build DataCatalogueUpload.slnx
dotnet test DataCatalogueUpload.slnx

# start both databases
docker compose -f compose.uploader.yml up -d uploader-db
docker compose -f compose.biobank.yml up -d biobank-db

# run the biobank API (applies its EF migrations on startup when RUN_MIGRATIONS=true); it reads its
# exports only through an extraction file, and will not start without one
RUN_MIGRATIONS=true POSTGRES_PORT=5433 BIOBANK_EXTRACTION_FILE=extraction-files/mmci.json \
  dotnet run --project src/BiobankApi/BiobankApi.Web          # http://localhost:8001

# start an ingest on the running API (also runs weekly via the Quartz schedule), then check on it
curl -X POST http://localhost:8001/admin/ingest     # 202: started in the background
curl http://localhost:8001/admin/ingest             # {"running": ..., "last_run": {...}}
curl http://localhost:8001/admin/extraction/schema  # its target schema: the columns it stores, in Table Schema v2
curl http://localhost:8001/admin/extraction/gaps    # what the extraction file left undone (after an ingest)

# point the sync service at a catalogue: copy .env.example to .env and fill in CATALOGUE_TOKEN
cp .env.example .env

# run the sync service (syncs Mon/Wed/Fri 02:00 UTC), then sync now and check on it; it resolves
# ontology terms through a mapping file, and will not start without one
RUN_MIGRATIONS=true ASPNETCORE_URLS=http://localhost:8003 UPLOADER_MAPPING_FILE=mapping-files/mmci.json \
  dotnet run --project src/Uploader/Uploader.Host
curl -X POST http://localhost:8003/admin/sync       # 202: started in the background
curl http://localhost:8003/admin/sync               # {"running": ..., "last_run": {...}}
curl http://localhost:8003/admin/ontology/unmapped  # values no ontology term was found for
```

See [`DEVELOPMENT.md`](DEVELOPMENT.md) for full setup, [`ARCHITECTURE.md`](ARCHITECTURE.md) for the
design, [`docs/catalogue-api-contract.md`](docs/catalogue-api-contract.md) for what the catalogue
accepts, [`docs/ontology-mapping.md`](docs/ontology-mapping.md) for how a source value becomes one
of its ontology terms, [`docs/extraction.md`](docs/extraction.md) for the extraction engine and the
schema an API publishes, [`docs/patient-data-report.md`](docs/patient-data-report.md) for the
biobank XML format, and [`docs/ai-tools.md`](docs/ai-tools.md) for the two AI tools' architecture and
their inputs and outputs.

There is one compose file per stack — `compose.biobank.yml`, `compose.sequencing.yml` and
`compose.uploader.yml` — because the two source services each read a directory that exists on only
one machine, and a bind mount resolves only on the host running the container. Run the three
together on one machine, or one per machine.
[`docs/deployment.md`](docs/deployment.md) is the runbook either way.

## License

Licensed under the [Apache License 2.0](LICENSE).
