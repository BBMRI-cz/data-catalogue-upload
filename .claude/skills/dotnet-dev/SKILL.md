---
name: dotnet-dev
description: Coding patterns and architecture rules for the data-catalogue-upload .NET solution. Use when writing or modifying C# under src/ in any service (BiobankApi, SequencingApi, or Uploader) or the shared ExtractionEngine library - adding domain aggregates/value objects, application use cases (Mediator commands/queries) and ports, infrastructure adapters (EF Core repositories, the biobank's engine-backed export source, the uploader's typed HttpClient gateways), or hand-written mappers. Covers the solution layout, Clean Architecture layer boundaries, ErrorOr validation, FluentValidation request validators, central package management, and the build/format/test loop.
---

# .NET development (data-catalogue-upload)

One **.NET 10 solution** (`DataCatalogueUpload.slnx`) with services under `src/`, each its own set of
projects following **Clean Architecture + DDD**. Keep changes inside the right layer and the right service,
and validate with `dotnet format` + `dotnet build` before finishing.

## Solution layout

```
src/
├── BiobankApi/       BiobankApi.{Domain,Application,Infrastructure,Web}
├── SequencingApi/    SequencingApi.{Domain,Application,Infrastructure,Web}
├── Uploader/         Uploader.{Domain,Application,Infrastructure,Host}
└── ExtractionEngine/ shared extraction engine; no domain, ErrorOr + JsonSchema.Net only, referenced only from an API's Infrastructure
```

- **TFM `net10.0`**, nullable + implicit usings on, **warnings are errors** (set in `Directory.Build.props`).
- **Central package management.** All NuGet versions live in `Directory.Packages.props`. Add a package with
  `dotnet add <project> package <name>` (it writes a `<PackageVersion>` there). **Never** put `Version=` on
  an individual `<PackageReference>`.
