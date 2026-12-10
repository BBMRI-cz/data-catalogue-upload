using ErrorOr;
using Uploader.Application.Abstractions;
using Uploader.Application.Dtos;
using Uploader.Application.Features.Sync;
using Uploader.Application.Mapping;
using Uploader.Domain.Services;
using Xunit;

namespace Uploader.UnitTests;

/// <summary>
/// Ontology terms resolved through the run, at the handler: the source's raw values and a mapping file
/// in, payloads and the run's reports out. The resolver is always the real one, over the small term
/// lists of <see cref="LiveTerms"/>; a test that needs the mapping file to say something in particular
/// builds one with <see cref="MappingFiles"/>, and every other test runs <see cref="MappingFiles.Today"/>.
/// </summary>
public sealed class TermResolutionTests
{
    private static RunCatalogueSyncCommandHandler CreateHandler(
        FakeSourceDataGateway source,
        FakeCatalogueGateway catalogue,
        IMappingFileProvider? mapping = null,
        InMemorySyncStateRepository? state = null,
        FakeSyncRunRepository? runs = null,
        RecordingLogger<RunCatalogueSyncCommandHandler>? logger = null) =>
        new(
            source,
            catalogue,
            mapping ?? new FakeMappingFileProvider(),
            state ?? new InMemorySyncStateRepository(),
            runs ?? new FakeSyncRunRepository(),
            new FakeUnmappedValueRepository(),
            new FingerprintSyncPlanner(),
            new FakePseudonymMap(),
            new CatalogueStudy("study_1", "Test Study"),
            TimeProvider.System,
            logger ?? new RecordingLogger<RunCatalogueSyncCommandHandler>());

    private static FakeMappingFileProvider Mapping(params MappingFiles.Entry[] entries) => new(MappingFiles.Of(entries));

    private static PatientDto Patient(
        string id,
        string? sex = null,
        string? diagnosis = null,
        bool consent = true,
        SampleDto? sample = null) =>
        new()
        {
            PatientId = id,
            Consent = consent,
            Sex = sex,
            Samples =
            [
                (sample ?? new SampleDto { Type = "tissue" }) with { SampleId = $"S-{id}", Diagnosis = diagnosis },
            ],
        };

    private static async Task<ErrorOr<RunCatalogueSyncCommandResult>> Run(
        RunCatalogueSyncCommandHandler handler) =>
        await handler.Handle(new RunCatalogueSyncCommand(), CancellationToken.None);

    [Fact]
    public async Task TheTermListsAreReadOnceAfterTheStudyAndBeforeAnyPatient()
    {
        var catalogue = new FakeCatalogueGateway();

        await Run(CreateHandler(new FakeSourceDataGateway([Patient("P1"), Patient("P2")]), catalogue));

        var read = Assert.Single(catalogue.TermListReads);
        Assert.Equal(["study:study_1"], read.UpsertsSoFar);

        // Every ontology field the uploader fills, so none of them is resolved against a guess.
        Assert.Equal(18, read.Fields.Distinct().Count());
    }

    /// <summary>
    /// A save replaces the whole row, so a run resolving against a list it could not read would erase
    /// every published term of that field. It stops before the first patient instead, and says why.
    /// </summary>
    [Fact]
    public async Task TermListsThatCannotBeReadEndTheRunBeforeAnyPatient()
    {
        var catalogue = new FakeCatalogueGateway
        {
            TermListsError = Error.Failure(
                "Catalogue.NotAnOntologyColumn", "Personal.genderAtBirth is a STRING column, not an ontology."),
        };
        var runs = new FakeSyncRunRepository();
        var state = new InMemorySyncStateRepository();

        var result = await Run(CreateHandler(
            new FakeSourceDataGateway([Patient("P1")]), catalogue, state: state, runs: runs));

        Assert.True(result.IsError);
        Assert.Equal(runs.Finished!.RunId, runs.Started);
        Assert.Equal(
            "Cannot read the catalogue's term lists: Personal.genderAtBirth is a STRING column, not an ontology.",
            runs.Finished.Failure);
        Assert.Equal(["study:study_1"], catalogue.Upserts);
        Assert.Empty(state.Patients);
    }

