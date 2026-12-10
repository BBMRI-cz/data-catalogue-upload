---
name: testing
description: Test conventions for the data-catalogue-upload .NET solution. Use when writing, running, or fixing tests in the test projects under tests/ (unit + integration per service, plus the shared extraction engine's unit tests) - unit-testing domain aggregates/factories, the FingerprintSyncPlanner, the uploader's source mappers and the sync handler with hand-written fakes; integration-testing EF Core repositories against in-memory SQLite (the SqliteDatabase helper), source contracts against a recorded response, and all three hosts with WebApplicationFactory<Program> - including the background POST /admin/sync and /admin/ingest triggers (held sources, polling GET, a SQLite file per host). xUnit, plain Assert, no mocking libraries.
---

# Testing (data-catalogue-upload)

Tests live under `tests/`, two projects per service - **unit** and **integration** - plus one for the shared
extraction engine:

```
tests/
├── BiobankApi.UnitTests             DomainModelsTests (aggregates/factories), BiobankExtractionSchemaTests (the embedded target schema loads; a broken one throws)
├── BiobankApi.IntegrationTests      ApiTests, AdminEndpointTests, ExtractionSchemaEndpointTests, ExtractionSchemaPinTests, ExtractionPatientSourceTests (MMCI's extraction file through the engine-backed source over the recorded exports and inline ones: every patient's header, samples and specimens, value cleaning, birth-month spellings, malformed and refused records; a patient's weekly exports folded under accumulate, a repeated patient id refused under once, and the consent rule under both; the extraction report it carries), ExportSourceSelectionTests (the host registers the engine-backed source; no BIOBANK_EXTRACTION_FILE fails startup; ingests through the host), ExtractionGapsEndpointTests (an engine ingest, then the gap list and the hash; 404 before one), ScheduledIngestTests, IngestRunRepositoryTests, IngestRunMapperTests (the run log's rows: each gap at its position, read back in position order), IngestStatusResponseMapperTests, ExtractionGapsResponseMapperTests, RepositoryTests, MapperTests, MigrationTests
├── SequencingApi.UnitTests          DomainModelsTests, NormalizationTests (aggregates/factories; an analysis's file roles computed from its file names), Mmci*Tests (pure source parsers), SequencingExtractionSchemaTests (the embedded target schema loads; a broken one throws)
├── SequencingApi.IntegrationTests   ApiTests, SequencingEndpointTests (a held corpus saved through the real repositories, read back over GET /sequencing and /summary), SummaryEndpointTests (an empty database, an undated run), MapperTests (every stored field, the unserved ones included), IsolatedSaveTests (a bad record isolated, cancellation propagated), AdminEndpointTests, ExtractionSchemaEndpointTests, ExtractionSchemaPinTests (sequencing-api pinned to the EF Core model, the four computed columns named), ScheduledIngestTests, IngestRunRepositoryTests, IngestStatusResponseMapperTests, SummaryResponseMapperTests, MmciSequencingDataSourceTests, IngestEndToEndTests, MigrationTests
├── Uploader.UnitTests               FingerprintSyncPlannerTests, FingerprintTests, CataloguePatientMapperTests, CatalogueSampleMapperTests, CatalogueSequencingMapperTests, UploaderMapperTests, UploaderMapperFieldParityTests, BiobankMappingTests, SequencingMappingTests, RunCatalogueSyncHandlerTests, TermResolutionTests (the lookup order at the handler: live term, mapping file, code rules, unmapped; an unloadable file stops the run; the file recorded), UnmappedListTests, CodeRulesTests
├── Uploader.IntegrationTests        Emx2CatalogueGatewayTests, SyncStateRepositoryTests, SyncStateMappersTests, SyncRunRepositoryTests, UnmappedValueRepositoryTests, MigrationTests, AdminSyncEndpointTests, MappingFileCheckTests (one test per load check, file text in and the loaded file or every problem out; the JSON Schema pinned to `OntologyFields.LookedUp`), MappingFileOnDiskTests, MmciMappingFileTests (the repository's `mapping-files/mmci.json`, linked into the test output: it loads, its `$schema` is the embedded schema, and every answer of the code book, the single-value rules and the production values of 2026-12-10, kept permanently), MappingFileHostTests (no `UPLOADER_MAPPING_FILE` fails startup; `mapping_file_hash`/`mapping_file_source` over `GET /admin/sync`), AdminOntologyEndpointTests, ScheduledSyncTests, SyncStatusResponseMapperTests, UnmappedValuesResponseMapperTests, BiobankFetchTests, BiobankContractParityTests, SequencingFetchTests, SequencingContractParityTests
└── ExtractionEngine.UnitTests       TargetSchemaTests (the target schema parser: every type, key and load error, from inline JSON), ExtractorTests (the entry point over inline extraction files and XML files in a throwaway DataDirectory: decoding, selection, record errors, run-stopping errors), ChildTableTests (nested child tables at the entry point: read under their parent, parent keys filled, a child's failure fails its top-level record), ByKeyJoinTests (by-key children at the entry point: read from their own files and attached under the parent their foreign key matches, in file order; one with no parent is its own record error; the joins refused at load), RepeatsTests (repeats at the entry point: once refuses a key read twice with one error and none of its copies, accumulate returns every copy, the result says which), ExtractionFileCheckTests (the entry point's load checks, each against its own small target schema: format_version, the JSON Schema's shape and the format's former names, source, decision, repeats and join, repeats only on a top-level table, and join on every child table and no other; the target schema's version, tables and columns, required columns, parent keys and null values that fit), GapListTests (the gap list the entry point returns: undecided, found_nothing, no value ever in it), ExtractionFileOnDiskTests (the file port's stand-in), EngineSurfaceTests (only the entry point, its inputs and results, the file port and the target schema are public), EngineDependencyTests (ErrorOr and JsonSchema.Net are its only dependencies)
```

Framework is **xUnit** (`[Fact]` / `[Theory]`) with plain `Assert.*`. **No FluentAssertions, no Moq /
NSubstitute** - assertions are explicit and ports are faked by hand.

- **UnitTests** reference `*.Application` + `*.Domain` (and `*.Infrastructure`: for the two source APIs so the
  internal `BiobankExtractionSchema` and `SequencingExtractionSchema` can be loaded from inline JSON, for the
  uploader so the handler's tests resolve through the real `MappingFileParser` over `mapping-files/mmci.json`,
  embedded as a resource): still pure, no I/O.
  **The one exception is `ExtractionEngine.UnitTests`**, the engine's only test project: its entry point,
  `Extractor.Extract`, takes a data directory, so `ExtractorTests`, `ChildTableTests`, `ByKeyJoinTests`,
  `ExtractionFileCheckTests`, `GapListTests` and `RepeatsTests` (and `ExtractionFileOnDiskTests`, for the file port) write
  their XML and extraction files to a throwaway `DataDirectory` - the seam #131 names for the engine.
  Everything else in it stays pure.
- **IntegrationTests** reference `*.Infrastructure` (+ `*.Web` for the API): they touch a real EF Core engine
  (in-memory SQLite), read real export files from disk (`ExtractionPatientSourceTests` over `TestData/Exports`
  and the throwaway `ExportDirectory`), or spin up the web host. A host built for a test needs
  `BIOBANK_EXTRACTION_FILE` (`BiobankWebApplicationFactory` sets MMCI's when it fakes the source), because
  biobank_api refuses to start without one.

## Running

```bash
dotnet test DataCatalogueUpload.slnx                                  # everything
dotnet test tests/Uploader.UnitTests/Uploader.UnitTests.csproj        # one project
dotnet test --filter "FullyQualifiedName~FingerprintSyncPlannerTests" # one class
dotnet test --filter "FullyQualifiedName~SkipsUnchangedPatient"       # one test
dotnet test -l "console;verbosity=detailed"                           # full assert/log output
```

## Unit tests

**Domain factories / invariants.** A factory returns `ErrorOr<T>`; assert success or the specific validation
error:

```csharp
[Fact]
public void Create_RejectsBirthYearOutOfRange()
{
    var result = PatientAggregate.Create("P1", birthYear: 1800);

    Assert.True(result.IsError);
    Assert.Equal(ErrorType.Validation, result.Errors[0].Type);
}
```

**The planner.** `FingerprintSyncPlannerTests` drives `FingerprintSyncPlanner.Plan(data, existing)` and
asserts the `SyncOp` per entity: no prior -> CREATE, unchanged fingerprint -> SKIP, changed -> UPDATE,
soft-deleted prior -> CREATE, prior-but-now-absent -> DELETE, prior without a catalogue id -> CREATE,
failed prior -> UPDATE, and an ineligible patient never published -> no operations at all. A prior that
means "already uploaded" needs `Status = Synced` **and** a `CatalogueRemoteId`. Build the prior state and assert the returned
operations.

**Reading exports.** `ExtractionPatientSourceTests` (integration) runs `ExtractionPatientSource` - the extraction
engine with MMCI's `extraction-files/mmci.json`, linked into the test output - over the dummy `*.xml` files in
`TestData/Exports` (copied to the test output) and over exports written inline into a throwaway
`ExportDirectory`, and asserts the mapped `PatientAggregate`s field by field: each recorded export's patient,
value cleaning, birth-month spellings, invalid/malformed files reported as `ExportParseError`s against the
file, and a missing or empty directory or a bad extraction file as an error. The fold cases (a patient's
samples surviving later files, newer listings replacing older rows, newest consent winning) write one
patient's successive weekly files the same way. The expected values are the ones the deleted XML reader
gave, as the parity run over MMCI's archive (#139) confirmed - pin them directly, never against another
reader.

**FluentValidation validators.** When a request gains an `AbstractValidator<TRequest>`, unit-test it directly -
`new TRequestValidator().Validate(request)` then assert `result.IsValid` / inspect `result.Errors` with plain
`Assert` (no FluentValidation test helpers). `GetSequencingQueryValidatorTests` is the pattern; the behaviour
it guards (a malformed request must be a 400, not an empty 200) is also asserted end-to-end in
`SequencingEndpointTests`.

## Faking the ports (uploader)

The application depends on interfaces (`ISourceDataGateway`, `ICatalogueGateway`, `ISyncStateRepository`,
`ISyncRunRepository`, `IUnmappedValueRepository`, `IMappingFileProvider`), so tests use the hand-written fakes in `tests/Uploader.UnitTests/Fakes.cs` - no mocking
framework:

- `FakeSourceDataGateway(IReadOnlyList<PatientDto>)` - returns canned source data.
- `FakeCatalogueGateway` - records `Upserts`/`Deletes`; add an entity type to `FailUpsertTypes` to make that
  upsert return an `Error.Failure` (this is how `RunCatalogueSyncHandlerTests` exercises the `Failed` path
  and the `SyncStatus.Failed` + `LastError` recording). It answers the run's term-list read with `Terms`
  (default `LiveTerms.Lists()`), records each read in `TermListReads`, and fails it with `TermListsError`.
- `FakeMappingFileProvider` - hands the run a `MappingFile` (default `MappingFiles.Today`: the repository's
  `mapping-files/mmci.json`, embedded in the test assembly and loaded by the real `MappingFileParser`, so a
  test expecting one of today's answers fails when the file stops giving it); set `File` between runs to
  change it, or `LoadErrors` to make it fail to load. `MappingFiles` builds others through the same parser:
  `Empty`, `Of(...)` (only the given entries), `TodayWith(...)` (the repository's file plus entries, as a pull
  request would add them) and the entry helpers `Term`, `NoTerm`, `MaterialTerm`, `MaterialNoTerm`.
- `RecordingLogger<T>` - keeps what was logged, for asserting what a run reports (`Warnings`) and how often.
- `InMemorySyncStateRepository` - dictionaries of `*SyncState` keyed by id; implements the subtree load and
  the soft-delete/mark-missing behaviour.
- `FakeSyncRunRepository` - records the id the run started under (`Started`), the mapping file it recorded
  as it loaded (`MappingFile`), and captures the finished `RunCatalogueSyncCommandResult` (`Finished`), so a
  test can assert a run was recorded before any work and what `Failure` it ended with.
- `FakeUnmappedValueRepository` - records each write to the unmapped list in `Writes`: whether it replaced or
  merged, and the misses with their row counts. What replacing and merging do to the stored list is the
  real repository's job, tested on SQLite.

Inject these where the composition root would inject the real adapters; a class that implements the interface
is all that's needed.

**The term resolver is never faked.** `LiveTerms` (one per test project) builds a real `TermResolver` from small
hand-written term lists holding every term a test expects to see published, over `MappingFiles.Today` in the
unit tests - the repository's own file, through the real parser, in the integration tests - unless the test
passes its own mapping file. Keep a list honest: a term a test asserts is *left out* must still be in the
list if the leaving-out is meant to come from the mapper (that is why `C99.9` is there), or the test passes
because the term is missing rather than because the mapper is right.

## Integration tests: EF Core repositories

Repositories are tested against a **real engine**, not a mocked `DbContext`. Use the `SqliteDatabase` helper
(one per service's IntegrationTests) - an in-memory SQLite connection held open for the test, with
`EnsureCreated()` building the schema and foreign keys enabled:

```csharp
using var db = new SqliteDatabase();
await new SqlPatientRepository(db.NewContext()).SavePatientsAsync([PatientAggregate.Create("P1").Value], default);
var loaded = await new SqlPatientRepository(db.NewContext()).ListPatientsAsync(default);
Assert.Equal("P1", Assert.Single(loaded).Id.Value);
```

Call `NewContext()` again for the read to prove the round-trip went through the DB, not an in-memory tracked
graph. The uploader's helper also has `NewMigratedContext()`, which builds the schema by applying the
migrations instead: `MigrationTests` uses it to prove a migration creates what the repositories write, and
`NewContextMigratedTo("<Migration>")` to stop short of a later migration, put rows in with raw SQL in the
shape that migration finds them in, and prove what it does to them (`AddUnmappedValueLabel` empties
`unmapped_value`); it also checks `HasPendingModelChanges()` on an Npgsql context so a model change without its migration fails there
(biobank_api's and sequencing_api's `MigrationTests` make the same check). The schema only uses column types SQLite supports, so this stays representative of PostgreSQL - SQLite
also honours `CHECK` constraints and `ON DELETE CASCADE`, so both are worth asserting there. Keep pure mapping
logic (domain <-> EF entity) in `MapperTests` where it needs no engine - and pin there what SQLite cannot show:
SQLite returns rows in the order they went in, so restoring an ordered child collection by its `Position` is
proven only by a mapper test that feeds the rows out of order (`IngestRunMapperTests`).

**Repositories are per aggregate root** (`SqlPatientRepository`, `SqlSequencingRunRepository`,
`SqlLibraryRepository`, `SqlPredictiveMappingRepository`). biobank_api's gets its own round-trip test. Cover
the idempotent re-save as well as the happy path: these repositories delete-then-insert, and a broken cascade
only shows up as duplicate children on the *second* save. sequencing_api's are write-only - every read goes
through `ISequencingReader` or `ISequencingStatsReader` - so they are tested through the readers:
`SequencingEndpointTests` saves a held corpus through `POST /admin/ingest` and the real repositories, and reads
it back over HTTP; `MapperTests` pins the fields nothing serves, and `IsolatedSaveTests` the shared save loop.

**Source adapters get both.** The pure parsers (`MmciSourceValuesTests`, `MmciSampleSheetReaderTests`,
`MmciNextGeneStatsReaderTests`, `MmciPanelMatcherTests`, `MmciMappingTableReaderTests`,
`MmciLibrariesTableReaderTests`) are **unit** tests driven from inline strings, because those readers take
content rather than paths. `MmciSequencingDataSourceTests` is an **integration** test over the miniature
source tree committed at `tests/SequencingApi.IntegrationTests/TestData/` (copied to the test output by a
csproj `Content` glob, as BiobankApi's `TestData/Exports` is). That fixture deliberately encodes the
source's hazards - a run filed under two subtypes, a sample sequenced in three runs, a sample folder with
no reads, an orphan folder absent from the sample sheet, a sheet listing a sample twice, and two
libraries-table versions with differing columns - so read its `README.md` before changing it. Identifiers in it are
shortened because the real ones exceed Windows' 260-character path limit once copied under `bin/`.

`IngestEndToEndTests` runs the whole pipeline over that tree through `POST /admin/ingest` with the real
repositories on SQLite, and **ingests twice** to prove idempotency: these repositories delete-then-insert,
so a broken cascade only shows up as duplicated children on the second save. The `POST` only starts the
ingest, so it goes through `AdminIngest.IngestAndWaitAsync`, which polls `GET /admin/ingest` until nothing
is running and returns the run. The Quartz `IngestionJob` dispatches the identical command through the
same `IngestionRunner`; `ScheduledIngestTests` covers that entry point.

`SqliteWebHost.Configure(root, databasePath, runsPath?, source?)` is the shared wiring behind both that and
`SequencingEndpointTests`: the real host over the `TestData` tree with the Postgres `DbContext` swapped for
SQLite and the real repositories kept. The caller owns the root `WebApplicationFactory` and the database
file (a `TempSqliteFile`, deleted on dispose); pass `source` to replace the run tree with a fake. The
read-side tests ingest **once** via an `IngestedSequencingHost` class fixture, since ingestion is idempotent
and they only read afterwards. Assert HTTP status codes there, not just bodies: `200` + empty vs `404` vs `400` is
the actual contract with the uploader's gateway.

`SequencingApi.IntegrationTests` shares one fixture, `SequencingFixtures.Corpus()`, which
`HeldSequencingDataSource` hands the ingest in place of the run tree. Its aggregates set **every** optional
field to a distinct non-default value on purpose: mappers and reader projections are hand-written, so a
dropped field is only caught if the fixture would notice it going missing - and the endpoint tests assert the
served values field by field.

Cross-aggregate read models are `*Reader`s, not repositories, and are tested against the database too - their
counters are computed in SQL on every call, so a test is the only thing between a mis-written query and a
wrong number (`SequencingEndpointTests` checks the whole `/summary` record against the held corpus, and
`SummaryEndpointTests` the cases it cannot show). Always include the empty-database case.

## Integration tests: the admin triggers and the background run

All three hosts start their work - the uploader's sync, each API's ingest - in the background, through a
singleton runner (`SyncRunner`, `IngestionRunner`) shared by `POST /admin/...` and the Quartz job. Each
service tests that the same way:

- **A host over a SQLite *file*, not `:memory:`** - `UploaderWebApplicationFactory`,
  `BiobankWebApplicationFactory`, sequencing's `SqliteWebHost` + `TempSqliteFile`. The run writes on a
  background thread while the test polls `GET`, and one shared in-memory `SqliteConnection` cannot serve two
  threads at once; a file gives each scope its own connection. Each deletes its file on dispose
  (`SqliteConnection.ClearAllPools()` first, or Windows keeps it locked).
- **A source a test can hold open** - `HeldSourceDataGateway`, `HeldPatientExportSource`,
  `HeldSequencingDataSource`. Construct it `held: true`, await its `Fetching`/`Parsing`/`Reading` task (by
  then the run is recorded as started), assert `running: true` and the `409` on a second `POST`, then
  `Release()` it. Count its calls (`Fetches`/`Parses`/`Reads`) to prove a refused or skipped trigger ran
  nothing.
- **Poll, never sleep** - `AdminSync.WaitUntilIdleAsync` / `AdminIngest.IngestAndWaitAsync` poll `GET` every
  50 ms with a 30 s cap.
- **The scheduled entry point** (`ScheduledSyncTests`, `ScheduledIngestTests`) resolves the runner from the
  test host and calls `RunIfIdleAsync` directly: it must run to the end when idle and return at once while a
  manual run holds the lock. The Quartz cron itself is not tested; `DisableScheduler=true` keeps Quartz off.
- **The run tables** (`SyncRunRepositoryTests`, `UnmappedValueRepositoryTests`, `IngestRunRepositoryTests`)
  use a `SettableClock` so start and finish - or a value's first and later sighting - get distinct known times. SQLite cannot `ORDER BY` a `DateTimeOffset`, so "latest" is picked in
  memory - always include the case where an older run finishes after a newer one started.

## Integration tests: the biobank API

`ApiTests` uses `WebApplicationFactory<Program>` and replaces the repository with a `FakePatientRepository`
via `ConfigureTestServices` (no live database):

```csharp
var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
    builder.ConfigureTestServices(services =>
    {
        services.RemoveAll<IPatientRepository>();
        services.AddScoped<IPatientRepository>(_ => new FakePatientRepository(patients));
    }));
var client = factory.CreateClient();
```

JSON is **snake_case** (`JsonNamingPolicy.SnakeCaseLower`) - match that when deserializing responses in tests.

## Integration tests: a source contract (uploader)

A mapper unit test starts from a DTO that is already built, so it cannot see the failure that matters most
here: a wire key no DTO property lands on, which turns a whole catalogue row or value object silently empty. **Each source gets
a pair of tests, one per half of that failure.** `BiobankFetchTests` and `SequencingFetchTests` start from a
recorded response body instead of a built DTO, drive it through the real `HttpSourceDataGateway` (internal,
reachable via `InternalsVisibleTo`) with a stub `HttpMessageHandler`, and assert what comes out: the patient and sample rows for the biobank, the
sequencing rows for sequencing.
`BiobankContractParityTests` and `SequencingContractParityTests` compare the served keys against the DTO
property names (converted with `JsonNamingPolicy.SnakeCaseLower.ConvertName`) **in both directions** via the
shared `ContractParity.AssertKeysMatch<T>`, so a rename fails as one missing key plus one orphaned property and
an added field fails as a key with nowhere to go. A nested response gets one fact per level (root, sample, run-sample,
library, analysis, quality).

Fixtures live in `tests/Uploader.IntegrationTests/TestData/` and are served by `RecordedResponse`, which owns
the stub factory as well as one accessor per fixture. They are **recorded, not hand-written**: run the source
service's own `WebApplicationFactory` over its committed `TestData` tree and dump the body. The one exception is
a value the uploader must read before its source serves it, which is edited in by hand and named on the fixture's
`RecordedResponse` accessor (the sequencing body's `v37` reference build); keep it when refreshing. Refresh from the
real API when a parity test fails - that is the moment to decide what a new field maps to. Two things these
deliberately do not do: reflect over the source service's response records (that would couple the two services'
assemblies) and put `[JsonUnmappedMemberHandling(Disallow)]` on the DTOs (type-level, so production would throw
the first time the source adds a field, when it should log and carry on).

Reading keys off any element is safe because the source APIs leave `DefaultIgnoreCondition` at `Never` - an
unset field is written as an explicit null rather than omitted.

## CI

CI runs `dotnet test DataCatalogueUpload.slnx --configuration Release` on every push/PR to `master` (every
test project in the solution). Keep tests green before pushing - see the `github-workflow` skill.
