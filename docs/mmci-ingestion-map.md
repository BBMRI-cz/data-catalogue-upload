# MMCI ingestion map

Where every field of the sequencing domain model comes from. Use it when a field is empty or wrong
and you need to know which file on disk was supposed to fill it, and which class reads it.

For the shape of the model see [`src/SequencingApi/README.md`](../src/SequencingApi/README.md); for
what the data catalogue accepts see [`fair-genomes.yml`](fair-genomes.yml). Everything below lives in
`src/SequencingApi/SequencingApi.Infrastructure/DataSource/Mmci/`.

## The source tree

Three configured roots (`SequencingOptions`, wired in `Infrastructure/DependencyInjection.cs`):

| Env var | Production path | Holds |
|---|---|---|
| `SEQUENCING_DATA_PATH` | `/muni-sc/OrganisedRuns` | the run tree |
| `SEQUENCING_LIBRARIES_PATH` | `/muni-sc/Libraries` | `LibrariesV*.csv` + `BEDs/` |
| `SEQUENCING_MAPPING_TABLE_PATH` | `/home/export/pseudonymization_table` | `predictive.json` |

```
OrganisedRuns/
├── 2019..2025/                          <- only 4-digit folders are walked
│   ├── MiSEQ/<subtype>/<runId>/         subtype = complete-runs | mamma-print | missing-analysis
│   └── NextSeq/<runId>/
└── backups/  errors/  logs/             <- skipped: both duplicate runs already in the tree

<runId>/  RunInfo.xml  RunParameters.xml|runParameters.xml  CompletedJobInfo.xml
          RunCompletionStatus.xml  AnalysisLog.txt  SampleSheet.csv  Samples/
<runId>/Samples/<pseudonymized predictive number>/  FASTQ/  Analysis/   <- FASTQ/ is never opened
<sample>/Analysis/  <id>_StatInfo.txt  <id>_Parameters.txt  *.bam  Reports/
```

Encodings and separators, because they are what makes these files hard to read by hand:

| File | Encoding | Key/value separator |
|---|---|---|
| `<id>_StatInfo.txt` | Windows-1250 | **colon** |
| `<id>_Coverage_Curve_Report1_Statistics.txt` | Windows-1250 | **tab** |
| `LibrariesV*.csv` | Windows-1250 | **semicolon**, quoted cells |
| `SampleSheet.csv` | Windows-1250 | comma, `[Section]` blocks |

Reading one by hand: `iconv -f WINDOWS-1250 -t UTF-8 <file>`, and add `| cat -A` when the separator
is the question (`^I` is a tab).

## How ingestion works

One pass over the tree per ingest. `SequencingDataSource` orchestrates; every other class is a pure
reader it calls. The tree is organised by run and so is the domain - a run owns its run-samples - so
each run folder becomes one `SequencingRunAggregate`. The libraries table and the mapping sit outside
the tree and become aggregates of their own, which a run-sample references by id.

```mermaid
flowchart TD
    Start(["ReadRecords"]) --> Walk["Walk the year tree<br>de-duplicate by run id"]
    Walk --> Libraries["LibrariesTableReader<br>one LibraryAggregate per row<br>optional: degrades to no links"]
    Libraries --> Mapping["MappingTableReader<br>reads predictive.json<br>required: missing or empty refuses the ingest"]
    Mapping --> RunLoop{{"for each run folder"}}

    RunLoop --> Sheet["SampleSheetReader<br>experiment name, rows to reconcile"]
    Sheet --> SampleLoop{{"for each sample folder"}}

    SampleLoop --> Clue["read the parameters file<br>as the library clue"]
    Clue --> Match["PanelMatcher<br>clue, else experiment name + run date<br>gives the LibraryId"]
    Match --> Folder["SampleFolderReader<br>the Analysis: roles, reference, metrics"]
    Folder --> SampleLoop
    SampleLoop --> RunMeta["RunMetadataReader<br>builds SequencingRunAggregate<br>owning its run-samples"]
    RunMeta --> RunLoop

    RunLoop --> Mappings["one PredictiveMappingAggregate per mapping entry"]
    Mappings --> Result(["RecordReadResult<br>runs, libraries, mappings, errors"])
```