    /// <summary>
    /// A file that cannot be loaded would leave every value it answers out of the rows, and a save
    /// replaces the whole row - so the run stops before its first patient, with every reason the file
    /// gave, so a broken file is fixed in one go. It never loaded, so the run names no mapping file.
    /// </summary>
    [Fact]
    public async Task AMappingFileThatCannotBeLoadedEndsTheRunBeforeAnyPatientWithEveryReason()
    {
        var catalogue = new FakeCatalogueGateway();
        var runs = new FakeSyncRunRepository();
        var state = new InMemorySyncStateRepository();
        var mapping = new FakeMappingFileProvider
        {
            LoadErrors =
            [
                Error.Validation(description: "source does not fit the mapping file's JSON Schema: 'MMCI' does not match ^[a-z0-9]+(-[a-z0-9]+)*$"),
                Error.Validation(description: "fields.Personal.genderAtBirth[1].values[0]: 'female' is already listed under Personal.genderAtBirth, at fields.Personal.genderAtBirth[0].values[0]"),
            ],
        };

        var result = await Run(CreateHandler(
            new FakeSourceDataGateway([Patient("P1")]), catalogue, mapping, state, runs));

        Assert.True(result.IsError);
        Assert.Equal(
            "Cannot load the mapping file: source does not fit the mapping file's JSON Schema: 'MMCI' does not match ^[a-z0-9]+(-[a-z0-9]+)*$; "
            + "fields.Personal.genderAtBirth[1].values[0]: 'female' is already listed under Personal.genderAtBirth, at fields.Personal.genderAtBirth[0].values[0]",
            runs.Finished!.Failure);
        Assert.Null(runs.MappingFile);
        Assert.Equal(["study:study_1"], catalogue.Upserts);
        Assert.Empty(state.Patients);
    }

    /// <summary>
    /// The run says which mappings it published with - the file's source and the sha256 of its bytes -
    /// recorded as the file loads, before the run finishes, so a run cut short says it too.
    /// </summary>
    [Fact]
    public async Task TheRunRecordsTheMappingFileItLoaded()
    {
        var runs = new FakeSyncRunRepository();
        var file = new MappingFile("mmci", "5e1f", []);

        await Run(CreateHandler(
            new FakeSourceDataGateway([Patient("P1")]), new FakeCatalogueGateway(), new FakeMappingFileProvider(file), runs: runs));

        Assert.Equal(new MappingFileIdentity("mmci", "5e1f"), runs.MappingFile);
    }

    [Fact]
    public async Task ThePatientsRawValuesReachThePayloadAsTerms()
    {
        var catalogue = new FakeCatalogueGateway();

        await Run(CreateHandler(
            new FakeSourceDataGateway([Patient("P1", sex: "female", diagnosis: "C504") with { Biobank = "MOU" }]),
            catalogue));

        var payload = Assert.Single(catalogue.PatientPayloads);
        Assert.Equal("assigned female at birth", payload.Personal!.GenderAtBirth);
        Assert.Equal("Masaryk Memorial Cancer Institute", payload.Personal.PrimaryAffiliatedInstitute);
        Assert.Equal(["C50.4"], payload.Clinical!.Diagnosis);
    }

    /// <summary>
    /// The first step of the lookup order: a value that is already a live term is used as it is, so an
    /// entry for it - however it got there - is never consulted.
    /// </summary>
    [Fact]
    public async Task AValueThatIsAlreadyALiveTermIsUsedAheadOfAnyEntry()
    {
        var catalogue = new FakeCatalogueGateway();
        var mapping = Mapping(
            MappingFiles.Term(OntologyFields.GenderAtBirth, "assigned male at birth", "assigned female at birth"));

        await Run(CreateHandler(
            new FakeSourceDataGateway([Patient("P1", sex: "assigned female at birth")]), catalogue, mapping));

        Assert.Equal("assigned female at birth", Assert.Single(catalogue.PatientPayloads).Personal!.GenderAtBirth);
    }

    /// <summary>
    /// The two code rules need no entries: under an empty mapping file a diagnosis still gets its dot
    /// and a starred gene loses its star. An instrument serial is not a code rule's: which model it is
    /// has to be listed, so with no entry it names none.
    /// </summary>
    [Fact]
    public async Task TheCodeRulesResolveWithoutAnyEntry()
    {
        var catalogue = new FakeCatalogueGateway();
        var source = SequencedSource(
            diagnosis: "C504",
            runs: new RunSampleDto
            {
                RunId = "R1",
                InstrumentId = "NB552710",
                Library = new LibraryDto { Genes = ["BRCA1*"] },
            });

        await Run(CreateHandler(source, catalogue, new FakeMappingFileProvider(MappingFiles.Empty)));

        Assert.Equal(["C50.4"], Assert.Single(catalogue.PatientPayloads).Clinical!.Diagnosis);
        var preparation = Assert.Single(Assert.Single(catalogue.SequencingPayloads).SamplePreparations);
        Assert.Equal(["BRCA1"], preparation.FullySequencedGenes);
        Assert.Null(preparation.Sequencing!.SequencingInstrumentModel);
    }

