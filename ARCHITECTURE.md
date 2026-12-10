# Architecture Overview

> This repository is a **.NET solution** (`DataCatalogueUpload.slnx`). The services - the `uploader`
> sync service and the source APIs (`biobank_api` and `sequencing_api`) - live under `src/`.
> This document describes the **uploader** and the end-to-end data flow; each service follows the same
> Clean Architecture layering. See [`AGENTS.md`](AGENTS.md) for the solution layout.

The uploader synchronizes patient-related data from multiple source systems into the data catalogue.

At a high level:
- each source system exposes its own API,
- the sync job calls those APIs,
- it aggregates source data into one patient-level record,
- and upserts that record to the catalogue.

```mermaid
flowchart LR
    subgraph sourceSystems [Source Systems]
        Biobank[("Biobank")]
        Radiology[("Radiology")]
        Sequencing[("Sequencing")]
        WsiSlides[("WSI / Slides")]
    end

    subgraph sourceApis [Source APIs]
        BiobankApi["Biobank API"]
        RadiologyApi["Radiology API"]
        SequencingApi["Sequencing API"]
        WsiApi["WSI API"]
    end

    Biobank --- BiobankApi
    Radiology --- RadiologyApi
    Sequencing --- SequencingApi
    WsiSlides --- WsiApi

    SyncJob["Sync Job: aggregate per patient"]

    BiobankApi --> SyncJob
    RadiologyApi --> SyncJob
    SequencingApi --> SyncJob
    WsiApi --> SyncJob

    SyncJob -->|"GraphQL save/delete"| CatalogueApi["MOLGENIS EMX2 GraphQL API"]
    CatalogueApi --> Catalogue[("FairGenomes schema")]
```

In one sentence: for each patient, the sync job reads from all source APIs, aggregates the data into one coherent record, and uploads it into the data catalogue.

## When a sync runs

`Uploader.Host` is a long-running ASP.NET Core host, like the two source APIs. A sync starts in one
of two ways, both through the singleton `SyncRunner`:

- the Quartz `SyncJob`, on `UPLOADER_SYNC_CRON` (default Mon/Wed/Fri 02:00 UTC, after the source
  APIs' Sunday ingests), and
- `POST /admin/sync`, which starts one in the background and answers `202` at once, or `409` while
  one is already running.

`SyncRunner` holds a one-slot lock, so the two never overlap: a scheduled turn that finds a manual
sync running is skipped, not queued. `GET /admin/sync` reports whether a sync is running and the
latest `sync_run` row. The source APIs start their ingests the same way (`IngestionRunner`,
`POST`/`GET /admin/ingest`).

## Code structure (Clean Architecture / layered)

The uploader's projects under `src/Uploader/` follow a strict dependency direction: `Host` -> `Infrastructure` -> `Application` -> `Domain`. The domain layer has no outward dependencies.

```mermaid
flowchart TD
    Main["Uploader.Host (composition root)"]

    subgraph application [Application - CQRS]
        SyncService["RunCatalogueSyncCommandHandler"]
        Mapper["Mapping/ (hand-written: source DTO -> catalogue rows and aggregates)"]
        Ports["Abstractions (port interfaces)"]
    end

    subgraph domain [Domain - models + domain services]
        Models["record models + aggregates"]
        Planner["FingerprintSyncPlanner"]
        Fingerprint["Fingerprint.Of"]
    end

    subgraph infrastructure [Infrastructure - adapters]
        HttpClients["Http/ (typed HttpClient gateways)"]
        Db["Persistence/ (EF Core + repositories)"]
    end

    Main --> SyncService
    Main --> HttpClients
    Main --> Db
    SyncService --> Planner
    SyncService --> Mapper
    SyncService --> Ports
    Mapper --> Models
    Planner --> Fingerprint
    HttpClients -.implements.-> Ports
    Db -.implements.-> Ports
```

| Layer | Path | Responsibility |
|-------|------|----------------|
| Domain | `src/Uploader/Uploader.Domain/` | The aggregates the planner reads - patient (id, consent), sample (id, patient, sequencing and WSI links) and sequencing (predictive number, owning sample) carry no copy of the catalogue row; WSI and imaging keep their value objects - plus the domain service `FingerprintSyncPlanner`, and the `Fingerprint` value object (SHA-256 over JSON) the planner compares. No I/O, no framework dependencies. |
| Application | `src/Uploader/Uploader.Application/` | CQRS `RunCatalogueSyncCommand` + handler, `Dtos/` + the hand-written mappers (`Mapping/`, one folder per source), and the port interfaces in `Abstractions/`. The biobank and sequencing responses go straight to the EMX2 rows under `Dtos/Catalogue/`: `CataloguePatientMapper`, `CatalogueSampleMapper` and `CatalogueSequencingMapper` build each payload and its thin aggregate, placing values and substituting a pseudonym for every real identifier in one step - see [`docs/pseudonymization.md`](docs/pseudonymization.md). WSI and radiology still map to an aggregate first (`WsiMapper`, `ImagingStudyMapper`). `BiobankMapping` holds the biobank's derived values and `SequencingMapping` the derived FAIR identifiers, the constant sequencing method and the packed quality metrics. A source value becomes an ontology term through the run's `TermResolver` (`Mapping/Ontology/`) - a live term as is, else the run's `MappingFile` (from `mapping-files/mmci.json`, through the `IMappingFileProvider` port), else the two `CodeRules` (ICD-10 dot, gene star), else unmapped - for all 18 ontology fields - the patient's, the sample's (a material code looked up with its sample type as context, the biobank's label riding beside an unmapped one as a hint) and the sequencing's (kits, gene symbols with their star, platform, instrument serial, file roles, reference-genome alias) - see [`docs/ontology-mapping.md`](docs/ontology-mapping.md). The handler builds each patient, sample and sequencing payload once per run and fingerprints that same object for the planner, so change detection sees exactly what the catalogue receives. |
| Infrastructure | `src/Uploader/Uploader.Infrastructure/` | Adapters implementing the ports: typed `HttpClient` gateways (`Http/`), EF Core + repositories (`Persistence/`), and the mapping file (`MappingFiles/`): `MappingFileOnDisk` reads the file `UPLOADER_MAPPING_FILE` names at every sync, and `MappingFileParser` checks it against the embedded JSON Schema and for duplicate values, reporting every problem with its path. |
| Host | `src/Uploader/Uploader.Host/` | Composition root and Minimal API (`GET /health`, `POST`/`GET /admin/sync`, `GET /admin/ontology/unmapped`), plus `Scheduling/`: the Quartz `SyncJob` and the `SyncRunner` both triggers go through. |

The ports in `Uploader.Application/Abstractions` (`ISourceDataGateway`, `ICatalogueGateway`, `ISyncStateRepository`, `ISyncRunRepository`, `IUnmappedValueRepository`, `IPseudonymMap`, `IMappingFileProvider`) are interfaces. Infrastructure provides concrete implementations, and `Uploader.Host` wires them together from environment variables. Planning is a domain service (`ISyncPlanner`).

## Shared code: the extraction engine