A sample folder is stored whether or not the mapping names its pseudonym; `GET /sequencing` reaches
only the run-samples a mapping entry points at. A mapping entry with no folder is stored too.

## The classes

All in `src/SequencingApi/SequencingApi.Infrastructure/DataSource/Mmci/`, all prefixed `Mmci`.

| Class | Owns |
|---|---|
| [`SequencingDataSource`] | the tree walk, run de-duplication, sheet reconciliation, the library match per run-sample, building the libraries and the mapping entries, and every error record |
| [`RunFolder`] | one discovered run folder: its id, how the source filed it, its sample-folder count |
| [`RunMetadataReader`] | the whole `SequencingRunAggregate` from the run's XML files and `AnalysisLog.txt`, and the run date on its own for the matcher |
| [`SampleSheetReader`], [`SampleSheet`], [`SampleSheetRow`] | `SampleSheet.csv` — the `[Header]` experiment name and the `[Data]` rows' sample ids |
| [`SampleFolderReader`] | one sample folder's `Analysis/`: file names, reference genome |
| [`NextGeneStatsReader`] | the two NextGENe statistics reports → `QualityMetrics` |
| [`LibrariesTableReader`], [`LibraryRow`] | the versioned libraries CSVs, their version ordering and back-fill |
| [`PanelMatcher`] | run-sample → library row |
| [`MappingTableReader`], [`MappingTable`] | `predictive.json` → its entries, first entry per pseudonym |
| [`SourceValues`] | all value decoding: Windows-1250, decimal commas, Czech booleans, dates, quantities, quoted cells, gene lists |

## Where each field comes from

**Read by** links to the class that does the work. Every file in `DataSource/Mmci/` is prefixed
`Mmci`, dropped here for width — [`SampleFolderReader`] is `MmciSampleFolderReader.cs`. A method in
brackets after the link, like [`SourceValues`] (`Quantity`), points at the part that does the
decoding. Value decoding in general (decimal commas, Czech booleans, dates, Windows-1250) is
[`SourceValues`] throughout, named only where it is the interesting part.

### `SequencingRunAggregate` — table `sequencing_run`

Files are read independently; a missing or broken one costs only the fields it carried.
`RunMetadataReader` assembles the whole aggregate — the **Read by** column names only where the value
is actually produced elsewhere.