    /// <summary>The mapping file is asked before the code rules, so an entry overrides a rule for one value.</summary>
    [Fact]
    public async Task AFileEntryOverridesACodeRule()
    {
        var catalogue = new FakeCatalogueGateway();
        var mapping = Mapping(MappingFiles.Term(OntologyFields.Diagnosis, "C50", "C504"));

        await Run(CreateHandler(
            new FakeSourceDataGateway([Patient("P1", diagnosis: "C504")]), catalogue, mapping));

        Assert.Equal(["C50"], Assert.Single(catalogue.PatientPayloads).Clinical!.Diagnosis);
    }

    [Fact]
    public async Task AMissIsLeftOutOfARowThatStillGoesOut()
    {
        var catalogue = new FakeCatalogueGateway();
        var logger = new RecordingLogger<RunCatalogueSyncCommandHandler>();

        var result = await Run(CreateHandler(
            new FakeSourceDataGateway([Patient("P1", sex: "x", diagnosis: "C504")]), catalogue, logger: logger));

        var payload = Assert.Single(catalogue.PatientPayloads);
        Assert.Null(payload.Personal!.GenderAtBirth);
        Assert.Equal(["C50.4"], payload.Clinical!.Diagnosis);
        Assert.Equal(0, result.Value.Failed);
        var warning = Assert.Single(logger.Warnings);
        Assert.Contains("Personal.genderAtBirth 'x'", warning, StringComparison.Ordinal);
        Assert.Contains("neither the mapping file nor a code rule has an answer for it", warning, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ANoTermAnswerLeavesTheFieldOutWithoutReportingIt()
    {
        var catalogue = new FakeCatalogueGateway();
        var logger = new RecordingLogger<RunCatalogueSyncCommandHandler>();
        var mapping = Mapping(MappingFiles.NoTerm(OntologyFields.GenderAtBirth, "x"));

        await Run(CreateHandler(new FakeSourceDataGateway([Patient("P1", sex: "x")]), catalogue, mapping, logger: logger));

        Assert.Null(Assert.Single(catalogue.PatientPayloads).Personal!.GenderAtBirth);
        Assert.Empty(logger.Warnings);
    }

    /// <summary>
    /// Only an exact live term may reach a payload, so an entry whose term the catalogue does not list -
    /// a typo, a term the ontology dropped - is reported like any other miss rather than sent, and the
    /// warning says the file answered, so the entry is what to fix.
    /// </summary>
    [Fact]
    public async Task AnEntryWhoseTermIsNotLiveIsAMiss()
    {
        var catalogue = new FakeCatalogueGateway();
        var logger = new RecordingLogger<RunCatalogueSyncCommandHandler>();
        var mapping = Mapping(MappingFiles.Term(OntologyFields.GenderAtBirth, "assigned x at birth", "x"));

        await Run(CreateHandler(new FakeSourceDataGateway([Patient("P1", sex: "x")]), catalogue, mapping, logger: logger));

        Assert.Null(Assert.Single(catalogue.PatientPayloads).Personal!.GenderAtBirth);
        var warning = Assert.Single(logger.Warnings);
        Assert.Contains("Personal.genderAtBirth 'x'", warning, StringComparison.Ordinal);
        Assert.Contains("the mapping file answers 'assigned x at birth', which is not a live term", warning, StringComparison.Ordinal);
    }

    /// <summary>
    /// A term a code rule computes is checked like any other, and the warning says a rule answered -
    /// so the fix is an entry that overrides it.
    /// </summary>
    [Fact]
    public async Task ACodeRuleTermThatIsNotLiveIsAMiss()
    {
        var catalogue = new FakeCatalogueGateway();
        var logger = new RecordingLogger<RunCatalogueSyncCommandHandler>();

        await Run(CreateHandler(new FakeSourceDataGateway([Patient("P1", diagnosis: "C505")]), catalogue, logger: logger));

        Assert.Empty(Assert.Single(catalogue.PatientPayloads).Clinical!.Diagnosis!);
        var warning = Assert.Single(logger.Warnings);
        Assert.Contains("Clinical.diagnosis 'C505'", warning, StringComparison.Ordinal);
        Assert.Contains("a code rule answers 'C50.5', which is not a live term", warning, StringComparison.Ordinal);
    }

    /// <summary>
    /// A value matches only as the entry spells it, case and all, so what an entry lists is what the
    /// source serves - as the unmapped list shows it. Surrounding whitespace on the served value is
    /// trimmed first.
    /// </summary>
    [Fact]
    public async Task AValueMatchesCaseSensitivelyAfterTrimming()
    {
        var catalogue = new FakeCatalogueGateway();
        var logger = new RecordingLogger<RunCatalogueSyncCommandHandler>();

        await Run(CreateHandler(
            new FakeSourceDataGateway(
            [
                Patient("P1", sex: "Female") with { Biobank = "MOU " },
            ]),
            catalogue,
            logger: logger));

        var personal = Assert.Single(catalogue.PatientPayloads).Personal!;
        Assert.Null(personal.GenderAtBirth);
        Assert.Equal("Masaryk Memorial Cancer Institute", personal.PrimaryAffiliatedInstitute);
        Assert.Single(logger.Warnings, warning => warning.Contains("Personal.genderAtBirth 'Female'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EachDistinctMissIsReportedOncePerRun()
    {
        var logger = new RecordingLogger<RunCatalogueSyncCommandHandler>();

        await Run(CreateHandler(
            new FakeSourceDataGateway(
            [
                Patient("P1", sex: "x", diagnosis: "C5091"),
                Patient("P2", sex: "x", diagnosis: "C5091"),
            ]),
            new FakeCatalogueGateway(),
            logger: logger));

        Assert.Equal(2, logger.Warnings.Count);
        Assert.Single(logger.Warnings, warning => warning.Contains("Personal.genderAtBirth 'x'", StringComparison.Ordinal));
        Assert.Single(logger.Warnings, warning => warning.Contains("Clinical.diagnosis 'C5091'", StringComparison.Ordinal));
    }

    /// <summary>A patient without consent never leaves the uploader, not even as an unmapped value.</summary>
    [Fact]
    public async Task AnIneligiblePatientsValuesAreNeverReported()
    {
        var logger = new RecordingLogger<RunCatalogueSyncCommandHandler>();

        await Run(CreateHandler(
            new FakeSourceDataGateway([Patient("P1", sex: "x", consent: false), Patient("P2", sex: "y")]),
            new FakeCatalogueGateway(),
            logger: logger));

        var warning = Assert.Single(logger.Warnings);
        Assert.Contains("'y'", warning, StringComparison.Ordinal);
    }

    /// <summary>
    /// Resolving before the fingerprint is what lets an entry merged into the file reach a published
    /// patient at the next sync: the row changes, so its fingerprint does, so the patient is sent
    /// again. The sample's row is untouched and stays skipped.
    /// </summary>
    [Fact]
    public async Task AnEntryAddedToTheFileUpdatesThePublishedPatientAtTheNextRun()
    {
        var source = new FakeSourceDataGateway([Patient("P1", sex: "x")]);
        var state = new InMemorySyncStateRepository();
        var mapping = new FakeMappingFileProvider();
        await Run(CreateHandler(source, new FakeCatalogueGateway(), mapping, state));

        mapping.File = MappingFiles.TodayWith(
            MappingFiles.Term(OntologyFields.GenderAtBirth, "assigned female at birth", "x"));
        var catalogue = new FakeCatalogueGateway();
        var result = await Run(CreateHandler(source, catalogue, mapping, state));

        Assert.Equal(1, result.Value.Uploaded);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal("assigned female at birth", Assert.Single(catalogue.PatientPayloads).Personal!.GenderAtBirth);
    }

    /// <summary>
    /// Nothing matches by wildcard: a material code no entry lists is a miss on every one of its four
    /// columns, so a new code is looked at before anything about it is published. The one warning per
    /// column says which sample type it came with - the same context it is looked up in. A code the
    /// biobank API has no label for has no hints, so the line names none.
    /// </summary>
    [Fact]
    public async Task AnUnknownMaterialCodeIsAMissOnAllFourColumnsReportedOnceEachWithItsContext()
    {
        var catalogue = new FakeCatalogueGateway();
        var logger = new RecordingLogger<RunCatalogueSyncCommandHandler>();
        var unknown = new SampleDto { Type = "tissue", MaterialType = "9" };

        await Run(CreateHandler(
            new FakeSourceDataGateway([Patient("P1", sample: unknown), Patient("P2", sample: unknown)]),
            catalogue,
            logger: logger));

        Assert.All(catalogue.SamplePayloads, payload =>
        {
            Assert.Null(payload.Material!.MaterialType);
            Assert.Null(payload.Material.PathologicalState);
            Assert.Null(payload.Biospecimen!.BiospecimenForm);
            Assert.Null(payload.Biospecimen.StorageConditions);
        });
        Assert.Equal(4, logger.Warnings.Count);
        Assert.All(
            [
                "Material.materialType '9' (sampleType: tissue)",
                "Material.pathologicalState '9' (sampleType: tissue)",
                "Biospecimens.biospecimenForm '9' (sampleType: tissue)",
                "Biospecimens.storageConditions '9' (sampleType: tissue)",
            ],
            miss => Assert.Single(logger.Warnings, warning => warning.Contains(miss, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task TheSamplesRawValuesReachThePayloadAsTerms()
    {
        var catalogue = new FakeCatalogueGateway();
        var sample = new SampleDto { Type = "tissue", MaterialType = "1", AvailableSamplesNo = 0 };

        await Run(CreateHandler(
            new FakeSourceDataGateway([Patient("P1", sample: sample) with { Biobank = "MOU" }]), catalogue));

        var payload = Assert.Single(catalogue.SamplePayloads);
        Assert.Equal("Solid Tissue Specimen", payload.Material!.MaterialType);
        Assert.Equal("Tumor", payload.Material.PathologicalState);
        Assert.Equal("Frozen Tissue", payload.Biospecimen!.BiospecimenForm);
        Assert.Equal("Cryotube 1–2mL Programmable freezing to <-135°C", payload.Biospecimen.StorageConditions);
        Assert.Equal("Depleted", payload.Biospecimen.Availability);
        Assert.Equal("Masaryk Memorial Cancer Institute", payload.Biospecimen.ManagingBiobank);
    }

    /// <summary>
    /// A material code is looked up with its sample type, so an entry for a code on one sample type
    /// answers nothing for the same code on another - and with nothing else: the biobank API's label is
    /// a hint for whoever maps the code, never part of what is looked up. The miss is keyed on the
    /// sample type it came with, which is the entry it would need.
    /// </summary>
    [Fact]
    public async Task AMaterialCodeIsLookedUpWithItsSampleTypeAlone()
    {
        var catalogue = new FakeCatalogueGateway();
        var unmapped = new FakeUnmappedValueRepository();
        var mapping = Mapping(
            MappingFiles.MaterialTerm(OntologyFields.MaterialType, "serum", "Peripheral Blood", "SD"));
        var handler = new RunCatalogueSyncCommandHandler(
            new FakeSourceDataGateway(
            [
                Patient("P1", sample: new SampleDto { Type = "serum", MaterialType = "SD", MaterialTypeLabel = "Serum, nitrogen-stored" }),
                Patient("P2", sample: new SampleDto { Type = "tissue", MaterialType = "SD", MaterialTypeLabel = "Serum, nitrogen-stored" }),
            ]),
            catalogue,
            mapping,
            new InMemorySyncStateRepository(),
            new FakeSyncRunRepository(),
            unmapped,
            new FingerprintSyncPlanner(),
            new FakePseudonymMap(),
            new CatalogueStudy("study_1", "Test Study"),
            TimeProvider.System,
            new RecordingLogger<RunCatalogueSyncCommandHandler>());

        await Run(handler);

        Assert.Equal(
            ["Peripheral Blood", null],
            catalogue.SamplePayloads.OrderBy(payload => payload.PatientId, StringComparer.Ordinal).Select(payload => payload.Material!.MaterialType));
        var write = Assert.Single(unmapped.Writes);
        var materialType = Assert.Single(write.Misses, miss => miss.Key.Field == OntologyFields.MaterialType);
        Assert.Equal(new UnmappedKey(OntologyFields.MaterialType, "SD", TermContext.Material("tissue")), materialType.Key);
        Assert.Equal(TermHints.Material("Serum, nitrogen-stored"), materialType.Value.Hints);
    }

    /// <summary>
    /// Resolving the sample before its fingerprint is what lets an entry merged into the file reach a
    /// published sample: its row changes, so it is sent again, while the patient's row stays skipped.
    /// </summary>
    [Fact]
    public async Task AnEntryAddedForAMaterialCodeUpdatesThePublishedSampleAtTheNextRun()
    {
        var source = new FakeSourceDataGateway(
            [Patient("P1", sample: new SampleDto { Type = "tissue", MaterialType = "9" })]);
        var state = new InMemorySyncStateRepository();
        var mapping = new FakeMappingFileProvider();
        await Run(CreateHandler(source, new FakeCatalogueGateway(), mapping, state));

        mapping.File = MappingFiles.TodayWith(
            MappingFiles.MaterialTerm(OntologyFields.StorageConditions, "tissue", LiveTerms.StorageConditions[0], "9"));
        var catalogue = new FakeCatalogueGateway();
        var result = await Run(CreateHandler(source, catalogue, mapping, state));

        Assert.Equal(1, result.Value.Uploaded);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal(
            LiveTerms.StorageConditions[0],
            Assert.Single(catalogue.SamplePayloads).Biospecimen!.StorageConditions);
    }

    /// <summary>A patient without consent never leaves the uploader - nor do their samples' codes.</summary>
    [Fact]
    public async Task AnIneligiblePatientsSampleValuesAreNeverReported()
    {
        var logger = new RecordingLogger<RunCatalogueSyncCommandHandler>();
        var unknown = new SampleDto { Type = "tissue", MaterialType = "9" };

        await Run(CreateHandler(
            new FakeSourceDataGateway([Patient("P1", consent: false, sample: unknown) with { Biobank = "XYZ" }]),
            new FakeCatalogueGateway(),
            logger: logger));

        Assert.Empty(logger.Warnings);
    }

    /// <summary>
    /// A consented patient with one tissue sample, whose predictive number the sequencing API answers
    /// with <paramref name="runs"/>.
    /// </summary>
    private static FakeSourceDataGateway SequencedSource(
        bool consent = true,
        string? diagnosis = null,
        params RunSampleDto[] runs)
    {
        var source = new FakeSourceDataGateway(
        [
            Patient(
                "P1",
                diagnosis: diagnosis,
                consent: consent,
                sample: new SampleDto { Type = "tissue", PredictiveNumber = "PRED1" }),
        ]);
        source.Sequencing["PRED1"] = new SequencingDto
        {
            PredictiveNumber = "PRED1",
            Samples = [new SequencingSampleDto { PseudonymizedPredictiveNumber = "mmci_predictive_p1", RunSamples = runs }],
        };
        return source;
    }

    private static RunSampleDto KitRun(string runId, string kit) =>
        new() { RunId = runId, Library = new LibraryDto { LibraryPrepKit = kit } };

    [Fact]
    public async Task TheSequencingsRawValuesReachThePayloadAsTerms()
    {
        var catalogue = new FakeCatalogueGateway();
        var run = new RunSampleDto
        {
            RunId = "R1",
            Platform = "Illumina",
            InstrumentId = "M02340",
            Library = new LibraryDto
            {
                LibraryPrepKit = "KAPA HyperPlus",
                TargetEnrichmentKit = "KAPA HyperCap",
                Genes = ["TP53", "BRCA1*", "BRCA2"],
            },
            Analysis = new AnalysisDto
            {
                PipelineName = "NextGENe",
                ReferenceGenome = "hg19",
                FileRoles = ["vcf_filtered", "bam", "vcf"],
            },
        };

        var result = await Run(CreateHandler(SequencedSource(runs: run), catalogue));

        var preparation = Assert.Single(Assert.Single(catalogue.SequencingPayloads).SamplePreparations);
        Assert.Equal("KAPA HyperPlus", preparation.LibraryPreparationKit);
        Assert.Equal("KAPA HyperCap", preparation.TargetEnrichmentKit);
        Assert.Equal(["BRCA1"], preparation.FullySequencedGenes);
        Assert.Equal(["BRCA2", "TP53"], preparation.PartiallySequencedGenes);

        var sequencing = preparation.Sequencing!;
        Assert.Equal("Illumina platform", sequencing.SequencingPlatform);
        Assert.Equal("MiSeq", sequencing.SequencingInstrumentModel);
        Assert.Equal("Illumina Sequencing", sequencing.SequencingMethod);

        var analysis = Assert.Single(sequencing.Analyses);
        Assert.Equal(["BAM", "VCF"], analysis.DataFormatsStored);
        Assert.Equal("GRCh37", analysis.ReferenceGenomeUsed);
        Assert.Equal(0, result.Value.Failed);
    }

    /// <summary>
    /// The two kit names MMCI's libraries table writes that the catalogue has no term for. They are
    /// left out of a preparation that still goes out, and each is reported once however many
    /// preparations carry it.
    /// </summary>
    [Fact]
    public async Task TheKitNamesThatAreNotTermsAreLeftOutAndReportedOncePerRun()
    {
        var catalogue = new FakeCatalogueGateway();
        var logger = new RecordingLogger<RunCatalogueSyncCommandHandler>();
        var source = SequencedSource(
            runs:
            [
                KitRun("R1", "KAPA HyperPlus Kit"),
                KitRun("R2", "KAPA HyperPlus Kit"),
                KitRun("R3", "TruSight Oncology 500 Assay"),
            ]);

        var result = await Run(CreateHandler(source, catalogue, logger: logger));

        var preparations = Assert.Single(catalogue.SequencingPayloads).SamplePreparations;
        Assert.Equal(3, preparations.Count);
        Assert.All(preparations, preparation => Assert.Null(preparation.LibraryPreparationKit));
        Assert.Equal(0, result.Value.Failed);
        Assert.Equal(2, logger.Warnings.Count);
        Assert.Single(logger.Warnings, warning =>
            warning.Contains("SamplePreparation.libraryPreparationKit 'KAPA HyperPlus Kit'", StringComparison.Ordinal));
        Assert.Single(logger.Warnings, warning =>
            warning.Contains("SamplePreparation.libraryPreparationKit 'TruSight Oncology 500 Assay'", StringComparison.Ordinal));
    }

    /// <summary>
    /// The kit re-send bug, fixed: the raw kit name used to be fingerprinted and then dropped, so a term
    /// arriving for it later left the fingerprint as it was and the preparation was skipped for good.
    /// Resolved before the fingerprint, a kit an entry starts resolving changes the row, so the
    /// sequencing is sent again - while the patient's and the sample's rows are untouched and stay
    /// skipped.
    /// </summary>
    [Fact]
    public async Task AKitThatStartsResolvingUpdatesThePublishedPreparation()
    {
        var source = SequencedSource(runs: KitRun("R1", "KAPA HyperPlus Kit"));
        var state = new InMemorySyncStateRepository();
        var mapping = new FakeMappingFileProvider();
        await Run(CreateHandler(source, new FakeCatalogueGateway(), mapping, state));
        var published = state.Sequencing["PRED1"].SourceFingerprint;

        mapping.File = MappingFiles.TodayWith(MappingFiles.Term(
            OntologyFields.LibraryPreparationKit, LiveTerms.LibraryPreparationKits[1], "KAPA HyperPlus Kit"));
        var catalogue = new FakeCatalogueGateway();
        var result = await Run(CreateHandler(source, catalogue, mapping, state));

        Assert.NotEqual(published, state.Sequencing["PRED1"].SourceFingerprint);
        Assert.Equal(1, result.Value.Uploaded);
        Assert.Equal(2, result.Value.Skipped);
        Assert.Equal(["sequencing:mmci_sample_S-P1"], catalogue.Upserts.Where(upsert => !upsert.StartsWith("study:", StringComparison.Ordinal)));
        Assert.Equal(
            LiveTerms.LibraryPreparationKits[1],
            Assert.Single(Assert.Single(catalogue.SequencingPayloads).SamplePreparations).LibraryPreparationKit);
    }

    /// <summary>A patient without consent never leaves the uploader - nor does their sequencing's kit.</summary>
    [Fact]
    public async Task AnIneligiblePatientsSequencingValuesAreNeverReported()
    {
        var logger = new RecordingLogger<RunCatalogueSyncCommandHandler>();

        await Run(CreateHandler(
            SequencedSource(consent: false, runs: KitRun("R1", "KAPA HyperPlus Kit")),
            new FakeCatalogueGateway(),
            logger: logger));

        Assert.Empty(logger.Warnings);
    }
}
