# Ontology mapping: the mapping file

How the uploader turns a source value such as `female`, `MOU` or tissue code `53` into a catalogue
term. The answers are in **the mapping file**, [`mapping-files/mmci.json`](../mapping-files/mmci.json):
a hand-written JSON file in the repository, changed only through pull requests, checked against a
JSON Schema when it loads, and read fresh at the start of every sync. The uploader's code decides the
questions - which fields are looked up, and what each one's key is - and the file supplies the
answers. Mapping a value is adding it to an entry, or adding an entry, in a pull request; after a
`git pull` on the uploader's host, the next sync uses it.

The file stands in for Tool 2's approval tool - an LLM proposes mappings and a human approves them -
as the extraction file ([`extraction.md`](extraction.md)) does for Tool 1, and is read through a port
the approval tool can later implement. Resolution was specified in
[#116](https://github.com/BBMRI-cz/data-catalogue-upload/issues/116) and moved field by field
([#119](https://github.com/BBMRI-cz/data-catalogue-upload/issues/119),
[#120](https://github.com/BBMRI-cz/data-catalogue-upload/issues/120),
[#121](https://github.com/BBMRI-cz/data-catalogue-upload/issues/121)); the unmapped list is served
since [#122](https://github.com/BBMRI-cz/data-catalogue-upload/issues/122); the mapping file
replaced the hand-written C# rules in
[#174](https://github.com/BBMRI-cz/data-catalogue-upload/issues/174)/[#176](https://github.com/BBMRI-cz/data-catalogue-upload/issues/176).

- [The rule](#the-rule) - resolve before fingerprinting.
- [The lookup order](#the-lookup-order) - live term, mapping file, code rules, unmapped.
- [The mapping file](#the-mapping-file) - where it lives, how a sync gets it, what a run records.
- [The format](#the-format) - every property, the key and how a value matches.
- [Load checks](#load-checks) - what a file must pass before a sync uses it.
- [The fields](#the-fields) - what each looked-up field receives, and its key.
- [The code rules](#the-code-rules) - the two answers computed rather than listed.
- [MMCI's mapping file](#mmcis-mapping-file) - what `mapping-files/mmci.json` answers today.
- [Adding a mapping](#adding-a-mapping) - from the unmapped list to a published term.
- [Unmapped values](#unmapped-values) - the warnings, the list and `GET /admin/ontology/unmapped`.
- [The gateway's safety net](#the-gateways-safety-net) and [Rollout](#rollout).

## The rule

**Every ontology value is resolved while its payload is built, before the payload is fingerprinted.**
An EMX2 ontology column is a foreign key, so a value that is not already a term rejects the whole row
(see [`catalogue-api-contract.md`](catalogue-api-contract.md)). Leaving that to the gateway's check on
the way out meant fingerprinting a value the catalogue never received: when a mapping for it arrived
later, the fingerprint had not changed and the row was skipped for good. Resolving first means an
entry that starts answering changes the row, the fingerprint, and so what the next run re-sends.

## The lookup order

`TermResolver` (`Uploader.Application/Mapping/Ontology/`) is built once per run, from that run's live
term lists and its `MappingFile`, and handed to the payload mappers. It does no I/O. Each value
reaches it exactly as the source served it (`C504`, `female`, `MOU`, `53`, `BRCA1*`, `NB552710`), and
goes through four steps:

1. **A live term.** A value that is already an exact term of the field's live list is used as is. `C50`
   or an already correct institute name needs no entry.
2. **The mapping file**, asked about the value under its key. A `term` entry is used only if its term
   is in the field's live list - otherwise the value is unmapped. A `no_term` entry leaves the field
   out on purpose and records nothing.
3. **The code rules** (`CodeRules`): the ICD-10 dot and the gene star, for values whose term is
   already in the value and only needs its spelling fixed. A term they compute is checked against the
   live list like any other. Being asked after the file, they can be overridden one value at a time
   by an entry.
4. **Unmapped.** Anything else leaves the field out and records the value on the unmapped list.

| answer | the field | the unmapped list |
|---|---|---|
| a live term, from the file or a code rule | filled with the term | - |
| a term that is not live | left out | recorded |
| "no term" (`no_term`) | left out | - |
| not found anywhere | left out | recorded |

"No term" and not found look the same in the catalogue. The difference is that "no term" is a
decision - the value has no term on purpose, and the entry's `about` says why - while not found is a
value nobody has decided on yet, which is what the unmapped list exists to surface. The warning for
an unmapped value says which of the three it was: the mapping file answered a term that is not live,
a code rule did, or neither had an answer.

A field left out does not cost the row: the rest of the row is still sent. A value the source did not
fill (null or blank) is simply absent, not unmapped. An array field (`Clinical.diagnosis`, both gene
lists, `Analysis.dataFormatsStored`) is resolved element by element, then de-duplicated and ordered,
so `C504` and `C50.4` are one entry, three report files are one `PDF`, and the fingerprint does not
follow the source's order. A patient with nothing to publish there still sends an empty list rather
than none, while a sequencing payload leaves an empty gene or format list out (null): the gateway
leaves an empty ontology array out of the row either way, so only the fingerprint could tell the two
apart, and each keeps the form it had so that neither is re-sent for nothing.

## The mapping file

**One file, `mapping-files/mmci.json`**, in a top-level folder beside `extraction-files/`, written by
hand and changed only through pull requests.

- **`UPLOADER_MAPPING_FILE`** names it. It is required: the host refuses to start when it is unset or
  blank, because without a mapping file every value would go unmapped and the next save of each row
  would erase its published terms. `compose.uploader.yml` mounts the checkout's `mapping-files/`
  folder read-only at `/data/mapping-files` - the folder, so a `git pull` that replaces the file is
  seen inside the container - and sets the variable to `/data/mapping-files/mmci.json`;
  `.env.example` points it at the repository's copy for a run outside Docker
  ([`deployment.md`](deployment.md), [`DEVELOPMENT.md`](../DEVELOPMENT.md)).
- **It is read fresh at the start of every sync**, never cached, through the provider port
  `IMappingFileProvider` (`Uploader.Application/Abstractions/`), whose one implementation,
  `MappingFileOnDisk` (`Uploader.Infrastructure/MappingFiles/`), reads the path and hands the bytes to
  `MappingFileParser`. A merged change therefore takes effect at the next sync after a `git pull`, with
  no restart. The approval tool will be another provider; it reuses the parser and changes nothing
  else.
- **A run loads it after the study upsert and the term lists, before the first patient.** A file that
  is missing, unreadable or fails its [load checks](#load-checks) ends the run there, with every reason
  in `sync_run`'s `failure`, `; `-joined - `Cannot load the mapping file: mapping file not found:
  /data/mapping-files/mmci.json`. Going on would be worse than stopping: without the file's entries
  every value they answer is left out, and a `save` replaces the whole row, so the run would erase
  terms already published. The same holds for the live term lists: a run that cannot read them stops
  in the same place, as does one whose study cannot be published.
- **Its identity is the sha256 of its bytes.** As soon as the file loads, the run records it, with
  the file's `source`, in `sync_run_mapping_file` (one row per run, keyed on the run), and
  `GET /admin/sync` serves both in `last_run` as `mapping_file_hash` and `mapping_file_source` - so
  every run, including one still running or cut short, says which mappings it published with. A run
  that stopped before loading the file has neither (`null`).

## The format

```json
{
  "$schema": "../src/Uploader/Uploader.Infrastructure/MappingFiles/mapping-file.schema.json",
  "format_version": 1,
  "source": "mmci",
  "fields": {
    "Personal.genderAtBirth": [
      { "values": ["female"], "decision": "term", "term": "assigned female at birth" }
    ],
    "Material.pathologicalState": [
      { "sample_type": "tissue", "values": ["1", "2", "53", "55"], "decision": "term", "term": "Tumor" },
      {
        "sample_type": "tissue",
        "values": ["3", "56"],
        "decision": "no_term",
        "about": "Benign tumour: calling it Tumor would assert a malignancy the biobank did not record."
      }
    ]
  }
}
```

**The top level:**

| property | | what it is |
|---|---|---|
| `$schema` | optional | The relative path to the JSON Schema the uploader embeds (`src/Uploader/Uploader.Infrastructure/MappingFiles/mapping-file.schema.json`), so an editor checks the file as it is written. The uploader never reads it. |
| `format_version` | required | Exactly `1`. The uploader reads one version and refuses any other. |
| `source` | required | Which source's values the file maps, as lowercase letters and digits in words joined by single hyphens (`mmci`). Recorded with every run. |
| `fields` | required | An object keyed by field name - the catalogue table and column as EMX2 spells them, exactly as the unmapped list writes `field` (`Personal.genderAtBirth`) - each holding a list of entries. Only the [16 looked-up fields](#the-fields) are allowed, and a field with no entries may be left out. |

**An entry:**

| property | | what it is |
|---|---|---|
| `sample_type` | on the four material-code fields only | `tissue`, `serum` or `genome`: the sample type the codes in `values` came with. Required on `Material.materialType`, `Material.pathologicalState`, `Biospecimens.biospecimenForm` and `Biospecimens.storageConditions`; refused on every other field. |
| `values` | required | A non-empty list of the values the entry answers, as the source serves them. Each is a non-empty string with no whitespace around it. |
| `decision` | required | `term` - the values mean `term` - or `no_term` - the values have no term, on purpose. |
| `term` | with `term`; refused with `no_term` | The term, spelled exactly as the field's live term list spells it, character for character. |
| `about` | with `no_term`; optional with `term` | Why: free text for the people who read and review the file. Never read at runtime. |

No other property is allowed anywhere - a misspelled one, or a `label` copied from the unmapped list,
fails the load rather than being ignored.

**The key** is the field and the value, plus the sample type on the four material-code fields: one
material code means a different material on a different sample type (`PS` is whole blood with DNA
stabiliser as a genome sample), and says something different in each of its four columns. The
uploader's code decides each field's key, and the JSON Schema states it. Adding a context key to a
field is one change: the code computes it, the schema requires it on that field, and the file's
entries carry it.

**Matching** is exact: the served value is trimmed of surrounding whitespace and then compared
case-sensitively with the entry's values, so `Female` does not match `female`, and there are no
wildcards - a code no entry lists is not found, whatever its sample type. Every spelling a source
serves has to be listed, and the unmapped list shows each spelling it has not seen as it is served. A
value appears at most once per field and sample type, across all of that field's entries.

**The format version** stays `1` while only we write the file, and the format and the file change in
the same pull request. Once the approval tool consumes the format, only a change that makes an
existing file fail, or mean something else, bumps it - the extraction file's rule.

## Load checks

`MappingFileParser` (`Uploader.Infrastructure/MappingFiles/`) checks the bytes in three passes and
reports **every** problem, each with the path to where it sits, so a broken file is fixed in one go:

1. **JSON.** Text that is not JSON, or an object with a property written twice, is refused. A byte
   order mark is read past; the hash is still of the bytes on disk.
2. **The format version**, before the shape, so a file written for another version gets one clear
   reason: `format_version is 2, but the uploader reads format version 1`.
3. **The JSON Schema** (`mapping-file.schema.json`, embedded, checked with JsonSchema.Net): the shape
   above, with no unknown properties anywhere, `source`'s pattern, only the 16 looked-up fields,
   `sample_type` required or refused per field and one of its three values, `decision` one of its two,
   `term` and `about` per decision, `values` non-empty with no empty value and no whitespace around
   one. Each problem reads `<path> does not fit the mapping file's JSON Schema: <reason>`:

   ```
   fields.Biospecimens.availability does not fit the mapping file's JSON Schema: the uploader does not look this field up, so it takes no entries
   fields.Personal.genderAtBirth[0].sample_type does not fit the mapping file's JSON Schema: only the four material-code fields key on a sample type
   fields.Material.materialType[2] does not fit the mapping file's JSON Schema: it needs 'sample_type'
   fields.Personal.genderAtBirth[1].term does not fit the mapping file's JSON Schema: only a term entry takes it
   fields.Personal.primaryAffiliatedInstitute[0].values[0] does not fit the mapping file's JSON Schema: 'MOU ' has whitespace around it, and a served value is trimmed before it is compared
   ```

4. **Duplicates**, which a schema cannot see: a value listed twice under one field and sample type,
   within an entry or across entries -
   `fields.Material.pathologicalState[1].values[0]: '53' is already listed under Material.pathologicalState for tissue, at fields.Material.pathologicalState[0].values[1]`.

Terms are **not** checked against the live lists at load: the lists are the catalogue's, they can
change between syncs, and a term that is not live is reported value by value at resolution, where the
warning names the entry that answered it.

`MappingFileCheckTests` has a test per check; `MmciMappingFileTests` loads the repository's own file
and checks that its `$schema` is the embedded schema.

## The fields

A field is a catalogue table and column as EMX2 spells them in a GraphQL mutation. A run reads the
live term list of all 18 fields the uploader fills (`OntologyFields.All`); the mapping file takes
entries for the 16 it looks up (`OntologyFields.LookedUp`) - all but availability and the sequencing
method, which it computes.

| field | raw value | from | key |
|---|---|---|---|
| `Personal.genderAtBirth` | the sex (`female`, `male`) | biobank `sex` | value |
| `Personal.primaryAffiliatedInstitute` | the biobank code (`MOU`, `BBM`) | biobank `biobank` | value |
| `Clinical.diagnosis` | each ICD-10 code without the dot (`C504`) | every non-genome sample's and every diagnostic specimen's `diagnosis` | value |
| `Material.materialType` | the material code (`1`, `53`, `SD`, `PK`) | sample `material_type` | `sample_type` + value |
| `Material.pathologicalState` | the material code | sample `material_type` | `sample_type` + value |
| `Biospecimens.biospecimenForm` | the material code | sample `material_type` | `sample_type` + value |
| `Biospecimens.storageConditions` | the material code | sample `material_type` | `sample_type` + value |
| `Biospecimens.managingBiobank` | the biobank code (`MOU`, `BBM`) | the patient's `biobank` | value |
| `Biospecimens.availability` | `Depleted` or `Available`, computed | sample `available_samples_no` | not looked up |
| `SamplePreparation.libraryPreparationKit` | the kit name (`KAPA HyperPlus Kit`) | run-sample's `library.library_prep_kit` | value |
| `SamplePreparation.targetEnrichmentKit` | the kit name (`KAPA HyperChoice`) | run-sample's `library.target_enrichment_kit` | value |
| `SamplePreparation.fullySequencedGenes` | each starred gene symbol, star and all (`BRCA1*`) | run-sample's `library.genes` | value |
| `SamplePreparation.partiallySequencedGenes` | each unstarred gene symbol (`TP53`) | run-sample's `library.genes` | value |
| `Sequencing.sequencingPlatform` | the platform (`Illumina`) | sequencing run's `platform` | value |
| `Sequencing.sequencingInstrumentModel` | the instrument serial (`NB552710`), listed instrument by instrument | sequencing run's `instrument_id` | value |
| `Sequencing.sequencingMethod` | `Illumina Sequencing`, a constant | computed (`SequencingMapping.SequencingMethod`) | not looked up |
| `Analysis.dataFormatsStored` | each file role (`vcf_filtered`, `bam_index`) | analysis `file_roles` | value |
| `Analysis.referenceGenomeUsed` | the build (`GRCh37`, `hg19`, `v37`) | analysis `reference_genome` | value |

**The material code's sample type** is the biobank's (`tissue`, `serum`, `genome`), carried as
`TermContext.Material`, which holds the key and nothing else. **The biobank API's
`material_type_label`** (`Malignant tumour (RNAlater)`, or null for a code the API does not know) is a
hint (`TermHints.Material`): it travels with an unmapped value for whoever maps a code without the
biobank's code book to hand, onto the unmapped list and its warning, but nothing is ever looked up by
it, so a reworded label never changes a key - and an entry has no place for it.

**Availability is computed, not mapped**: `Depleted` at zero units left, `Available` otherwise
(`CatalogueSampleMapper`). The export says only whether anything is left, so it is our code's to work
out rather than a translation, but the result still goes through the live-term check - a catalogue
that drops one of the two terms shows it as unmapped instead of rejecting the row.

**The sequencing method is computed, not mapped**: the source has no method field (the sample sheet's
`assay` names a kit or an index set), and every MMCI run is Illumina sequencing by synthesis, so it is
the constant `Illumina Sequencing` (`SequencingMapping`). Like availability, it still goes through
the live-term check.

**The gene star is placement, not translation.** The libraries table stars a gene whose coding
regions are all covered (`Genes (*all coding regions covered)`) and the sequencing API keeps the star
in the symbol. `CatalogueSequencingMapper` reads the star only to place the symbol: starred into
`fullySequencedGenes`, the rest into `partiallySequencedGenes`. The symbol reaches the resolver as
served, and taking the star off is a code rule's job - so a starred gene nobody can resolve is reported
as `BRCA1*`, under the list it was placed in.

## The code rules

Two answers are computed rather than listed: the term is already in the value and only its spelling
needs fixing, and listing them would mean listing every code there is. `CodeRules`
(`Uploader.Application/Mapping/Ontology/`) applies them after the mapping file has had no answer, so an
entry overrides a rule for the values it lists:

| field | rule | not found |
|---|---|---|
| `Clinical.diagnosis` | the ICD-10 dot: trimmed, and a four-character code gets its dot (`C504` -> `C50.4`) | a code the rule hands back unchanged - already the ontology's spelling, or five characters with no rule for where the dot goes |
| `SamplePreparation.fullySequencedGenes`, `partiallySequencedGenes` | the gene star comes off (`BRCA1*` -> `BRCA1`); a stray star with no symbol (`*`) is "no term" | a symbol with no star to take off |

They are the rules the uploader always had, moved unchanged out of the C# stand-in the file replaced,
and `CodeRulesTests` keeps every answer they gave.

The instrument serial used to be a third rule, naming the model from the serial's prefix (`NB55` ->
`Illumina NextSeq 550`). It is an entry per instrument instead: which model a serial is has to be
known rather than read off the value - the mapping file's job, and in time the approval tool's - and
production serves only eight serials. A new instrument is reported on the unmapped list rather than
guessed from its prefix.

## MMCI's mapping file

`mapping-files/mmci.json` carries the hand-written rules the uploader used before it, as entries,
with every value spelled as production serves it: no published row changes. `MmciMappingFileTests`
pins each answer below through the real resolver - an edit that changes a published answer fails
there and has to change the expectation on purpose.

**Single values:**

| field | term | "no term" |
|---|---|---|
| `Personal.genderAtBirth` | `female` -> `assigned female at birth`, `male` -> `assigned male at birth` (GSSO) | - |
| `Personal.primaryAffiliatedInstitute`, `Biospecimens.managingBiobank` | `MOU`/`MMCI` -> `Masaryk Memorial Cancer Institute`, `BBM` -> `Bank of Biological Material, Masaryk Memorial Cancer Institute` | - |
| `Sequencing.sequencingPlatform` | `Illumina`/`Ion Torrent`/`PacBio` -> `Illumina platform`/`Ion Torrent platform`/`PacBio platform` | - |
| `Sequencing.sequencingInstrumentModel` | `M02340`/`M06090` -> `MiSeq`, `NB501229`/`NS500448`/`NS500595` -> `NextSeq 500`, `NB551307`/`NB551575`/`NB552710` -> `Illumina NextSeq 550` | - |
| `Analysis.dataFormatsStored` | `fastq` -> `FASTQ`, `bam` -> `BAM`, `bam_index` -> `BAI`, `vcf`/`vcf_filtered` -> `VCF`, `coverage_report`/`summary_report`/`variant_report` -> `PDF` | `other` (the sequencing API's escape hatch for an artifact it does not recognise: it says nothing about the encoding) |
| `Analysis.referenceGenomeUsed` | `hg19`/`v37` -> `GRCh37`, `hg38`/`v38` -> `GRCh38` | - |

`GRCh37` and `GRCh38` need no entry: they are live terms. The reference build has two spellings from
one source - NextGENe writes it only inside its reference path (`Human_v37p10_dbsnp135`); today's MMCI
reader translates that to `GRCh37`, while an extraction file picks out `v37` - and both resolve to the
same term.

**Material codes**, every code in the biobank's code book per sample type, on each of the four
fields:

| sample type | codes | `Material.materialType` | `Material.pathologicalState` | `Biospecimens.biospecimenForm` | `Biospecimens.storageConditions` |
|---|---|---|---|---|---|
| tissue | `1`, `2` (malignant tumour, metastasis) | `Solid Tissue Specimen` | `Tumor` | `Frozen Tissue` | `Cryotube 1–2mL Programmable freezing to <-135°C` |
| tissue | `3` (benign tumour) | `Solid Tissue Specimen` | no term | `Frozen Tissue` | `Cryotube 1–2mL …` |
| tissue | `4` (healthy tissue) | `Solid Tissue Specimen` | `Normal` | `Frozen Tissue` | `Cryotube 1–2mL …` |
| tissue | `5` (premalignant tissue) | `Solid Tissue Specimen` | no term | `Frozen Tissue` | `Cryotube 1–2mL …` |
| tissue | `7` (mononuclear cells) | `Peripheral Blood` | no term | no term | `Cryotube 1–2mL …` |
| tissue | `53`, `55` (the tumours in RNAlater) | `Solid Tissue Specimen` | `Tumor` | `Frozen Tissue` | no term |
| tissue | `54` (healthy, RNAlater) | `Solid Tissue Specimen` | `Normal` | `Frozen Tissue` | no term |
| tissue | `56` (benign, RNAlater) | `Solid Tissue Specimen` | no term | `Frozen Tissue` | no term |
| serum | `C`, `K`, `L`, `PD`, `SD`, `T` | `Peripheral Blood` | no term | `Serum or Plasma` | `Cryotube 1–2mL …` |
| serum | `S` | `Peripheral Blood` | no term | `Serum or Plasma` | not found |
| serum | `PR` (primary cell cultures) | no term | no term | no term | `Cryotube 1–2mL …` |
| genome | `PK` | `Peripheral Blood` | no term | `Whole Blood` | `PP tube 0.5–2mL (-35) to (-18)°C` |
| genome | `PS` (whole blood with DNA stabiliser) | `Peripheral Blood` | no term | `Whole Blood` | not found |
| genome | `gD` | `Peripheral Blood` | no term | `Blood DNA` | `PP tube 0.5–2mL (-35) to (-18)°C` |

Each "no term" is a documented deliberate empty, its reason in the entry's `about`: the ontology has
no honest term for it (benign tissue is not `Tumor`; a blood draw records no pathological state;
mononuclear cells and cell cultures are not a listed form; the previous uploader named no tube for
RNAlater tissue). Serum `S` and genome `PS` have no storage entry at all, because nobody has named a
tube for them: genome `PS` is a real production code, so every run reports its storage condition
once.

**Production values.** The values production served on 2026-12-10, from a read-only distinct-values
query the maintainer ran against the biobank and sequencing databases (#176), and what they resolve
to:

| field | values served | answer |
|---|---|---|
| sex | `female`, `male` | an entry each |
| biobank code | `MOU` | an entry, on both institute fields |
| tissue codes | `1`, `2`, `3`, `4`, `53`, `54`, `55`, `56` | entries on all four material fields |
| serum codes | `C`, `K`, `SD` | entries on all four |
| genome codes | `PK`, `PS` | entries on all four but `PS`'s storage |
| platform | `Illumina` | an entry |
| instrument serial | `M02340`, `M06090`, `NB501229`, `NB551307`, `NB551575`, `NB552710`, `NS500448`, `NS500595` | an entry each |
| reference genome | `GRCh37` | a live term |
| file role | `bam`, `bam_index`, `coverage_report`, `summary_report`, `variant_report`, `vcf`, `vcf_filtered` | an entry each |
| library preparation kit | `Accel Amplicon Custom Core Kit`, `KAPA HyperPlus Kit`, `TruSight Oncology 500 Assay` | unmapped |
| target enrichment kit | `Accel Amplicon Custom Core Kit`, `KAPA HyperChoice`, `TruSight Oncology Enrichment by Illumina` | unmapped |

The kits are the one place today's values do not resolve: the uploader never had a rule for them,
none of them is a term of the catalogue's lists, and each run reports them. An entry for them, or the
terms appearing in the catalogue, publishes them on the next run.

## Adding a mapping

A value on the unmapped list becomes a published term in five steps.

1. **Find the value** on the unmapped list, on the uploader's host (port 8003 is published on
   loopback only):

   ```bash
   curl -s http://127.0.0.1:8003/admin/ontology/unmapped
   ```

   ```json
   {
     "field": "Biospecimens.storageConditions",
     "value": "PS",
     "context": { "sample_type": "genome" },
     "hints": { "label": "Whole blood with DNA stabiliser" },
     "count": 412,
     "first_seen_at": "2026-11-23T02:00:04.117+00:00"
   }
   ```

   The sync's warning log says the same, and whether an entry or a code rule already answered a term
   that is not live - in which case the fix is that entry's `term`, or an entry that overrides the
   rule.

2. **Copy its `field`, `context` and `value` into an entry** in `mapping-files/mmci.json`: `field`
   names the list the entry goes in, `context`'s `sample_type` becomes the entry's `sample_type`, and
   `value` goes into `values` exactly as served. `hints` are for reading only. Pick the term from the
   field's term list in the catalogue, spelled exactly as it is there - or decide there is none, and
   say why:

   ```json
   "Biospecimens.storageConditions": [
     …,
     {
       "sample_type": "genome",
       "values": ["PS"],
       "decision": "term",
       "term": "PP tube 0.5–2mL (-35) to (-18)°C",
       "about": "Stored like the other genome blood tubes."
     }
   ]
   ```

   When an entry with the same answer already exists for that field and sample type, add the value to
   its `values` instead. A value may be listed only once per field and sample type.

3. **Check it** locally: `dotnet test tests/Uploader.IntegrationTests` loads the repository's file and
   reports every problem with its path, and `MmciMappingFileTests` fails if the edit changed an answer
   it pins - change that expectation in the same pull request if the change is meant. Add the new
   answer there too, so it stays put.

4. **Open a pull request.** The file changes only through pull requests, so every mapping is
   reviewed, and its history is the file's.

5. **Pull it on the uploader's host** after the merge (`git pull` in the checkout
   `compose.uploader.yml` runs from). No restart or rebuild: the next sync reads the file afresh,
   resolves the value, re-sends every row that held it (the row changed, so its fingerprint did), and
   drops it from the unmapped list once a run every source answered has finished.
   `GET /admin/sync`'s `last_run.mapping_file_hash` changes to the new file's sha256 - the way to tell
   which file a run used.

## Unmapped values

An unmapped value is the field, the value as served, and its context - its key, the mapping file's
own - with its hints beside the key, never an identifier or a record. Values are collected per patient
while that patient's payloads are built, and kept only if the patient is upload-eligible: data of a
patient without consent never leaves the uploader, not even as an unmapped value. Each distinct value -
by key, whatever its hints - is logged once per run, as a warning that says why it went unmapped
(`No term for Biospecimens.storageConditions 'PS' (sampleType: genome, label: Whole blood with DNA
stabiliser): it is not a live term and neither the mapping file nor a code rule has an answer for it`).

### The unmapped list

At the end of a run its misses are written to the uploader's `unmapped_value` table
(`IUnmappedValueRepository`, `SqlUnmappedValueRepository`), one row per field, value and context - for
a material code field + value + sample type - with:

- **the label**, the biobank API's `material_type_label` for a material code, in a column of its own
  beside the key: a hint, never part of it, so a run that meets a code under a reworded label updates
  its row rather than adding one. Within a run, a value keeps the label of the first row that held it.
- **`count`**, the number of catalogue rows in the run whose field held the value. A row counts once
  even when its array field holds the value twice: two samples of one patient with the same diagnosis
  are one `Clinical` row, and two files of one role are one `Analysis` row. The resolver does this by
  resolving each distinct element of an array once.
- **`first_seen_at`**, when a run first met the value, kept for as long as the value stays on the list.
- **the last run** (`LastRunId`) that met it, whose count `count` is.

How the run writes it depends on whether it heard from every source:

- **A run every source answered** - for every patient, the biobank, sequencing, WSI and radiology
  sources that are deployed - met every value there is, so it **replaces** the list: a value it did
  not meet has left the sources, or has been mapped, and drops off; one still present keeps its
  `first_seen_at`. That holds even when the run met no value at all, which empties the list. A patient
  the run skipped as unreadable or invalid has no rows in it - the run deletes that patient from the
  catalogue as missing - so its values are not counted either, and the list keeps matching what the
  catalogue holds.
- **A run a source did not answer** for some patient - unreachable, or answering something
  unreadable - **only adds and updates**: the values that source would have served are hidden, not
  gone, so a sequencing outage does not empty the sequencing entries while the student's job reads
  them.
- **A run that stops before its first patient** (the study, the term lists, the mapping file or the
  patient list could not be had) met nothing and leaves the list as it was.

The context is stored as one JSON column holding the keys that are set (`{}` for none,
`{"sampleType":"genome"}` for a material code): it is part of the key and only ever read back whole.
The label is its own nullable column, outside the key.

Before [#175](https://github.com/BBMRI-cz/data-catalogue-upload/issues/175) the label was stored
inside the context, and so inside the key. The migration that moved it out (`AddUnmappedValueLabel`)
empties `unmapped_value` rather than mix the two keys: the list is empty from the deploy until the
next run, which refills it - wholly once a run every source answered - and `first_seen_at` starts
over.

### `GET /admin/ontology/unmapped`

Serves the list as the ontology-mapping student's input:

```json
[
  {
    "field": "Biospecimens.storageConditions",
    "value": "PS",
    "context": { "sample_type": "genome" },
    "hints": { "label": "Whole blood with DNA stabiliser" },
    "count": 412,
    "first_seen_at": "2026-11-23T02:00:04.117+00:00"
  },
  {
    "field": "SamplePreparation.libraryPreparationKit",
    "value": "KAPA HyperPlus Kit",
    "context": {},
    "hints": {},
    "count": 2075,
    "first_seen_at": "2026-11-23T02:00:04.117+00:00"
  }
]
```

Items are sorted by field, then by count, descending, so within each term list the values most rows
hold come first; ties go by value. **`context` is the key and `hints` are not**: copy `field`,
`value` and `context` into a mapping-file entry as they are, and only read `hints`. Each holds only
the keys that are set - `context` a material code's `sample_type`, `hints` its `label` when the
biobank API knows one - and is `{}` otherwise; more hints can be added later without touching any
key. It is read from the table, so it answers between runs and before the first one (`[]`). Like
`/admin/sync` it is on the uploader's port 8003, which is published on loopback only.

**The run summary** counts the distinct values a run left unmapped - by field, value and context, the
same values it logs a warning for - as `Unmapped`, stored in `sync_run` and served as `unmapped` in
`GET /admin/sync`'s `last_run`.

## The gateway's safety net

`Emx2Schema` still drops an ontology value that is not a term on its way out, with a warning, so a
bad value costs one column rather than the row. Every field the uploader fills is resolved now, so a
value only reaches it holding a live term; the net is there for a field added to a payload without
being added to `OntologyFields`.

It checks against the same lists the resolver was built from - one read per run, held until the run
ends - so it does not notice a term removed from the ontology during a run. The catalogue rejects that
row and the run counts it as failed; the next run reads fresh lists, leaves the value out, records it
as unmapped and sends the row.

## What comes next

The approval tool will be a second `IMappingFileProvider`: one that fetches the approved file, reuses
`MappingFileParser`, and falls back to the last version the uploader loaded when the tool is down -
never to an older one, because a file missing approved entries leaves their fields out and a save
replaces the whole row. Pushing the unmapped list to it belongs there too, since
`/admin/ontology/unmapped` is loopback-only. None of that exists yet, for Tool 1 either; both tools
should get it together once the approval tool's API exists.

## Rollout

The first run after the patient's fields moved to the resolver re-sent, once, the patients carrying
any of the 26 five-character diagnosis codes, now without them. Published content did not change,
because the gateway already dropped those codes. Moving the sample's fields re-sent nothing. Moving
the sequencing's fields re-sent, once, every sequencing payload that carried a value the gateway was
dropping - above all the preparations with `KAPA HyperPlus Kit` (2,075) or
`TruSight Oncology 500 Assay` (2,038), now without them - and every one whose panel listed its genes
out of alphabetical order. That also fixed the kit re-send bug: a raw kit name used to be
fingerprinted and then dropped, so a term arriving for it later never re-sent the preparation.

**Moving to the mapping file re-sends nothing.** Every production value resolves as it did, and three
deliberate behaviour changes affect no value production serves: matching is case-sensitive, so every
served spelling has to be listed (production serves one spelling of each); there are no wildcards,
so a material code no entry lists is unmapped on all four material fields instead of taking its
sample type's default material type and form; and an instrument serial no entry lists is unmapped
instead of named from its prefix. After deploying, check that the first sync's
`uploaded` count is `0` and that `GET /admin/sync` serves the new `mapping_file_hash`
([`deployment.md`](deployment.md)).