| Field | Comes from | Where in it | Read by |
|---|---|---|---|
| `Id` | **the run folder name** | | [`RunFolder`] |
| `InstrumentId` | `RunInfo.xml` → parameters | `<Instrument>` → `<ScannerID>` → `<InstrumentID>` | [`RunMetadataReader`] |
| `Platform` | **constant** | `"Illumina"` | [`RunMetadataReader`] |
| `SourceClass` | **the folder level** | the MiSeq subtype folder (`complete-runs`, `mamma-print`, `missing-analysis`), or `nextseq` | [`SequencingDataSource`] |
| `RunDate` | `RunInfo.xml` → **the run folder name** | `<Date>` (full, then `YYMMDD`) → the leading `YYMMDD` of the folder | [`RunMetadataReader`] |
| `FlowcellId` | `RunInfo.xml` → parameters | `<Flowcell>` → `<Barcode>` → `<FlowCellBarcode>` | [`RunMetadataReader`] |
| `LaneCount` | `RunInfo.xml` **only** | `FlowcellLayout/@LaneCount` — the flowcell's lanes, the same for every sample of the run | [`RunMetadataReader`] |
| `ExperimentName` | sheet → parameters | `[Header] Experiment Name` → `<ExperimentName>` | [`SampleSheetReader`], [`RunMetadataReader`] |
| `PercentageQ30` | `AnalysisLog.txt` **only** | the line containing `Q30`, e.g. `Percent >= Q30: 95.9%`; accepted only within 0–100. The statistics XML's `PercentQ30` elements are not used — they read zero throughout this corpus | [`RunMetadataReader`] (`PercentageQ30`) |
| `ClusterCountPassingFilter` | `GenerateFASTQRunStatistics.xml` (**MiSeq only**) | `RunStats/NumberOfClustersPF`, an absolute count. Scoped to the `RunStats` block: the same element name repeats under every per-sample summary — one real run carries seventeen of them. A stated `0` reads as "not stated": the control software stopped filling it in after 2024-02-05 and every later run states zero while still producing reads | [`RunMetadataReader`] (`ClusterCountPassingFilter`, `RunStat`) |
| `PercentageClustersPassingFilter` | `RunCompletionStatus.xml` (**NextSeq only**) | `<ClustersPassingFilter>`, a **percentage**. Despite the name, not the same quantity as the MiSeq count above — that is why they are separate fields | [`RunMetadataReader`] |
| `ClusterDensity` | `RunCompletionStatus.xml` **only** | `<ClusterDensity>`, thousands per mm² | [`RunMetadataReader`] |
| `EstimatedYield` | `RunCompletionStatus.xml` **only** | `<EstimatedYield>`, gigabases | [`RunMetadataReader`] |
| `CompletionStatus` | `RunCompletionStatus.xml` **only** | `<CompletionStatus>`, e.g. `CompletedAsPlanned`; the vendor's vocabulary, kept opaque | [`RunMetadataReader`] |
| `ErrorDescription` | `RunCompletionStatus.xml` **only** | `<ErrorDescription>`; the literal `None` is a sentinel and reads as no error, the same treatment the biobank reader gives its `-` | [`RunMetadataReader`] (`NoErrorToNull`) |
| `RunSamples` | `Samples/` | one per sample folder; see below | [`SequencingDataSource`] |

`RunParameters.xml` and `runParameters.xml` are both tried — old MiSeq software uses the lowercase
spelling, and the mount is case-sensitive.

### `RunSample` — table `run_sample`

Keyed on the run's id and the pseudonym; `Create` on the run refuses a pseudonym twice.

| Field | Comes from | Where in it | Read by |
|---|---|---|---|
| `PseudonymizedPredictiveNumber` | **the folder name** | `Samples/<pseudonymized predictive number>` | [`SequencingDataSource`] |
| `LibraryClue` | `Analysis/<id>_Parameters.txt` | the **whole file**, as text; null when the sample has no analysis or no parameters file. Stored so a library match can be re-checked against what it read | [`SequencingDataSource`] (`ReadParametersFile`) |
| `LibraryId` | *matched* | the library row the clue names, else the one the run's experiment name and date pick; null when neither resolves. The id of that row's [`LibraryAggregate`] — indexed, no foreign key | [`PanelMatcher`] |
| `Analysis` | `<sample>/Analysis/` | at most one; see below | [`SampleFolderReader`] |

### `Analysis` — table `analysis`

