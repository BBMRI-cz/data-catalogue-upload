# MMCI ingestion fixtures

A miniature of MMCI's source layout, used by `MmciSequencingDataSourceTests` and
`IngestEndToEndTests`. Copied next to the test assembly by the csproj `Content` glob.

## Why the identifiers are shortened

Real sample folders are named `mmci_predictive_<uuid>` and run folders carry the full flowcell id.
Those names put the deepest file here —
`.../Samples/<sample>/Analysis/Reports/<sample>_Coverage_Curve_Report1_Statistics.txt` — past
Windows' 260-character path limit once the build copies the tree under `bin/Release/net10.0/`. The
ids are therefore abbreviated (`p0001`, run id without the leading flowcell zeros). Nothing reads
meaning from them: the domain treats a sample id as opaque, which is exactly what makes this safe.
**Structure, file names and file contents are otherwise faithful**, including the Windows-1250
encoding, decimal commas and mixed line endings.

The `.fastq.gz`, `.bam` and `.pdf` files are small text placeholders. The reader never opens them:
an analysis output gives a role by its name alone, and the `FASTQ/` folders are not read at all. They
stay because the real tree has them, so the walk is shown to pass them by.

## What each part exercises

| Path | The case it covers |
|---|---|
| `Runs/2024/MiSEQ/complete-runs/240104_M02340_0399_LCBRW` | The complete case: paired-end, one lane, full `Analysis/` with NextGENe reports. |
| ” `Samples/p0001` | The full analysis: file names (and the roles computed from them), quality metrics with decimal commas, and a `_Parameters.txt` that is stored as the library clue and resolves the library. |
| ” `Samples/p0002/FASTQ` (empty) | A sample folder with no reads at all — over a hundred real ones do. A run-sample like any other; the mapping does not name it, so it is never served. |
| ” `Samples/p0003` (empty) | An orphan folder absent from the sample sheet: stored all the same, because the folders are the truth, and unmapped like `p0002`. |
| ” `SampleSheet.csv` | Lists `p0001` **twice**: the first row wins and the repeat is reported. Indexing the rows with `ToDictionary` threw on this, which ended the entire ingest rather than that one run. |
| `.../complete-runs/240430_M02340_0412_ABCDE` | The MammaPrint case: experiment name `MP_18_2024`, which no library matches; also re-sequences `p0001`. |
| ” `Samples/p0050/FASTQ` | Carries an R2 in a single-read run. Once reported, when reads were counted; now only the MammaPrint sample with no library. |
| `.../mamma-print/240430_M02340_0412_ABCDE` | **The same run id in a second subtype folder**, with fewer samples: de-duplicated away and reported. |
| `Runs/2024/NextSeq/240102_NB552710_0064_AHG7L` | NextSeq: `RunCompletionStatus.xml`'s cluster statistics, 4 lanes (`lane_count` 4), no analysis, the library matched by experiment name. Re-sequences `p0001` a third time. |
| ” `Samples/p0009/FASTQ` | Seven files, one lane's R2 missing. Once reported, when reads were counted; now an ordinary run-sample. |
| `Runs/backups`, `Runs/errors`, `Runs/logs` | Top-level folders that must be excluded from the walk. |
| `Libraries/LibrariesV240101.csv` | The older table version — the only one carrying input amount / insert size / read length. |
| `Libraries/LibrariesV250101.csv` | The newest by the version in its name: authoritative, but dropped those three columns. |
| `MappingTable/predictive.json` | Pseudonymized → real predictive number: three entries, for `p0001`/`p0009`/`p0050`, and **not** `p0002`/`p0003`. |
| `MappingTable/patient.json`, `samples.json` | Present so it is visible that this service never opens them. |

`p0001` appears in three runs, which makes it the re-sequencing case: three run-samples carrying one
pseudonym, served by `GET /sequencing` as one sample with three runs.

The whole tree ingests as 3 runs, 7 run-samples, 2 libraries and 3 mapping entries.