The services share no project: each owns its domain, its DDD base types and its persistence, and
reaches the others only over HTTP. There is one exception, `src/ExtractionEngine`, the shared
**extraction engine** (#131). Reading a data file the way an approved extraction file says is the same
work for biobank_api, sequencing_api and the future WSI and radiology APIs, so it is written once. The
exception holds because the engine is shaped so it cannot couple the services:

- **No domain.** It knows tables, columns, types and keys, never patients, samples or runs. Each API
  turns the engine's records into its own aggregates through its own `Create(...)` factories.
- **Referenced only from an API's Infrastructure**, behind that API's own ports - for biobank_api,
  `BiobankApi.Infrastructure`, and for sequencing_api, `SequencingApi.Infrastructure`. No Domain, Application or host project references it: the host gets it
  only transitively, to run it, and its code reaches the engine only through those ports.
- **ErrorOr and JsonSchema.Net are its only dependencies** - JsonSchema.Net, with the JsonPointer.Net it
  brings, to check an extraction file against its JSON Schema; no EF Core, ASP.NET, Mediator or service.

```mermaid
flowchart LR
    subgraph biobank [biobank_api]
        BWeb["Web"] --> BInfra["Infrastructure"] --> BApp["Application"] --> BDom["Domain"]
    end
    subgraph sequencing [sequencing_api]
        SWeb["Web"] --> SInfra["Infrastructure"] --> SApp["Application"] --> SDom["Domain"]
    end
    Engine["ExtractionEngine (no domain)"]
    BInfra --> Engine
    SInfra --> Engine
```

The engine parses the *target schema* each API publishes - its tables and columns in Frictionless Table
Schema v2 - and each API serves its own at `GET /admin/extraction/schema`: `biobank-api` and
`sequencing-api`, both loaded through the engine at startup, so a schema that does not load stops the
host. sequencing_api publishes its schema ahead of reading through the engine: its MMCI reader still
fills its tables. The engine's one entry point,
`Extractor.Extract`, runs an extraction file over a data directory and returns plain records. It is
biobank_api's only reader: the engine-backed `ExtractionPatientSource` sits behind the
`IPatientExportSource` port, runs the extraction file `BIOBANK_EXTRACTION_FILE` names (the host refuses to
start without one) and binds each patient record, with the samples and specimens the engine read under
it, through the domain's `Create(...)` factories. MMCI's extraction file declares `repeats: accumulate` on
`patient`, so the engine returns each weekly export's copy of a patient and the source folds them with its
export history; under the default `once`, the engine refuses a patient id read twice. The hand-written XML
reader it replaced was deleted once the parity run over MMCI's whole archive (#139) found the two storing
the same patients. Each engine ingest
records the extraction file's hash and a gap list - the columns the file has no line for, and the mapped
lines that found nothing - in its run log (`ingest_run_extraction` and its gap rows), served at
`GET /admin/extraction/gaps`. [`docs/extraction.md`](docs/extraction.md) covers the engine, the target
schema and the extraction file format.

## The sequencing API's model

sequencing_api stores its data the way MMCI's run tree is organised (#152): by run. Three aggregate
roots, each with its own repository, reference each other by id only - an indexed column with no
foreign key:

- `SequencingRunAggregate` owns one `RunSample` per sample folder, keyed within the run by its
  pseudonymized predictive number. A run-sample carries the text its library was matched from
  (`LibraryClue`), the matched `LibraryId`, and at most one `Analysis` (pipeline, reference genome,
  the names of the files its folder holds, the roles of its outputs, and at most one
  `QualityMetrics`). The analysis computes its roles from its file names, as a library computes its
  own id from its name, so a source says only what it holds.
- `LibraryAggregate` is one row of the libraries table - the preparation settings and the genes -
  keyed by its name and start date, and stored once however many run-samples use it.
- `PredictiveMappingAggregate` is one entry of the pseudonymizer's mapping: pseudonym -> real
  predictive number, with its canonical `year-number` form.

```mermaid
erDiagram
    sequencing_run ||--o{ run_sample : "owns (FK, cascade)"
    run_sample ||--o| analysis : "0..1, keyed like it"
    analysis ||--o| quality_metrics : "0..1, keyed like it"
    run_sample }o..o| library : "library_id (index, no FK)"
    run_sample }o..o| predictive_mapping : "pseudonym (index, no FK)"
```

A resequenced sample is several run-samples carrying one pseudonym; there is no sample aggregate. Each
ingest replaces everything: `IngestRecordsCommand` clears the three roots' tables and saves what the
source read, through `ISequencingRunRepository`, `ILibraryRepository` and
`IPredictiveMappingRepository`. Reads never load an aggregate: `ISequencingReader` serves
`GET /sequencing` by joining the mapping entries the number matches (in its canonical form or
verbatim) to their run-samples, runs and libraries in one query, and `ISequencingStatsReader` computes
`/summary`. The uploader asks with the biobank's real predictive number and gets
`samples[] -> run_samples[]` back, one sample per pseudonymized predictive number. [`docs/mmci-ingestion-map.md`](docs/mmci-ingestion-map.md)
maps every field to the file it comes from.

The six tables are also the target schema an extraction file is written against, `sequencing-api`
version 1, served at `GET /admin/extraction/schema`: every stored column but the four the API computes
(`run_sample.library_id`, `library.library_id`, `predictive_mapping.normalized_predictive_number` and
`analysis.file_roles`), with `run_sample`, `analysis` and `quality_metrics` each a child of the table
above it through a foreign key. `ExtractionSchemaPinTests` holds the schema to the EF Core model.

## Sync flow

```mermaid
flowchart TD
    Start["Record the run as started in sync_run"]
    Terms["Read the live term lists, load the mapping file"]
    Fetch["Fetch all patients from biobank API"]
    Build["For each patient: build the aggregates (patient, samples, sequencing, WSI, radiology), then the patient and sample rows once"]
    Plan["Plan per-entity ops via SHA-256 fingerprints"]
    Decide{"Fingerprint vs stored state"}
    Create["CREATE (no state, soft-deleted, or never written)"]
    Update["UPDATE (fingerprint changed, or last attempt failed)"]
    Skip["SKIP (unchanged)"]
    Delete["DELETE (gone from source)"]
    Execute["Execute upserts/deletes to catalogue"]
    Persist["Complete the sync_run row with the run summary"]

    Start --> Terms --> Fetch --> Build --> Plan --> Decide
    Decide --> Create
    Decide --> Update
    Decide --> Skip
    Decide --> Delete
    Create --> Execute
    Update --> Execute
    Skip --> Execute
    Delete --> Execute
    Execute --> Persist
```

0. **Record** the run in `sync_run` before any work, with no `finished_at`. A run cut short by a
   crash or a restart keeps that unfinished row, which is how `GET /admin/sync` tells it apart. Then
   publish the study, read the live term list of every ontology field the uploader fills, and load
   the mapping file, `mapping-files/mmci.json`, afresh - once each, before the first patient, so every
   value is resolved against them. The file's sha256 and `source` go into `sync_run_mapping_file` as
   it loads, so every run says which mappings it published with.
1. **Fetch** all patients from the biobank API (`GET /patients`).
2. **Aggregate** each patient: the patient and sample identities and links from the biobank payload, sequencing (by `predictive_number`), WSI (by `bioptic_number` - the biobank serves none, so this stays empty until #31), and radiology (by `accession_numbers`, patient-level and sample-level combined). Every source serves its own vocabulary, and a code with no term that means the same thing is left out rather than guessed at. Every ontology value - the patient's, the sample's and the sequencing's - is resolved by the run's `TermResolver` while its row is built, before it is fingerprinted, and a value it cannot place is left out of a row that still goes out, counted once per row that held it and logged once per run as unmapped (only for an upload-eligible patient). The sequencing API answers with `samples[] -> runs[]` - a predictive number is not unique and a sample can be resequenced - which the uploader flattens into one FAIR `SamplePreparation` per (sample, run) pair, MammaPrint runs left out. A predictive number belongs to a case, so every sample of one surgery carries it: each number is fetched once and hangs from one owner sample, which `SequencingOwner` picks with tumour tissue first. An unknown predictive number comes back `200` with an empty `samples`, and a number sequenced only for MammaPrint has nothing left either: no sequencing aggregate, and not a failure. Once the patient's pseudonyms are resolved, `CataloguePatientMapper` and `CatalogueSampleMapper` build the patient and sample rows straight from the biobank payload, and `CatalogueSequencingMapper` the sequencing rows straight from the sequencing response under the owner's pseudonym, once per run.
3. **Plan** per-entity operations in dependency order using SHA-256 fingerprints of the rows the catalogue would receive (the handler hashes each row with `Fingerprint.Of(...)` - the patient, sample and sequencing rows it built in step 2 - and the upsert sends the very objects that were hashed, so a mapping fix or a new study id re-sends a row whose source data did not change): CREATE when the entity was never successfully written (no prior state, a soft-deleted one, or no catalogue id yet), UPDATE when the fingerprint changed or the last attempt failed (the fingerprint is stored before the upsert, so a failure is retried rather than skipped), SKIP when unchanged, DELETE when entities disappear from the source.
4. **Execute** the plan against the catalogue's GraphQL API. One aggregate becomes several EMX2
   rows across several tables - a patient is a `Personal`, an `IndividualConsent` and a `Clinical` -
   written parents first, because each references the one before.
5. **Patients missing** from the current run are soft-deleted in the DB subtree, and deleted in the
   catalogue if they were ever published (`ISyncState.WasPublished`). Deletes run child before parent, deepest first: EMX2 refuses to remove a row another row
   still references, so any other order fails loudly instead of leaving orphans behind.
6. **Record the unmapped list** in `unmapped_value`: each distinct value the run left unmapped, keyed
   on field, value and context - for a material code its sample type, exactly what a mapping entry is
   keyed on - with the biobank's label beside the key as a hint, in a column of its own, and the
   number of rows that held it. A run every source answered replaces the list; one a source did not
   answer only adds and updates, so an outage does not empty it. `GET /admin/ontology/unmapped` serves
   it to the ontology-mapping student, the key as `context` and the label under `hints` - see
   [`docs/ontology-mapping.md`](docs/ontology-mapping.md).
7. **Complete** the `sync_run` row with `finished_at` and the run summary (scanned / changed /
   uploaded / deleted / skipped / failed / source_unavailable / unmapped). A run that ends before syncing
   anything - the study cannot be published, the term lists cannot be read or name a column that is
   not an ontology, the mapping file cannot be loaded or fails its checks, or the biobank cannot be
   listed - also records why, in `failure`, with every reason it was given.

Upload eligibility: a patient is only uploaded if they consented and have at least one sample (`PatientCatalogueData.IsUploadEligible`). Consent is checked explicitly rather than being left to follow from the biobank refusing to attach samples to a non-consenting patient. An ineligible patient who was ever published (`ISyncState.WasPublished`: it has a catalogue id, or an upsert failed part-way) is deleted after its children; one who never was gets no operation at all and leaves no sync state, so a later run cannot mistake it for a published patient.

## Sync state machine

Two enums in `Uploader.Domain/Sync/SyncState.cs` drive change detection. They are distinct concepts:

- **`SyncOp`** is the *decision* the planner makes for an entity on this run: `CREATE`, `UPDATE`, `SKIP`, or `DELETE`.
- **`SyncStatus`** is the *persisted state* of an entity in the DB between runs: `PENDING`, `SYNCED`, `FAILED`, or `DELETED`.

Each entity (patient, sample, sequencing, WSI, imaging study) carries its own state, persisted in its per-entity `*_sync_state` table alongside the fingerprint.

```mermaid
stateDiagram-v2
    [*] --> PENDING: planned (no prior state)
    PENDING --> SYNCED: upsert succeeded
    PENDING --> FAILED: upsert failed
    SYNCED --> SYNCED: UPDATE succeeded (fingerprint changed)
    SYNCED --> FAILED: UPDATE failed
    FAILED --> SYNCED: retried successfully on a later run
    SYNCED --> DELETED: entity gone from source (soft delete)
    FAILED --> DELETED: entity gone from source (soft delete)
    DELETED --> PENDING: entity reappears in source (re-CREATE)
```

| Status | Meaning | Set when |
|--------|---------|----------|
| `PENDING` | Planned this run, not yet executed (also the default for a brand-new entity). | Planner creates a new state, or no prior state exists (`FingerprintSyncPlanner`). |
| `SYNCED` | Successfully upserted to the catalogue. | Execution of a `CREATE`/`UPDATE` op succeeds (`RunCatalogueSyncCommandHandler`). |
| `FAILED` | The upsert/delete for this entity failed; the run continues for others. | The catalogue gateway returns an error for an op (`RunCatalogueSyncCommandHandler`). |
| `DELETED` | Entity disappeared from the source; deleted in the catalogue and soft-deleted in the DB. | Planner emits a `DELETE` op, or the repository soft-deletes a subtree (`FingerprintSyncPlanner`, `SyncStateRepository`). |

A soft-deleted (`DELETED`) entity that reappears in the source is treated as a fresh `CREATE` on the next run, returning it to `PENDING` → `SYNCED`.