| Field | Comes from | Where in it | Read by |
|---|---|---|---|
| `PipelineName` | **constant** | `"NextGENe"` | [`SampleFolderReader`] |
| `ReferenceGenome` | `<id>_StatInfo.txt` | the line **after** the `[Reference File(s)]:` marker, then mapped to a catalogue accession: `v37`/`hg19`→`GRCh37`, `v38`/`hg38`→`GRCh38`, anything else null. Not a key/value read — the path starts with a Windows drive letter, and `Reference Length` is a different line | [`SampleFolderReader`] (`ReferenceGenome`, `GenomeAccession`) |
| `FileNames` | **every file** under `Analysis/**`, at any depth | each file's path relative to `Analysis/`, with `/` between folders (`p0001.bam`, `Reports/p0001_Coverage_Curve_Report1.txt`), in ordinal path order - `Reports/` sorts before the top-level files. Stored as read, a JSON column | [`SampleFolderReader`] |
| `FileRoles` | **computed** from `FileNames` by the domain | each role once, in the order of the names, from each file's own name (never its folder's). `.bam`→`Bam`; `.bai`→`BamIndex`; `.vcf`→`VcfFiltered` if it contains "Filtered" else `Vcf`; `_SummaryReport.pdf`→`SummaryReport`; `.txt` containing `Coverage_Curve`→`CoverageReport` or `Mutation_Report`→`VariantReport`, but never a `_Statistics` or `_settings` file. Unrecognised files give no role, never `Other`. A JSON column of snake_case names | `Analysis.Create` (`RoleOf`), not a reader |
| `Quality` | see below | | [`NextGeneStatsReader`] |

An `Analysis/` folder with no file that gives a role and no metrics is not an analysis at all.

### `QualityMetrics` — table `quality_metrics`

| Field | Comes from | Where in it | Read by |
|---|---|---|---|
| `MedianReadDepth` | `Reports/<id>_Coverage_Curve_Report*_Statistics.txt` (**tab**) | key `Average Coverage` — the mean over the region of interest, kept fractional | [`NextGeneStatsReader`] |
| `ObservedReadLength` | `<id>_StatInfo.txt` (**colon**) | `Average Read Length` → `Observed Read Length` → `Read Length` | [`NextGeneStatsReader`] |

The two files are read into **separate** lookups and never merged: both carry an `Average Coverage`
key and they mean different things — the coverage report's is over the target, the alignment
summary's is over the whole loaded reference. Keys are matched case/space/`_`/`-`-insensitively,
exact before prefix, first occurrence winning.

### `LibraryAggregate` — table `library`

One per row of the newest `LibrariesV*.csv`. Columns are matched on the canonical header **by
prefix**, so the real headers' parentheticals do not matter. `LibrariesTableReader` parses the CSV
into a `LibraryRow`; `SequencingDataSource` (`BuildLibraries`) creates the aggregates, and reports a
second row that gives an id already taken, keeping the first.

| Field | CSV column | Decoding | Read by |
|---|---|---|---|
| `Id` | *derived* | the name as a lower-case slug + `-yyyyMMdd` of `AvailableFrom` when there is one (`hypercap-mop-20240101`); the same panel re-listed with a new window is a different library | [`LibraryAggregate`] (`KeyOf`) |
| `Name` | `Panel` | a row without one is skipped | [`LibrariesTableReader`] |
| `Abbreviation` | `Abbreviation` | upper-cased | [`LibrariesTableReader`] |
| `MatchText` | `Text in parameters` | what the matcher searches a run-sample's clue for | [`LibrariesTableReader`] |
| `AvailableFrom` / `AvailableTo` | `Availability Date Range` | split on a dash; day-first dates; an open end is null | [`LibrariesTableReader`], [`SourceValues`] (`Date`) |
| `Genes` | `Genes (*all coding regions covered)` | split on `;` into segments, a `heading:` prefix dropped from each, then split on comma/space; upper-cased and de-duplicated, the star kept. A JSON column | [`SourceValues`] (`SymbolList`) |
| `InputAmount` | `Input Amount` | leading integer of the first dash-separated part — values carry units and are sometimes ranges (`100ngr`, `10-25ngr`). Digits must lead, so a panel name in that column yields null | [`SourceValues`] (`Quantity`) |
| `LibraryPrepKit` | `Library Preparation Kit` | | [`LibrariesTableReader`] |
| `PcrFree` | `PCR Free` | Czech booleans: `PRAVDA`/`NEPRAVDA`, plus the English forms | [`SourceValues`] (`Boolean`) |
| `TargetEnrichmentKit` | `Target Enrichment Kit` | | [`LibrariesTableReader`] |
| `UmiPresent` | `UMIs Present` | as `PcrFree` | [`SourceValues`] (`Boolean`) |
| `IntendedInsertSize` | `Intended Insert Size` | | [`LibrariesTableReader`] |
| `IntendedReadLength` | `Intended Read Length` | | [`LibrariesTableReader`] |

