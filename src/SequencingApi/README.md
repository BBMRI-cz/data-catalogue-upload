# sequencing_api

Source API service for sequencing data, part of the data-catalogue sync system (#30). It follows the
same **Clean Architecture + DDD** layering as [biobank_api](../BiobankApi): a domain with aggregates
and invariant factories, a CQRS application layer dispatched through the
[`Mediator`](https://github.com/martinothamar/Mediator) source generator, EF Core for persistence, and
an ASP.NET Core Minimal API host. Ingestion runs in-process in the Web host (weekly Quartz job +
`POST /admin/ingest`, both through `IngestionRunner`), and `GET /admin/ingest` reports the latest.

> **Status: ingesting.** Domain (#54), persistence (#55) and the MMCI ingestion pipeline (#56) have
> landed, the scheduled entrypoint (#57) runs it weekly, and #154 moved the model to the run-owned
> shape of #152. Search the tree for `ponytail:` to find the deliberate shortcuts.

## Domain model

Kept **biobank-agnostic** — the first source's folder layout, vendor report formats and library-matching
rules all stay in the ingestion adapter — and shaped the way the source is stored (#152), so that an
extraction file could read it table by table. The exception is what the API computes from what it reads:
a library's id, and an analysis's file roles from its file names (#159), whose rules live in `Create`.

Three aggregate roots, referencing each other by identity only:

```
SequencingRunAggregate (RunId)                  LibraryAggregate (LibraryId = name slug + -yyyyMMdd)
  └── RunSample (RunId + PseudonymizedPredictiveNumber)        ▲
        ├── LibraryClue?                                        │
        ├── LibraryId? ─────────────────────────────────────────┘
        └── Analysis?                           PredictiveMappingAggregate (PseudonymizedPredictiveNumber)
              ├── FileNames[]                     ├── PredictiveNumber
              ├── FileRoles[] (derived)           └── NormalizedPredictiveNumber (derived)
              └── QualityMetrics?
```

**The run is the root**, because MMCI's tree is organised by run: a run folder holds one folder per
sample, and becomes one aggregate owning one `RunSample` per folder. **There is no sample aggregate.**
A sample sequenced twice is two run-samples carrying the same pseudonym, in two runs; `GET
/sequencing` groups them back together by pseudonym when it serves them.

A library is shared by hundreds of run-samples, so it is its own root, stored once. A run-sample
names it by `LibraryId` — matched during ingest — and keeps the text it was matched from as its
`LibraryClue`, so the match can be re-checked. The pseudonymizer's mapping is its own root too: one
entry per pseudonym, stored whether or not a sample folder carries it. A run-sample whose pseudonym no
entry names is stored but never served.

**Individual variant records are deliberately not modelled.** Nothing in the catalogue path consumes
them, and they would be by far the largest table in the service. An analysis references its variant
calls as the roles of its outputs (`FileRole.Vcf`, `FileRole.VcfFiltered`, `FileRole.VariantReport`).
Add a `Variant` entity the day something actually queries variants.

**An analysis records the names of the files it left, and computes the kinds of output from them.**
`Analysis.FileNames` holds each file its folder holds, as read, relative to that folder
(`Reports/p0001_Mutation_Report1.vcf`); `Analysis.FileRoles` is computed from them in `Create`, each
role once, in the order of the names - as a library computes its own id. The rules that tell a role
from a name live in the domain, so a source (and an extraction file) states only what it holds. FAIR
Genomes has no file inventory, so the catalogue takes only the roles, and `GET /sequencing` serves only
them; sizes and checksums are stored for nobody.

**`QualityMetrics` holds only what the catalogue consumes**, which is two numbers: `MedianReadDepth`
and `ObservedReadLength`. FAIR Genomes' `Sequencing` sheet names six quality fields, and MMCI's
sources can state only these two — there is no median depth, no insert size and no TR20 anywhere in
the tree, and everything else the pipeline reports (read counts, on-target rate, variant summaries)
has no field to land in. An earlier version stored eleven metrics; nine were null in every row of the
production corpus and none of them reached the catalogue. They stay recoverable by re-reading the
source reports if a consumer ever appears.

**`QualityMetrics` hangs off `Analysis` only.** Both metrics are computed by the analysis pipeline,
not by the instrument. A run measures exactly one quality number, so it carries a plain
`PercentageQ30` property instead of a mostly-null metrics object, and `RunSample` carries none at all.

A run-sample is identified within its run by its pseudonym — a sample is sequenced at most once per
run, and `SequencingRunAggregate.Create` rejects a repeated pseudonym so that stays true.

Invariants **and value cleaning** live in the `Create(...)` factories (`ErrorOr<T>`, first failure
wins), sharing the internal `Common/Normalize` helper. Cleaning is limited to already-typed values —
trimming, whitespace collapsing, case folding, gene-symbol lists and the canonical `year-number` form
of a predictive number. Turning
source text into numbers or dates is decoding, not domain logic, and stays in Infrastructure.

## Ingestion pipeline

> Which source file fills which field, and which class reads it, is documented in
> [`docs/mmci-ingestion-map.md`](../../docs/mmci-ingestion-map.md). Start there when a field is empty
> or wrong.

`IngestRecordsCommand` reads the `ISequencingDataSource` port and, when the read succeeds, **replaces
everything stored**: it deletes the libraries, the mapping and the runs, then saves the three lists
through one repository per aggregate root, each in isolated batches, so one bad record is reported
rather than fatal. It is dispatched by the
weekly Quartz `IngestionJob` and by `POST /admin/ingest`, both through the singleton `IngestionRunner`,
whose one-slot lock keeps a manual and a scheduled ingest from overlapping. The handler records each
ingest in the `ingest_run` table as it starts and completes the row with the counts, the reader's
errors or the reason it could not run, which is what `GET /admin/ingest` serves. It is idempotent —
re-running over an unchanged tree stores the same rows again.

**One directory per source adapter**, under `Infrastructure/DataSource/<Facility>/`. MMCI is the first
and currently only one (`DataSource/Mmci/`): a tree walk plus readers for the run metadata XML, the
sample sheet, the sample folders, the NextGENe statistics reports, the libraries table and the
pseudonymizer's mapping file. Another facility supplies its own folder and is registered in
`DependencyInjection`; nothing else changes. All of MMCI's quirks — Windows-1250 text, decimal commas,
a run filed under two subtypes, a sample sheet that disagrees with the folders — stay inside that folder, which is what
keeps the domain biobank-agnostic.

### The two predictive numbers

MMCI has two values that both go by that name, and they land in different places:

| Value | Where it comes from | Domain field |
|---|---|---|
| **Pseudonymized** (`mmci_predictive_<uuid>`) | the `Samples/<…>/` folder name in the run tree | `RunSample.PseudonymizedPredictiveNumber`, and the id of its mapping entry |
| **Real** (e.g. `4-21`) | `predictive.json` in the mapping-table directory | `PredictiveMappingAggregate.PredictiveNumber` |

The real one is what biobank_api stores as a sample's `predictive_number`, so it is the only thing
that lets the two services be joined — and it is what `GET /sequencing?predictive_number=` takes. It
is matched on its canonical `year-number` form (`NormalizedPredictiveNumber`, stored and indexed) or
verbatim, so `2029/5678` finds `2029_5678_DNA` and `5678-29`. The mapping directory's `patient.json`
and `samples.json` are deliberately never opened — this service holds no patient data. **A missing or
empty mapping table refuses the ingest**: every ingest replaces what is stored, so ingesting without
it would erase the one route the uploader joins on.

The data report calls this field `subject_ref` (§4.1). It is named `PredictiveNumber` here because
that is what it is; the pseudonymized one stays qualified as such wherever both are in scope.

### What is deliberately never read

The reads (`FASTQ/`): no stored field comes from them. Nor the run's read structure, run number,
reagent kit or chemistry, or the sample sheet's assay, workflow and sample type — none of them has a
catalogue field. The full list is in the ingestion map.

## Projects

| Layer | Project | Notes |
|-------|---------|-------|
| Domain | `SequencingApi.Domain` | `Runs/`, `Libraries/`, `PredictiveMappings/` aggregates; `QualityMetrics` + `Enums.cs` at the root; `Common/` base types, typed ids and `Normalize`. |
| Application | `SequencingApi.Application` | `IngestRecordsCommand`, `GetLatestIngestRunQuery`, `GetSequencingQuery` (+ its validator), `GetSummaryQuery`, `GetExtractionSchemaQuery`; the `ISequencingDataSource` port, one repository port per aggregate root, the `ISequencingReader` and `ISequencingStatsReader` read ports, `IIngestRunRepository` and `IExtractionSchema`; Mediator/FluentValidation wiring. |
| Infrastructure | `SequencingApi.Infrastructure` | `SequencingDbContext` (six tables plus `ingest_run`), the repositories and the two SQL readers, hand-written mappers, `SequencingOptions`, design-time factory, the MMCI source adapter in `DataSource/Mmci/`, and the target schema `sequencing-api` in `Extraction/`, loaded through the shared extraction engine at startup. |
| Web | `SequencingApi.Web` | Minimal-API host (endpoints below), the Quartz `IngestionJob` and the `IngestionRunner` it shares with `POST /admin/ingest`. Each `Endpoints/*.cs` file holds its route **and** the response records it serves; the projection lives in `Mapping/`. |

## HTTP API

JSON is snake_case throughout, both property names and enum values (`FileRole.BamIndex` → `bam_index`).

| Endpoint | Purpose |
|---|---|
| `GET /health` | Liveness. |
| `GET /sequencing?predictive_number=<x>` | Everything held for one predictive number. |
| `GET /summary` | Corpus-wide totals (`GetSummaryQueryResult`). |
| `POST /admin/ingest` | Starts the ingestion pipeline in the background - the same command the weekly job dispatches - and answers `202` at once, or `409` while an ingest is already running. |
| `GET /admin/ingest` | `{running, last_run}`: whether an ingest is running, and the latest one's counts, errors and `failure` (`null` before the first; no `finished_at` while running or if it was cut short). |
| `GET /admin/extraction/schema` | The target schema extraction files are written against, `sequencing-api` version 1, byte for byte as embedded: the six tables in Frictionless Table Schema v2, but the four columns the API computes ([`docs/extraction.md`](../../docs/extraction.md#sequencing_apis-target-schema-sequencing-api-version-1)). |

### `GET /sequencing`

Takes the **real** predictive number — the one biobank_api serves as a sample's `predictive_number`,
not the pseudonymized id that names the sample folder. See "The two predictive numbers" above.

Returns this service's own model, in the model's names, not the uploader's FAIR vocabulary; the
uploader maps it on its side, the same division biobank_api uses. Shape:

```
{ predictive_number, samples: [ { pseudonymized_predictive_number, run_samples: [ {
    run_id, run_date, platform, instrument_id, flowcell_id, source_class, experiment_name,
    percentage_q30, cluster_count_passing_filter, percentage_clusters_passing_filter,
    cluster_density, estimated_yield, completion_status, error_description, lane_count,
    library: { input_amount, library_prep_kit, pcr_free, target_enrichment_kit,
               umi_present, intended_insert_size, intended_read_length, genes: [] } | null,
    analysis: { pipeline_name, reference_genome, file_roles: [],
                quality: { median_read_depth, observed_read_length } | null } | null
} ] } ] }
```

- **`samples` is a list**, one per pseudonym the number maps to. A predictive number is not unique
  here, and each sample lists its run-samples - one for every run it was sequenced in - ordered by
  run id, each with its run's metadata flattened in.
- **Unknown number → `200` with `samples: []`**, never `404`. "This patient has no sequencing" is the
  normal answer, and the uploader's gateway calls `EnsureSuccessStatusCode`, so a 404 would throw there.
- **Missing or blank `predictive_number` → `400`**, so a malformed request cannot be mistaken for an
  empty one.
- **`library` is null when no stored library is linked.** A run-sample references its
  library by id with no foreign key, so a run-sample the matcher could not place, or one whose library
  is no longer in the table, is legal and still served.

## Configuration (environment variables)

Defaults keep the service runnable with no environment set.

| Variable | Default | Purpose |
|----------|---------|---------|
| `POSTGRES_HOST` / `POSTGRES_PORT` | `localhost` / `5434` | Database host/port. |
| `POSTGRES_DB` / `POSTGRES_USER` / `POSTGRES_PASSWORD` | `sequencing_api` / `postgres` / `postgres` | Database name and credentials. |
| `SEQUENCING_PORT` | `8002` | HTTP port (bind via `ASPNETCORE_URLS` in the container). |
| `SEQUENCING_DATA_PATH` | `data/organised-runs` | Root of the organised sequencing run tree. |
| `SEQUENCING_LIBRARIES_PATH` | `data/libraries` | Versioned libraries table (`Libraries*.csv`); the BED files beside it are not read. |
| `SEQUENCING_MAPPING_TABLE_PATH` | `data/mapping-table` | Pseudonymizer output; only `predictive.json` is read. |
| `SEQUENCING_INGEST_CRON` | `0 0 17 ? * SUN` | Quartz ingestion schedule (Sundays 17:00 UTC). |
| `DisableScheduler` | `false` | `true` disables the Quartz job (used by integration tests). |
| `RUN_MIGRATIONS` | unset | `true` applies EF migrations on startup (set by the container). |

## Running locally

```bash
# start the database
docker compose -f compose.sequencing.yml up -d sequencing-db

# run the API (applies EF migrations on startup when RUN_MIGRATIONS=true)
RUN_MIGRATIONS=true POSTGRES_PORT=5434 \
  dotnet run --project src/SequencingApi/SequencingApi.Web    # http://localhost:8002

curl http://localhost:8002/health                 # {"status":"ok"}
curl -X POST http://localhost:8002/admin/ingest    # 202: started in the background
curl http://localhost:8002/admin/ingest            # {"running": ..., "last_run": {ingested_runs, ingested_run_samples, ingested_libraries, ingested_mapping_entries, error_count, ...}}
curl http://localhost:8002/admin/extraction/schema # {"name": "sequencing-api", "version": 1, "tables": {...}}
```