- **No shared kernel** - each service owns its own DDD base types (`Common/` AggregateRoot, Entity,
  ValueObject, strongly-typed ids). Small deliberate duplication; do **not** introduce a shared project.
  **The one exception is `src/ExtractionEngine`** (#131, [`docs/extraction.md`](../../../docs/extraction.md)):
  a library *without a domain* - tables, columns, types, keys; never patients or samples - whose only
  dependencies are ErrorOr and JsonSchema.Net (with the JsonPointer.Net it brings), for the extraction
  file's JSON Schema (`EngineDependencyTests` guards it), and which only an API's **Infrastructure** may reference. Each API turns its records into aggregates through its own factories. Keep everything but its
  entry point and result types `internal`; don't give it a domain or reference it from another layer.

## Layers and dependency direction

Per service, dependencies only point inward: `Web|Host -> Infrastructure -> Application -> Domain`.

| Layer | Path (per service) | Put here | Never reference |
|-------|--------------------|----------|-----------------|
| Domain | `<Service>.Domain/` | Aggregates, value objects, invariants, domain services (uploader `FingerprintSyncPlanner`) | Application, Infrastructure, EF Core, `HttpClient`, `XmlReader` |
| Application | `<Service>.Application/` | Mediator commands/queries + handlers (`Features/`), ports (`Abstractions/`), DTOs, hand-written mappers (`Mapping/`), `Behaviors/` | concrete infrastructure types |
| Infrastructure | `<Service>.Infrastructure/` | EF Core `DbContext` + repositories (`Persistence/`), biobank's engine-backed export source and each source API's target schema (`Extraction/`), uploader typed `HttpClient` gateways (`Http/`), `Configuration/` options | - |

The host (`Web/Program.cs`, `Host/Program.cs`) is the **composition root** - the only place that wires
concrete infrastructure to the application via `AddApplication()` / `AddInfrastructure()` DI extensions.

## Patterns

**Domain models are `record`s; invariants live in a factory.** New aggregates/value objects validate in a
static `Create(...)` that returns `ErrorOr<T>` (collect validation errors), or throw `InvalidOperationException`
for truly unreachable invariant breaks (e.g. an exhaustive `switch` default). Mutable `*SyncState` classes in
the uploader are the deliberate exception.

```csharp
public static ErrorOr<PatientAggregate> Create(PatientId id, int? birthYear /* ... */)
{
    if (birthYear is < 1900 or > 2100)
        return Error.Validation("Patient.BirthYear", "birth year out of range");
    return new PatientAggregate(id /* ... */);
}
```

**No primary constructors on classes/structs.** Handlers, services, repositories, gateways, DbContexts,
and test fakes use an explicit constructor assigning `private readonly` fields (`_camelCase`); DbContexts
chain `: base(options)`. Positional **records** (DTOs, value objects, strongly-typed ids) keep their
parameter list - that idiom stays. The `IDE0290` "use primary constructor" suggestion is turned off in
`.editorconfig`.

**Use cases are Mediator commands/queries.** One `ICommand<ErrorOr<T>>` / `IQuery<...>` + handler per use
case under `Features/...`, dispatched via `ISender`. Handlers return `ErrorOr<T>` - do **not** throw for
expected failures. When a use case returns a structured payload, name the result type after the request -
`<Command>Result` (e.g. `RunCatalogueSyncCommandResult`, `IngestExportsCommandResult`) - in the same
`Features/` folder, one type per file.

**Application-level input validation is FluentValidation.** A request validator is an
`AbstractValidator<TCommand>` in the Application layer; `AddValidatorsFromAssembly` auto-registers it and the
`ValidationBehavior<,>` pipeline stage runs it, short-circuiting to an `ErrorOr` validation error before the
handler. This **complements** the domain `Create(...)` invariants, it does not replace them: validate request
shape/options here, aggregate invariants in the factory. `GetSequencingQueryValidator` is the worked example;
unit-test a validator directly (see the `testing` skill).

`ValidationBehavior<,>` is registered **scoped**, not singleton: `AddValidatorsFromAssembly` registers
validators scoped, and a singleton behavior cannot resolve them - the container throws on the first request
that has one. Keep it scoped in all three services.

**One directory per source adapter.** A service that reads an external facility's data puts each
implementation in its own folder under `Infrastructure/DataSource/<Facility>/`, with types prefixed by the
facility name - `DataSource/Mmci/MmciSequencingDataSource.cs`, `MmciSampleSheetReader.cs`, `MmciSourceValues.cs`.
The port and its DTOs stay in `Application/Abstractions/DataSource/`. All of a facility's quirks (text
encoding, decimal commas, folder-layout rules, id mapping) live in its folder and nowhere else - that
boundary is what keeps the domain biobank-agnostic. The one deliberate exception is a value the API computes
from what a source reads: a library's id from its name and window, an analysis's file roles from its file
names. Those rules sit in the aggregate's `Create`, so an extraction file states only what the source holds
(#159). Parsers take **string content, not a path**, so they
unit-test without touching disk; only the top-level source and the folder reader do I/O.

**Ports are interfaces** in `<Service>.Application/Abstractions`, implemented in `<Service>.Infrastructure`.
To add an external dependency: define the interface in `Abstractions/`, implement it in `Infrastructure/`,
register it in that service's `DependencyInjection.cs`. Both API services group their ports into subfolders -
`Abstractions/Export/` or `Abstractions/DataSource/` (source port + parse DTOs) and
`Abstractions/Repositories/`; keep new ports grouped likewise.

**One aggregate root = one repository, named after the root** - never after the service:

| Kind | Name | Returns |
|------|------|---------|
| Port (`Application/Abstractions/Repositories`) | `I<Root>Repository` | aggregates |
| EF implementation (`Infrastructure/Persistence`) | `Sql<Root>Repository` | aggregates |
| Test fake | `Fake<Root>Repository` | aggregates |
| Read-model port for cross-aggregate projections | `I<Thing>Reader` - **never** `Repository` | flat DTOs |

So biobank has `IPatientRepository`; sequencing has `ISequencingRunRepository`, `ILibraryRepository` and
`IPredictiveMappingRepository` (write-only: save and delete), plus `ISequencingReader` and `ISequencingStatsReader`. The `Reader` suffix is load-bearing: a repository hands
back aggregates through the mappers, a reader projects in SQL and never round-trips the domain. Keep the two
in separate interfaces.

**Run logs are the one exception.** `sync_run` and `unmapped_value` (uploader) and `ingest_run` (both APIs)
record what a run did, not a domain concept, so there is no aggregate behind them. Their port -
`ISyncRunRepository`, `IUnmappedValueRepository`, `IIngestRunRepository` - writes the rows (`StartAsync` as
the run begins, `FinishAsync`/`FailAsync` as it ends; `ReplaceAsync`/`MergeAsync` for the unmapped list) and
reads back a flat record (`SyncRun`, `UnmappedListEntry`, `IngestRun`) for `GET /admin/...`, and keeps the
`Repository` name.

```csharp
public interface IPatientRepository
{
    Task<IReadOnlyList<PatientAggregate>> ListPatientsAsync(CancellationToken ct);
    Task<IReadOnlyList<ExportParseError>> SavePatientsAsync(IReadOnlyList<PatientAggregate> patients, CancellationToken ct);
}
```

**Saves are idempotent delete-then-insert** keyed on the aggregate's natural id, with the failure of one
record reported rather than aborting the run (`Save*Async` returns the per-record errors). Each sequencing ingest
replaces everything instead: the handler deletes all three roots' rows, then saves them. `SqlPatientRepository`
and the three sequencing repositories (through `Persistence/IsolatedSave`) save in batches, then retry a failed
batch one record at a time to isolate the offender.

**Aggregate roots reference each other by id, never by foreign key.** `run_sample.LibraryId` and
`run_sample.PseudonymizedPredictiveNumber` are indexed but unconstrained, so a run-sample can be saved before
its library or mapping entry exists, or without one - a real FK would make ingest order load-bearing. Inside
one aggregate the keys are real foreign keys (`run_sample.RunId` -> `sequencing_run`, cascading).

**Never flatten a value object into its owner's row.** A 0..1 value object gets its **own table keyed on the
owner's primary key** - `analysis` and `quality_metrics`, each keyed on its run-sample's `(RunId,
PseudonymizedPredictiveNumber)`. Sharing
the owner's key is what enforces one-to-one, and it makes absence an absent row rather than a nullable column
group that needs a marker to distinguish "not recorded" from "recorded, every field unknown". An **ordered**
child collection gets rows with an explicit `Position` column (biobank_api's `extraction_undecided_column`),
never a JSON blob - order that lives in a serialized string is order a query cannot restore. JSON columns are
reserved for **scalar** lists (`patient.AccessionNumbers`, `library.Genes`, `analysis.FileNames` and `analysis.FileRoles`), stored via a `ValueConverter` + `ValueComparer` pair. The one
structured exceptions are a run log's error list (`ingest_run.Errors`): written once at the end of an ingest and
only ever read back whole, so it is a plain text column the repository serializes, not a child table - and an
unmapped value's context (`unmapped_value.Context`), serialized the same way because it is part of the row's
key and only read back whole. The one flattened value object is the unmapped list's hints
(`unmapped_value.Label`, a `TermHints`): hints with nothing set are the same as no hints, so there is no
absence to tell apart.

**Mapping is hand-written.** DTO -> catalogue payload or domain (uploader `Mapping/`) and domain <-> EF entity
(`PatientMapper`, `SyncStateMapper`) are plain static/instance classes with explicit `new T { ... }` field
copies. There is no source generator, so a dropped or mis-sourced field is **not** a compile error: keep the
public mapper signatures stable and cover every field with a round-trip / record-equality test (see the
`*MapperTests` / `*FieldParityTests`). Reconstitute aggregates through their internal constructor; don't
re-run `Create` validation on data already persisted.

**Repositories never map.** Every translation between an EF entity and a domain or Application type - an
aggregate, or a run log's flat record - lives in an `internal static class <Thing>Mapper` in
`*.Infrastructure/Mapping/` (`PatientMapper`, biobank_api's `IngestRunMapper`). A repository only queries,
tracks and saves, and calls the mapper; it builds no `new IngestRun(...)` and copies no field onto an
entity. A row the repository updates in place gets a mapper method that writes onto it
(`IngestRunMapper.ApplyResult`). Still mapping inline, to be moved: sequencing_api's
`SqlIngestRunRepository` and the uploader's `SyncRunRepository` and `SqlUnmappedValueRepository`.

**API endpoints are Minimal API.** An endpoint only builds a Command/Query, calls `ISender`, and maps the
`ErrorOr` to HTTP via `ErrorResults`. Work that must outlive the request - a catalogue sync, an ingest - goes
to the host's singleton runner instead (`Scheduling/SyncRunner`, `Scheduling/IngestionRunner`): the runner
sends the command in its own scope, shared with the Quartz job so the two never overlap, and the endpoint
answers `202` when it starts a run, `409` when one is already running. No business logic in endpoints; JSON is snake_case (matches the
consumers), enum values included - write them with
`JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString())` so `BamIndex` reads as `bam_index`.

**Every endpoint owns a response record and a mapper - with one documented exception, the target schema (below).** The rule is three parts:

1. **The response record lives in the endpoint file that serves it** - `Endpoints/PatientEndpoints.cs` holds
   `PatientEndpoints` *and* `PatientResponse`/`SampleResponse`/`SpecimenResponse`; `SummaryEndpoints.cs`
   holds `SummaryResponse`. There is no `Contracts/` folder. This is the one place the one-type-per-file
   rule is deliberately relaxed, so a route and its wire shape change together.
2. **A hand-written `internal static class <Thing>ResponseMapper` in `Web/Mapping/`** projects the
   domain/application type onto it - `PatientResponseMapper`, `SequencingResponseMapper`,
   `SummaryResponseMapper`, `IngestStatusResponseMapper` (both APIs), biobank_api's `ExtractionGapsResponseMapper`, and the uploader host's
   `SyncStatusResponseMapper`. Plain static `ToResponse` overloads, public entry
   point plus private ones per child type.
   **The one exception is `GET /admin/extraction/schema`**, which serves the embedded target schema, a Frictionless
   Table Schema v2 file, byte for byte (`Results.Text`, `application/json`). It is a standard document, not a
   projection of a domain type: a response record re-serialized in snake_case would rename the standard's
   own keys (`primaryKey`, `foreignKeys`, `itemType`) and stop it being a valid Table Schema.
3. **Never serialize a Domain or Application type onto the wire.** Not an aggregate, not a `*CommandResult`,
   not a port DTO - even when the response would be a field-for-field copy. `/summary` and `/admin/ingest`
   both did this once and both were fixed: the duplication is the price of being able to change an internal
   type without changing the public API, and of seeing the wire contract in one place when reading the route.

Because the copies are hand-written, **every mapper needs a test that pins each field** with distinct
values, so a dropped or transposed field fails (see `SummaryResponseMapperTests` - eight consecutive `int`s
would otherwise transpose silently).

**A source API serves its own domain, not its consumer's vocabulary.** biobank_api and sequencing_api both
return their own model in snake_case and the uploader maps to the FAIR shape on its side. Do not shape a
source endpoint after `Uploader.Application/Dtos`.

**Uploader change detection hashes the row the catalogue receives.** The sync handler builds the patient, sample
and sequencing rows once per run straight from the source responses (`CataloguePatientMapper`,
`CatalogueSampleMapper`, `CatalogueSequencingMapper`), and hashes each (`PayloadFingerprint`, SHA-256 over
canonical JSON via `Fingerprint.Of(...)`); the upsert sends the same objects that were hashed.
`FingerprintSyncPlanner` only compares fingerprints to decide CREATE/UPDATE/SKIP/DELETE. Hashing the row rather
than the aggregate is what re-sends a mapping fix or a config change. Reuse `Fingerprint.Of` - don't hand-roll
hashing. (WSI and imaging studies have no row yet and still hash their aggregate.)

## What this codebase deliberately does NOT use

- **No Moq / NSubstitute / FluentAssertions.** Tests use hand-written fakes and plain `Assert` (see the
  `testing` skill).

## Validation loop

After any change, run from the repo root and fix until clean (these mirror CI):

```bash
dotnet format DataCatalogueUpload.slnx --verify-no-changes   # drop the flag to auto-fix
dotnet build DataCatalogueUpload.slnx -c Release             # warnings are errors
dotnet test DataCatalogueUpload.slnx
```

Do not loosen analyzer/format settings to silence errors - fix the code. See `AGENTS.md` for the full
convention list and `DEVELOPMENT.md` for EF Core migration commands.