`Input Amount` and the two intended sizes exist only in older table versions; [`LibrariesTableReader`]
back-fills them from the newest older version that still carries them, matching on panel name.

### `PredictiveMappingAggregate` — table `predictive_mapping`

One per entry of `predictive.json`, whether or not a sample folder carries its pseudonym.

| Field | Comes from | Where in it | Read by |
|---|---|---|---|
| `Id` | `predictive.json` | `predictive[].pseudo_number` — the sample folder name. A pseudonym listed twice keeps its first entry and is reported | [`MappingTableReader`], [`MappingTable`] |
| `PredictiveNumber` | `predictive.json` | `predictive[].predictive_number`, trimmed. An entry missing either half is reported and skipped | [`MappingTableReader`] |
| `NormalizedPredictiveNumber` | **derived** | `PredictiveNumber` in canonical `year-number` form: `2029/5678`, `2029_5678_DNA`, `5678-29` and `29-5678` all become `2029-5678`. Null when unrecognisable. Stored and indexed; `GET /sequencing` matches on it, or on the number verbatim | `Normalize.PredictiveNumber` |

## Never filled, never read

**Fields with no source:** a true median depth, insert size and TR20, which FAIR Genomes names but
MMCI states nowhere.

**No run start or completion time.** The run carries neither, and the model has no field for either.
`CompletedJobInfo.xml` appears to state both, but its `<StartTime>`/`<CompletionTime>` belong to
MiSeq Reporter's *secondary analysis*: across the production corpus they fall a day after the run for
270 of the 277 folders that have them, and span roughly ten minutes where a run takes the better part
of a day. `RunParameters.xml`'s `<RunStartDate>` is the run's own, but equals the run folder's date
for all 358 runs and so is already `RunDate`. No `RunCompletionStatus.xml` in the corpus states a
`<CompletionTime>` at all. A timestamp from the wrong clock is worse than an absent one, because
nothing downstream can tell — the same reason `Analysis.ProducedAt` was removed.

**Source data deliberately not read:** `patient.json`, `samples.json` and
`catalog_info_per_pred_number/` — patient data, and this service holds none · `FASTQ/` — no stored
field comes from the reads, so neither their names nor their sizes are read · `CompletedJobInfo.xml` ·
the run's read structure (`RunInfo.xml`'s `<Read>` elements, the sheet's `[Reads]`), its run number,
reagent kit and chemistry, and the sheet's `Assay`, `Workflow`, `Application` and `Sample_Type` — none
has a catalogue field · the statistics XML's `PercentQ30` and its per-sample
`SummarizedSampleStatistics` blocks (a run-sample's own cluster counts; only the run-level `RunStats`
block is read) · the mutation statistics as a metric source · `backups/`, `errors/`, `logs/` ·
`_Statistics` and `_settings` files inside `Analysis/` as roles · the libraries table's `Vendor`,
catalogue code and `BED file` columns · anything in `Libraries/` that is not `Libraries*.csv`.

## By source file

The reverse lookup: what breaks if a file changes shape.

| File | Supplies | Read by |
|---|---|---|
| the run folder name | `Run.Id`, `RunDate` (fallback) | [`RunFolder`], [`RunMetadataReader`] |
| the folder level | `SourceClass` | [`SequencingDataSource`] |
| the sample folder name | `RunSample.PseudonymizedPredictiveNumber` | [`SequencingDataSource`] |
| `RunInfo.xml` | `InstrumentId`, `FlowcellId`, `RunDate`, `LaneCount` | [`RunMetadataReader`] |
| `RunParameters.xml` / `runParameters.xml` | fallbacks for instrument, flowcell and experiment name | [`RunMetadataReader`] |
| `RunCompletionStatus.xml` | `PercentageClustersPassingFilter`, `ClusterDensity`, `EstimatedYield`, `CompletionStatus`, `ErrorDescription` (all NextSeq) | [`RunMetadataReader`] |
| `GenerateFASTQRunStatistics.xml` | `ClusterCountPassingFilter` (MiSeq) | [`RunMetadataReader`] |
| `AnalysisLog.txt` | `PercentageQ30` | [`RunMetadataReader`] |
| `SampleSheet.csv` | `ExperimentName`, which also drives the fallback library match, and the folder/row reconciliation | [`SampleSheetReader`], [`SequencingDataSource`] |
| `Analysis/**` | `Analysis.FileNames`, from which the analysis computes its `FileRoles` | [`SampleFolderReader`] |
| `<id>_StatInfo.txt` | `ReferenceGenome`, `ObservedReadLength` | [`SampleFolderReader`], [`NextGeneStatsReader`] |
| `Reports/<id>_Coverage_Curve_Report*_Statistics.txt` | `MedianReadDepth` | [`NextGeneStatsReader`] |
| `<id>_Parameters.txt` | `RunSample.LibraryClue`, and the reliable half of the library match | [`SequencingDataSource`], [`PanelMatcher`] |
| `LibrariesV*.csv` | every `LibraryAggregate` field, and so every `RunSample.LibraryId` | [`LibrariesTableReader`], [`PanelMatcher`] |
| `predictive.json` | every `PredictiveMappingAggregate` field | [`MappingTableReader`] |

<!-- Link targets for the class names above. -->

[`SequencingDataSource`]: ../src/SequencingApi/SequencingApi.Infrastructure/DataSource/Mmci/MmciSequencingDataSource.cs
[`RunFolder`]: ../src/SequencingApi/SequencingApi.Infrastructure/DataSource/Mmci/MmciRunFolder.cs
[`RunMetadataReader`]: ../src/SequencingApi/SequencingApi.Infrastructure/DataSource/Mmci/MmciRunMetadataReader.cs
[`SampleSheetReader`]: ../src/SequencingApi/SequencingApi.Infrastructure/DataSource/Mmci/MmciSampleSheetReader.cs
[`SampleSheet`]: ../src/SequencingApi/SequencingApi.Infrastructure/DataSource/Mmci/MmciSampleSheet.cs
[`SampleSheetRow`]: ../src/SequencingApi/SequencingApi.Infrastructure/DataSource/Mmci/MmciSampleSheetRow.cs
[`SampleFolderReader`]: ../src/SequencingApi/SequencingApi.Infrastructure/DataSource/Mmci/MmciSampleFolderReader.cs
[`NextGeneStatsReader`]: ../src/SequencingApi/SequencingApi.Infrastructure/DataSource/Mmci/MmciNextGeneStatsReader.cs
[`LibrariesTableReader`]: ../src/SequencingApi/SequencingApi.Infrastructure/DataSource/Mmci/MmciLibrariesTableReader.cs
[`LibraryRow`]: ../src/SequencingApi/SequencingApi.Infrastructure/DataSource/Mmci/MmciLibraryRow.cs
[`PanelMatcher`]: ../src/SequencingApi/SequencingApi.Infrastructure/DataSource/Mmci/MmciPanelMatcher.cs
[`MappingTableReader`]: ../src/SequencingApi/SequencingApi.Infrastructure/DataSource/Mmci/MmciMappingTableReader.cs
[`MappingTable`]: ../src/SequencingApi/SequencingApi.Infrastructure/DataSource/Mmci/MmciMappingTable.cs
[`LibraryAggregate`]: ../src/SequencingApi/SequencingApi.Domain/Libraries/LibraryAggregate.cs
[`SourceValues`]: ../src/SequencingApi/SequencingApi.Infrastructure/DataSource/Mmci/MmciSourceValues.cs
