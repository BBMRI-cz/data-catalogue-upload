# Extraction: reading a source through an extraction file

A source API stores what a source holds, but how it read that source used to be written in C#: biobank_api
knew one format, MMCI's weekly XML exports, through a hand-written XML reader. The **extraction engine**
replaces that code with a file. An approved **extraction file** says, for every column the API stores,
where the value comes from in the source and how the source spells it; the engine reads the data files
that way and hands back plain records. A new biobank, or a change in MMCI's export format, then means a
new or changed file, not a new reader.

The work is tracked in #131. This document grows with it, and is the reference for what the Tool 1
tools (the LLM that proposes an extraction file and the tool a human approves it in) must produce. So
far it covers:

- [The engine](#the-engine) - the shared library, its one entry point and where it may be used.
- [The target schema](#the-target-schema) - what an API publishes about the columns it stores.
- [The extraction file](#the-extraction-file) - how a source is read: its format version, its file
  kinds, its tables and a line per column.
- [Child tables and joins](#child-tables-and-joins) - how a child table is tied to its parent: `nested`,
  read inside each parent record with its parent keys filled by the engine, or `by_key`, read on its own
  and attached through the target schema's foreign key.
- [Repeats](#repeats) - how a record that recurs across data files is read, `once` or `accumulate`; how
  biobank_api folds a patient's weekly exports; and the consent rule it applies either way.
- [Load checks](#load-checks) - what a file must pass, against its own JSON Schema and the target
  schema, before any data file is opened.
- [The `xml` reader](#the-xml-reader) - records and values as XPaths.
- [Decoding](#decoding) - how selected text becomes a column's value, and when it fails its record.
- [What an extraction returns](#what-an-extraction-returns) - records, per-record errors, and the errors
  that stop it.
- [Running the engine in biobank_api](#running-the-engine-in-biobank_api) - `BIOBANK_EXTRACTION_FILE`,
  and what biobank_api does with the records.
- [The gap list](#the-gap-list) - what an extraction file left undone, recorded with its hash on every
  engine ingest and served at `GET /admin/extraction/gaps`.
- [MMCI's extraction file](#mmcis-extraction-file) - the hand-written file for MMCI's weekly exports.
- [The parity run](#the-parity-run) - how the engine was compared with the XML reader it replaced, over
  MMCI's whole archive, before that reader was deleted.

The engine reads a top-level table and the child tables under it - for biobank_api, the patient with
their samples and specimens - and a patient recurring across MMCI's weekly exports is folded
([Repeats](#repeats)). It is biobank_api's only reader: [the parity run](#the-parity-run) (#139) found it
reading MMCI's whole archive exactly as the XML reader it replaced, which was then deleted.

## The engine

The engine is one library project, [`src/ExtractionEngine`](../src/ExtractionEngine), with its own
unit tests in `tests/ExtractionEngine.UnitTests`. It is the one exception to "no shared project between
the services", and the exception is narrow:

- **It has no domain.** It knows tables, columns, types and keys, never patients or samples. Each API
  turns the engine's records into its own aggregates through its own `Create(...)` factories.
- **It is referenced only from an API's Infrastructure.** Today that is `BiobankApi.Infrastructure` and
  `SequencingApi.Infrastructure`.
  No Domain, Application, Web or Host project references it, so the services' domains stay as
  decoupled as before.
- **Its only dependencies are ErrorOr and JsonSchema.Net** (with JsonPointer.Net, the pointer type
  JsonSchema.Net reports in), through central package management; JsonSchema.Net checks an extraction file
  against its [JSON Schema](#the-json-schema). No EF Core, no ASP.NET, no Mediator, and no reference to any
  service. `EngineDependencyTests` fails the build if that changes.

The engine has **one entry point**, `Extractor.Extract(file, schema, dataDirectory, cancellationToken)`.
It takes a loaded extraction file, the API's target schema and the directory the data files sit in, and
returns `ErrorOr<ExtractionResult>` - the top-level records as trees, the records that failed, the gap
list, and the extraction file's hash and source ([What an extraction returns](#what-an-extraction-returns)). Its public
surface is that entry point, what it takes and returns, the file port that supplies the extraction file,
and the target schema parser:

| Public type | What it is |
|-------------|------------|
| `Extractor` | The entry point, `Extract`. |
| `ExtractionFile` | A loaded extraction file: its text and the sha256 of its bytes, built only by `ExtractionFile.FromBytes`, so the hash always belongs to the text. |
| `IExtractionFileProvider` | **The file port**: where an API gets the extraction file, loaded once per ingest. `Load()` returns the file or why it cannot be had. |
| `ExtractionFileOnDisk` | The port's stand-in until the approval tool exists: the file at a path on disk. |
| `ExtractionResult`, `ExtractedRecord`, `RecordError`, `GapList`, `EmptyColumn`, `RepeatStrategy` | What `Extract` returns. |
| `TargetSchema` (`Parse`), `SchemaTable`, `SchemaField`, `SchemaForeignKey`, `FieldType` | The target schema and its parser. |

Everything else - the extraction file parser, the readers, decoding - is `internal`, and
`EngineSurfaceTests` fails the build if a type is made public by accident. Its core is pure: only the
file port's stand-in and the readers touch the disk.

## The target schema

Each API publishes what it stores as a **target schema**: its tables, their columns and types, a
one-sentence description of each column, which columns are required, which values a column allows,
and the keys that tie the tables together. It is the *target* of an extraction - the source's data
goes in, and the extraction file says how it lands in these tables - so it is what an extraction file
is written against and checked against, and what the Tool 1 student's tools read to learn what an API
needs. It mirrors the database but is not its schema: no surrogate ids, snake_case names, Frictionless
types rather than SQL ones, and descriptions, categories and a version the database does not have.

The target schema is in [Frictionless Table Schema v2](https://datapackage.org/standard/table-schema/),
so the LLM tool and ordinary Python tooling read it without learning a format of ours. It is a JSON
file embedded in the API's Infrastructure, loaded when the host starts - a target schema that does not
load stops the host before it serves anything - and served unchanged:

```bash
curl http://localhost:8001/admin/extraction/schema    # biobank_api's target schema, byte for byte
curl http://localhost:8002/admin/extraction/schema    # sequencing_api's
```

The endpoint describes columns, never patients, and is bound like the other admin endpoints.

### The wrapper

Table Schema describes one table. An API has several, so the file is a thin wrapper of ours around
them:

```json
{
  "name": "biobank-api",
  "version": 1,
  "tables": {
    "patient": { "$schema": "https://datapackage.org/profiles/2.0/tableschema.json", "fields": [ ... ] },
    "tissue_sample": { "$schema": "https://datapackage.org/profiles/2.0/tableschema.json", "fields": [ ... ] }
  }
}
```

- `name` names the target schema, and `version` (a positive whole number) versions it. An extraction
  file names the target schema it was written for as `name@version` (`biobank-api@1`), and the engine
  refuses one written for another version ([Load checks](#load-checks)), so a target schema change cannot
  silently invalidate an approved extraction file. Bump `version` with any change to a table, column, type, key, `required` or
  categories; a description-only edit keeps it.
- `tables` maps each table name to a standard Table Schema. The name is the key, not a property of the
  table, so each table stays exactly the standard.

Frictionless's Data Package format would name the tables for us, but it requires each one to point at
actual data, and the target schema holds none.

### `$schema`

Every table declares

```json
"$schema": "https://datapackage.org/profiles/2.0/tableschema.json"
```

and the engine refuses any other value, and a table without one. The standard reads a table without
`$schema` as version 1, and version 1 has neither the `list` type nor `categories`, both of which the
target schemas need.

### What the engine reads

The engine reads the properties below and refuses every other one, at every level, as a load error. A
property it ignored would be a promise the engine does not keep: a `format`, an `enum` constraint or a
`missingValues` that looked enforced but was not. The file is ours, so a test catches it the day it is
added.

| Where | Property | Meaning |
|-------|----------|---------|
| table | `$schema` | Must be the v2 profile above. |
| table | `fields` | The columns, in order; at least one. |
| table | `primaryKey` | The columns that identify a row, as one name or a list. Optional. |
| table | `foreignKeys` | Columns referencing another table: `{"fields": ..., "reference": {"resource": <table>, "fields": ...}}`. A reference without `resource` is to the same table, as the standard says. |
| field | `name` | The column's name, unique in its table. |
| field | `type` | One of the [supported types](#types). A field without a type is `any` to the standard, which is not supported. |
| field | `itemType` | A `list`'s item type; only `string`, which is also the standard's default. |
| field | `description` | One sentence saying what the column holds. |
| field | `constraints.required` | `true` when a row cannot leave the column empty. `required` is the only constraint read. |
| field | `categories` | On a `string` only: the values the column allows, as a non-empty list of strings. [Decoding](#decoding) accepts a listed value regardless of case, and keeps it as the target schema spells it. |

### Types

| Type | Holds |
|------|-------|
| `string` | Text, kept as the source spells it. With `categories`, only one of the listed values. |
| `integer` | A whole number, with an optional sign. |
| `number` | A decimal number, with an optional sign. |
| `boolean` | `true` or `false`. |
| `date` | A calendar date. |
| `datetime` | A date with a time of day. |
| `list` | **A list of strings**, with `itemType` `string`. |

A `list` is **not** a delimited string. Table Schema v2 also lets a list be one value split on a
`delimiter`; the engine does not, and refuses `delimiter`. A list column is filled from every node an
extraction file's selector matches - each `<Number>` under `<AccessionNumbers>` becomes one item - and
any other column takes the first match. An empty list is a list with no values, so biobank-api marks
no list column `required` (its pin test holds it to that; the engine does not forbid it).

Every other type in the standard (`time`, `year`, `object`, `any`, ...) is a load error, as
is a list of anything but strings. Each arrives with the first source that needs it.

### Load errors

The engine reports every problem in a target schema at once, each with the path to where it sits
(`tables.patient.fields[3]`), as an `ErrorOr` validation error:

| Code | Raised for |
|------|------------|
| `Schema.InvalidJson` | Text that is not JSON, or an object that repeats a property (two tables of one name). |
| `Schema.Invalid` | A missing or malformed `name`, `version`, `tables` or `fields`; a field without a name, or repeating one; a `description` that is not text or a `required` that is not `true`/`false`. |
| `Schema.TableSchemaVersion` | A table whose `$schema` is missing or is not the v2 profile. |
| `Schema.UnsupportedType` | A type the engine does not decode, a missing type, or a list of anything but strings. |
| `Schema.UnsupportedProperty` | A property the engine does not read; `itemType` on a non-list; `categories` on anything but a string, or not as a list of strings. |
| `Schema.InvalidKey` | A primary or foreign key naming a column or table the target schema does not have, or pairing a different number of columns on its two sides. |

### biobank_api's target schema: `biobank-api`, version 1

The file is
[`BiobankApi.Infrastructure/Extraction/biobank-api.schema.json`](../src/BiobankApi/BiobankApi.Infrastructure/Extraction/biobank-api.schema.json).
It has five tables:

| Table | Primary key | Foreign key |
|-------|-------------|-------------|
| `patient` | `patient_id` | - |
| `tissue_sample` | none | `patient_id` -> `patient.patient_id` |
| `serum_sample` | none | `patient_id` -> `patient.patient_id` |
| `genome_sample` | none | `patient_id` -> `patient.patient_id` |
| `diagnostic_specimen` | none | `patient_id` -> `patient.patient_id` |

- **Every column is there as the database stores it**, named in snake_case (`PTnm` is `p_tnm`), with
  its type and a one-sentence description. Surrogate ids, which the database generates, are left out,
  and so is `ingest_run`, which records what an ingest did rather than what a source holds.
- **The sample and specimen tables have no primary key**, because one sample id spans several rows -
  one per biopsy × predictive number.
- **The child tables' `patient_id` is the foreign key to their patient.** Read `nested`, as MMCI's file
  reads them, the engine fills it from the patient record a sample was read under
  ([Child tables and joins](#child-tables-and-joins)), so the extraction file has no line for it - the load
  checks refuse one.
- **`sex` and `retrieved` carry `categories`** that mirror the domain enums `Sex` (`male`, `female`) and
  `Retrieved` (`operational`, `unknown`).
- **A column is `required` exactly when the database cannot leave it empty**: `patient_id`, and each
  child table's `sample_id`, `patient_id` and, for the three sample tables, `material_type`.

`ExtractionSchemaPinTests` pins the file to the EF Core model and the two enums: every table and
column by name and type, the keys, `required` and the categories. A column added, renamed, retyped or
made optional fails there until the target schema says so too - change the target schema in the same
pull request, and bump its version.

### sequencing_api's target schema: `sequencing-api`, version 1

The file is
[`SequencingApi.Infrastructure/Extraction/sequencing-api.schema.json`](../src/SequencingApi/SequencingApi.Infrastructure/Extraction/sequencing-api.schema.json).
It mirrors the six tables sequencing_api stores (#152):

| Table | Primary key | Foreign key |
|-------|-------------|-------------|
| `sequencing_run` | `run_id` | - |
| `run_sample` | `run_id`, `pseudonymized_predictive_number` | `run_id` -> `sequencing_run.run_id` |
| `analysis` | `run_id`, `pseudonymized_predictive_number` | both -> `run_sample` |
| `quality_metrics` | `run_id`, `pseudonymized_predictive_number` | both -> `analysis` |
| `library` | none | - |
| `predictive_mapping` | `pseudonymized_predictive_number` | - |

- **Every column is there as the database stores it**, in snake_case with its type and a one-sentence
  description, **but the four the API computes**: `run_sample.library_id` (the library matcher's link),
  `library.library_id` (the key a library makes from its name and start date - so `library` has no
  primary key), `predictive_mapping.normalized_predictive_number` (a predictive number's lookup form)
  and `analysis.file_roles`. `ingest_run` is left out, as in `biobank-api`.
- **`analysis.file_names` lists the files an analysis left**, as read, relative to its folder
  (`p0001.bam`, `Reports/p0001_Coverage_Curve_Report1.txt`). sequencing_api computes `file_roles` from
  them with its own rules, so a source states what it holds and never what a file is for.
- **`run_sample`, `analysis` and `quality_metrics` are children**, each of the table above it, so an
  extraction file says how each joins its parent. `nested`, the engine fills its parent keys (`run_id`,
  then `run_id` and `pseudonymized_predictive_number`) from the record it was read under; `run_sample` may
  instead join `sequencing_run` `by_key`, while `analysis` and `quality_metrics`, whose parents are child
  tables themselves, can only be nested. `library` and `predictive_mapping` are top-level tables.
- **It is the first target schema with `number` columns**: the run's `percentage_q30`,
  `percentage_clusters_passing_filter`, `cluster_density` and `estimated_yield`, and `median_read_depth`.
- **`cluster_count_passing_filter` is stored in 64 bits but published as `integer`**, which the engine
  decodes into 32: an extraction file reading a count past 2,147,483,647 would fail that run's record.
  MMCI's MiSeq and NextSeq counts fit; a higher-throughput source needs the engine's `integer` widened
  first.
- **No column carries `categories`**: no stored column is an enum. The one domain enum, `FileRole`,
  reaches the database only through the computed `file_roles`.
- **A column is `required` exactly when the database cannot leave it empty**: the keys, a run-sample's
  pseudonym, an analysis's `pipeline_name`, a library's `name` and a mapping entry's `predictive_number`.

sequencing_api publishes the schema ahead of reading through the engine: its MMCI reader still fills the
tables, and the extraction file that will replace it is written against this schema.
`ExtractionSchemaPinTests` pins it to the EF Core model and the domain's enums as biobank_api's pins
`biobank-api`, with the four computed columns named in the test.

## The extraction file

An extraction file says how one source is read: which data files, and for each target schema column
where its value comes from and how the source spells it. **It never holds data**, so it is reviewed once
per source, and the same files always give the same records. It is JSON:

```json
{
  "format_version": 1,
  "source": "mmci",
  "schema": "biobank-api@1",
  "files": {
    "exports": {
      "reader": "xml",
      "name": "*.xml",
      "order": "file-name",
      "namespaces": { "bbm": "http://www.bbmri.cz/schemas/biobank/data" }
    }
  },
  "tables": {
    "patient": {
      "record": { "file": "exports", "select": "/bbm:patient" },
      "columns": {
        "patient_id": { "decision": "mapped", "select": "@id", "about": "The id attribute of <patient>." },
        "birth_month": { "decision": "mapped", "select": "@month", "match": "^(?:--)?([+-]?[0-9]+)$" },
        "accession_numbers": { "decision": "mapped", "select": "bbm:AccessionNumbers/bbm:Number" }
      }
    },
    "tissue_sample": {
      "record": { "join": "nested", "select": "bbm:LTS/bbm:tissue" },
      "columns": {
        "sample_id": { "decision": "mapped", "select": "@sampleId" },
        "biopsy": { "decision": "mapped", "select": "@biopsy", "null_values": ["-"] }
      }
    }
  }
}
```

| Field | Holds |
|-------|-------|
| `format_version` | The version of this format the file is written in: `1`, the only one the engine reads ([The format version](#the-format-version)). |
| `source` | The source the file reads, such as `mmci`: lowercase letters and digits, in words joined by single hyphens (`mou-2`, not `MOU`, `mou_2` or `-mou`), so the run log and the gap list name it the same way everywhere. The result carries it, and the run log's [gap list](#the-gap-list) names it, to say where records came from. |
| `schema` | The target schema the file was written for, as `name@version` (`biobank-api@1`). |
| `files` | A map from a **file kind**'s name to how its data files are found and read: `{reader, name, order, namespaces}`. |
| `tables` | A map from a target schema table to how its records are read: `{record, repeats, columns}`. |

### The format version

`format_version` is required, and the engine reads exactly one version, `1`. A file without it fails its
[JSON Schema](#the-json-schema) check; a file with any other value - `2`, `"1"`, `null` - fails at once with
`ExtractionFile.FormatVersion` (`format_version is 2, but this engine reads format version 1`), and is not
checked against this version's shape, since another version may have another.

The version stays `1` until the format is handed to the Tool 1 student. After that, only a change that makes
an existing file fail, or mean something else, bumps it; a change no existing file notices - a new reader, a
new optional property - keeps it.

### File kinds

`files` maps each **file kind** - a set of data files one reader reads, such as MMCI's weekly exports - to:

| Field | Holds |
|-------|-------|
| `reader` | The reader that reads the file kind's data files. Only `xml` exists ([The `xml` reader](#the-xml-reader)); each other reader comes with the first source that needs it. |
| `name` | A glob relative to the data directory - the API's own setting, never a path in the file, so one extraction file works on every host. Directories are separated by `/`; `*` and `?` are the wildcards, in the file name only (`exports/*.xml`, not `*/data.xml`); a glob may not be absolute or hold `.`, `..` or an empty segment. Files are matched regardless of case (MMCI's are `.XML` on the biobank host) and not in subdirectories. |
| `order` | The order the data files are read in. The only order, and the default, is `file-name`: by path relative to the data directory, compared ordinally. MMCI's file names begin with the export date, so this is oldest first. |
| `namespaces` | The prefixes the file kind's XPaths use, as a map from prefix to namespace URI. XPath 1.0 has no default namespace, so an export in one still needs a prefix: `bbm:patient`, not `patient`. |

### Tables

`tables` maps a target schema table to:

- `record` - where its records are:
  - `file` names the file kind they are read from - for a top-level table, and for a child table joined
    `by_key`;
  - `select` is an XPath that finds them: in each data file of that file kind, or, for a child table
    joined `nested`, relative to each record of its parent. Each element it matches is one record;
  - `join` says how a [child table](#child-tables-and-joins) is tied to its parent, `nested` or `by_key`.
    Every child table says which, and a top-level table says neither.
- `repeats` - how a top-level record that recurs across data files is read: `once` (the default) or
  `accumulate` ([Repeats](#repeats)). Only a top-level table takes it.
- `columns` - a **line** per column.

### Lines

Each line is one column's decision:

| `decision` | Meaning | Other fields |
|------------|---------|--------------|
| `mapped` | The source has the value, and the line says where. | `select` (required): an XPath relative to the record. `null_values` (optional): placeholders that mean "no value", such as `["-"]`. `match` (optional): a regular expression that narrows the value ([Decoding](#decoding)). |
| `no_source` | The source has no such value. The column is left empty. | none |

Any line may carry `about`, one sentence telling a reviewer where the value comes from. The engine ignores
it. A column with no line at all is *undecided*, which is not the same as `no_source`: it is also left
empty, and the [gap list](#the-gap-list) names it.

## Child tables and joins

A target schema table with a **foreign key to another table is a child of that table**: its records belong
to the parent's records, and the result returns them under the parent they belong to. The target schema
says which table is whose child - the extraction file does not - so biobank-api's `tissue_sample`,
`serum_sample`, `genome_sample` and `diagnostic_specimen`, each with a foreign key to `patient`, come back
under the patient they belong to. A table without a foreign key to another table is a **top-level table**,
read from a file kind. A foreign key to the table itself does not make it a child.

What the extraction file says is **how** a child is tied to its parent - its `record.join`, which every
child table states and no top-level table may. There is no default:

| `join` | The child is read | Its parent keys |
|--------|-------------------|-----------------|
| `nested` | Inside each parent record: its `select` is evaluated with each parent record as its context, from the parent's file kind, so its `record` names no `file`. | Filled by the engine from the parent record. |
| `by_key` | On its own: from the file kind its `record.file` names, its `select` evaluated in each of that kind's data files, as a top-level table's is. | Read by lines of its own, like any other column, and matched against the parent's primary key. |

Either way **the result has the same shape**: a by-key child comes back under its parent exactly as a
nested one does, so an API binds its records without knowing how the source laid them out. Only its
`DataFile` differs, since every record names the data file it was read from.

### `nested`

- **The `select` is relative to the parent record**: `bbm:LTS/bbm:tissue` under a `<patient>` finds that
  patient's tissue samples and no one else's.
- **The engine fills every parent key** - each column of a foreign key to the parent - with the value of
  the column it references in the parent record it was read under. A sample's `patient_id` is the
  `patient_id` of the patient it sat in, so which patient a record belongs to is never left to a selector.
  The [load checks](#load-checks) refuse a line for a parent key, `mapped` or `no_source`.
- **Children nest**: a nested child can have nested children of its own, each read relative to its
  parent's records and keyed from them, as deep as the target schema's foreign keys go.

### `by_key`

For a source that keeps a child in files of its own - a CSV of samples beside a CSV of patients - a
by-key child is read on its own and attached to its parent through the target schema's foreign key:

- **Which column points where is the target schema's `foreignKeys`**, never the extraction file's. The
  child maps its key columns with lines of its own, like any other column, and each must be `mapped`: a
  child without its key is attached to no record, so the load checks require a line for it even where the
  target schema does not.
- **It is attached under the parent record whose primary key its foreign key holds**, in file order: by the
  file kind's order, then by the order its records sit in each data file. A key of several columns is
  matched column by column through the foreign key's pairs, whatever order either side lists them in.
- **The parent's key must name one record.** The load checks refuse a by-key child whose parent:
  - repeats `accumulate`, where one key names a copy in every data file;
  - has no primary key;
  - is a child table itself - a by-key child joins a top-level table, whose `repeats: once` is what makes
    its key name one record;
  - is referenced by a foreign key on anything but its whole primary key, or by more than one.
- **A child whose key matches no parent record is a record error of its own**, naming its data file and
  the key it holds - `pet.person_id`, `'P9' matches no person record`, or `is empty, so it matches no person
  record` - and, for a key of several columns, each of them: `key day '2024-05-02', ward 'A' matches no stay
  record`. The other records are unaffected. A data file of the child's that does not parse is one error,
  as a top-level table's is.
- **A child attached under a record goes with it.** A parent that fails, or whose key `once` refuses as
  read twice, takes its by-key children with it, without an error of their own.
- **It may have nested children**, read under each of its records from its own data files.

### Either way

- **A child record's failure is its top-level record's.** A value that does not decode anywhere under a
  top-level record - in a nested child or an attached by-key one - fails that record whole, with everything
  under it: no half-read patient is ever returned. The error names the column with its table,
  `tissue_sample.cut_time`, and a by-key child's adds its data file, which the parent's error does not name:
  `'old' is not an integer (in pets/1.xml)` ([What an extraction returns](#what-an-extraction-returns)).
- **A child table is refused** when the file does not map its parent table (or that table is not read
  itself), and when the target schema gives it foreign keys to more than one other table: a record has one
  parent.

### What an extraction file does not do

**Records are linked by a declared key or not at all.** An extraction file has no way to tie one record to
another by anything but a foreign key the target schema declares - no matching on a value's text, no
lookup in a third file, no rule that picks the likeliest parent. Linking of that kind is the API's, in C#,
behind its own tests: sequencing_api's `MmciPanelMatcher`, which links a run-sample to a library from the
text of its parameters file or its run's experiment name and date, stays outside the format, and so does
anything like it.

## Repeats

A source may list one record in several data files: MMCI writes every patient into every weekly export.
A top-level table's `repeats` says how the engine reads such a record. Records are told apart by the
table's **primary key** in the target schema - `patient_id` for biobank-api's `patient`:

| `repeats` | What the engine returns |
|-----------|-------------------------|
| `once` (the default) | Each key at most once. A key read from more than one record - in several data files, or twice in one - is **one error**, and **none of its copies** is returned: the engine never guesses which copy is right. |
| `accumulate` | Every record, copies included, in file order, for the API to fold. |

- **The `once` error** is a `RecordError` against the data file of the key's first copy, in that copy's
  place among the errors. A one-column key is its `Column`, and the reason gives its value and the data
  files its copies came from: `person_id`, `'P1' appears in 2 records (a.xml, b.xml), and person repeats
  once, so none of them is read`. A key of several columns has no `Column`, and the reason names each:
  `key ward 'A', day '2024-05-01' appears in 2 records (...)`.
- **A copy that failed still counts.** A record with a value that does not decode is still a copy of its
  key, so its own error gives way to the one for the key.
- **A record without a key is never a copy.** One whose key is empty, or does not decode, stands alone,
  and so does every record of a table without a primary key: there is nothing to group them on.
- **Only a top-level table repeats.** A child record belongs to its parent's, nested or by key; a child
  table that declares `repeats` is refused when the file loads.

The result's `Repeats` says how each top-level table repeats - `RepeatStrategy.Once` or
`RepeatStrategy.Accumulate`, `Once` where the file declares nothing - so the API knows whether it has
copies to fold. The engine folds nothing itself: what a fold keeps is the API's to say.

### biobank_api: the fold and the consent rule

`ExtractionPatientSource` binds the `patient` records by the strategy the result gives for `patient`:

- **`accumulate`**, MMCI's. Each record is one export's copy of a patient, which `PatientRecordBinder` binds
  on its own. A patient's copies are then folded by `PatientExportHistory`, the export history the XML
  reader folded with, unchanged:
  - the header (consent, sex, birth date and the patient's accession numbers) comes from the newest file;
  - samples are gathered per sample type + sample id, the newest listing of a sample replacing all its
    older rows;
  - specimens are gathered per sample id;
  - a newest `consent="false"` clears all clinical data;
  - patients come out in the order they were first seen.

  A copy that fails to bind is reported against its data file and left out of the fold, so the patient
  keeps the header of their last copy that bound.
- **`once`**. Each record is a whole patient, read from one export and bound on its own.

**The consent rule.** A finished patient whose consent is false keeps no samples, specimens or accession
numbers, under either strategy, so a withdrawn consent reaches the uploader however the source was read.
Under `accumulate` the export history applies it to the folded patient. Under `once` the binder applies it
before the final `PatientAggregate.Create(...)`, and does not bind the patient's samples and specimens at
all, so nothing the domain would refuse in them can keep the patient from being withdrawn. Only a value
the engine cannot decode still fails a withdrawn patient's record, as it fails any: the engine knows
nothing of consent.

One behaviour of the XML reader is kept. Each export is bound on its own before the fold, so a **newest
file with `consent="false"` that still lists samples fails as a record** - the domain refuses a patient
without consent who carries clinical data - instead of withdrawing the patient, who keeps their older
files' header and samples. MMCI does not write such a file: [the parity run](#the-parity-run) found no
export with `consent="false"` that lists a sample, a specimen or an accession number.

## Load checks

A broken extraction file is caught when it loads, before any data file is opened: `Extract` returns an
error rather than an extraction of nothing, and biobank_api's ingest fails with every reason in its run
log ([Running the engine in biobank_api](#running-the-engine-in-biobank_api)). The checks run in two stages, and each reports every
problem it finds at once, each with the path to where it sits (`tables.patient.columns.sex`).

### The JSON Schema

First, the file's **shape**, against the extraction file's own JSON Schema,
[`src/ExtractionEngine/Files/extraction-file.schema.json`](../src/ExtractionEngine/Files/extraction-file.schema.json)
(JSON Schema 2020-12, embedded in the engine and checked with JsonSchema.Net). It is the same for every
API, and a tool that writes extraction files can check its output against it. It holds:

- **The shape**: `format_version`, `source`, `schema`, `files` and `tables` there and nothing else; at
  least one file kind and one table; each file kind a non-empty `reader` and `name`, and `order` and
  `namespaces` (prefix to URI, none empty) if given; each table a `record` with a `select`, and a `file`
  and a `join` if given, and `columns`. **No property the format does not have**, at any level - a misspelt
  `null_value` would otherwise be dropped without a word, and the line read without its hint. That holds
  the format's former names too: `inputs`, a file kind's `files`, `record.input` and `record.path` each
  fail as a property the format does not have.
- **`format_version`**: `1` ([The format version](#the-format-version)). A file of another version stops
  before this check.
- **`source`**: lowercase letters and digits, in words joined by single hyphens -
  `^[a-z0-9]+(-[a-z0-9]+)*$`.
- **`schema`**: of the form `name@version` - `^[^@\s]+@[1-9][0-9]*$`.
- **`decision`**: `mapped` or `no_source`. A `mapped` line needs a `select`; a `no_source` line takes no
  `select`, `null_values` or `match`.
- **`repeats`**: `once` or `accumulate`.
- **`join`**: `nested` or `by_key`.
- **`null_values`**: a list of distinct values, each non-empty and without surrounding whitespace -
  values are trimmed before they are compared, so `" - "` could never be matched.

A file of the wrong shape stops here: the checks after it need a file of the right shape to read.

### The target schema

Then what the file **says**, against the API's target schema, together with what the engine can run:

| Check | Fails when |
|-------|------------|
| Version | `schema` names any target schema but the API's own `name@version` - another version or another name. |
| Tables and columns | A table the target schema does not have, or a column its table does not have. |
| Required columns | A column the target schema marks `required` has no line, or a `no_source` one, in a table the file maps. A table the file does not map is not checked. |
| Parent keys | A nested child's parent key - a column of its foreign key to its parent, such as a sample's `patient_id` - has a line of any kind: the engine fills it from the parent record. A by-key child's has no `mapped` line: it is the key the child is joined on ([Child tables and joins](#child-tables-and-joins)). |
| Hints that fit | A `null_values` entry the line would otherwise read as a value of its column, through its `match` and the column's type: `false` on a `boolean`, `0` on an `integer`, `2020-01-01` on a `date`, `Male` on a `string` whose categories list `male`. A placeholder must be something the column cannot hold, or it would empty a real value. A plain `string` or a `list` holds any text, so its null values are left to the reviewer. |
| Joins | A child table without a `join`, or a top-level table with one. A `nested` child whose `record` names a `file`. A `by_key` child whose `record` names no `file`; whose parent repeats `accumulate`, has no primary key or is a child table itself; or whose foreign key to its parent references anything but the parent's whole primary key, or is one of several. |
| Child tables | A child table that declares `repeats` (its records belong to its parent's); whose parent table the file does not map, or does not read; or with foreign keys to more than one other table. |
| Reader | A `reader` or `order` the engine does not have; a `name` glob it cannot use; a namespace XML reserves (the `xml` and `xmlns` prefixes, and their namespaces); a top-level table whose `record` names no `file`, or a file kind `files` does not declare. |
| Selectors and patterns | A `select` or `record.select` that does not compile as an XPath, or uses a prefix its file kind does not declare; a `match` that is not a regular expression. |

Each has its code in [What an extraction returns](#what-an-extraction-returns).

## The `xml` reader

The `xml` reader reads each data file as one XML document:

- **A record is each element the table's `record.select` matches**, an XPath 1.0: over the whole document
  for a top-level table (`/bbm:patient`) or a `by_key` child, and with each parent record as the context for
  a `nested` child (`bbm:LTS/bbm:tissue`, `.//bbm:diagnosisMaterial`). A file can hold any number of records, including
  none, and a parent record any number of children.
- **A value is what the line's `select` matches**, an XPath relative to the record: an attribute
  (`@id`), a child element (`bbm:materialType`), a deeper path (`bbm:AccessionNumbers/bbm:Number`) or
  anything else XPath 1.0 selects. An element's value is its text.
- **Several matching nodes fill a `list` column with all of them, and any other column with the first.**
  No match leaves the column empty.
- Prefixes resolve against the file kind's `namespaces`.

A data file that is not well-formed XML fails as a whole: it is one [record error](#what-an-extraction-returns)
naming the file, with the parser's message as the reason, and the other files are read on.

## Decoding

The text a line selects becomes its column's value in four steps, in this order:

1. **Trim** surrounding whitespace. An empty value is null.
2. **`null_values`**: a value listed there (compared exactly, after trimming) is null.
3. **`match`**: a .NET regular expression, matched anywhere in the value unless anchored. The first
   capture group is kept, or the whole match when the pattern has no group; keeping nothing leaves no
   value. A value it does not match fails.
4. **The column's type**:

| Type | Accepts | Becomes |
|------|---------|---------|
| `string` | Anything, kept as spelled (inner whitespace too). | a `string` |
| `string` with `categories` | A listed value in any case: `Male` and `MALE` are `male`. Anything else fails. | the value as the target schema lists it |
| `integer` | A whole number in invariant culture, with an optional sign: `42`, `+42`, `-3`. Not `4.0`, `1,000` or one past 32 bits. | an `int` |
| `number` | A decimal number in invariant culture, with an optional sign and, for a fraction, a decimal point: `3.5`, `-0.25`, `+42`, `.5`. Not `3,5`, `1,000.5`, `1e3`, `NaN` or `Infinity`. | a `double` |
| `boolean` | `true` or `false`, in any case. | a `bool` |
| `date` | A date, parsed as biobank_api's former XML reader parsed a date and time (.NET's lenient invariant-culture parse), then refused if it carries a time of day - a rule that reader never needed, having no date-only column. | a `DateOnly` |
| `datetime` | A date with or without a time of day, parsed the same way; a date alone is midnight. An offset (`Z`, `+01:00`) is converted to the host's local time, as the XML reader did. | a `DateTime` |
| `list` | Each selected node goes through steps 1-3 on its own; empty and null items are dropped. | a list of strings, empty when nothing is left |

A null value skips step 4: the column is empty. **There are no value maps**: nothing in an extraction
file can change what a value means, so a source that spells sex `M` cannot be read into `male` - that
translation is the uploader's (Tool 2's) job, not the source API's.

**A value that fails to decode fails its whole top-level record**, whether it is the record's own or a
child record's under it. None of the record's values are returned, nor any record under it, and the
failure names the data file, the column and why: `'M' is not one of male, female`,
`'July' does not match ^(?:--)?([+-]?[0-9]+)$`, `'4.0' is not an integer`.

## What an extraction returns

`Extractor.Extract` returns an `ExtractionResult`:

- **`Records`** - the top-level records that decoded, as trees: each `ExtractedRecord` has its `Table`,
  its `DataFile` (relative to the data directory), `Values` holding every column of the table by name,
  and its `Children` - the records of its child tables, nested or by key alike, table by table in the
  order the extraction file lists them, each table's in the order they were read. A column the file has no
  line for, or a `no_source` one, is null - or an empty list; a child's parent keys hold its parent's
  values. A by-key child's `DataFile` is its own. Typed
  getters (`GetString`, `GetInteger`, `GetNumber`, `GetBoolean`, `GetDate`, `GetDateTime`, `GetList`) read a value
  back.
- **`Errors`** - one `RecordError` per top-level record that failed, one per key a `once` table read
  more than once ([Repeats](#repeats)), and one per by-key child that matched no parent record
  ([`by_key`](#by_key)): the `DataFile`, the `Column` whose value failed, and the `Reason`.
  A child record's column is named with its table (`tissue_sample.cut_time`), the top-level record's
  without (`sex`). `Column` is null when the failure is not one column's - a file that is not XML, or
  several columns failing at once, whose reason then names each (`sex: ...; tissue_sample.cut_time: ...`).
- **`Source`** and **`FileHash`** - the extraction file's `source` and the sha256 of its bytes.
- **`Gaps`** - the [gap list](#the-gap-list): `Undecided`, the target schema's columns the file has no
  line for, and `FoundNothing`, an `EmptyColumn` (`Column`, `Records`, `Empty`) for each mapped line that
  found no value in any record of its table.
- **`Repeats`** - how each top-level table repeats, `RepeatStrategy.Once` or `RepeatStrategy.Accumulate`
  ([Repeats](#repeats)), so the API knows whether `Records` holds copies to fold.

It returns an **error** instead - and nothing has been read - only when the extraction cannot run at all:
an extraction file that cannot be had or used, or data files that are not there, which is what the XML
reader treats as a failed ingest (a missing export directory, no exports in it):

| Code | Raised for |
|------|------------|
| `ExtractionFile.Missing` | The file port's stand-in: no file at the configured path. |
| `ExtractionFile.Unreadable` | The file port's stand-in: the file is there but cannot be read. |
| `ExtractionFile.InvalidJson` | Text that is not JSON, or an object that repeats a property. |
| `ExtractionFile.FormatVersion` | A `format_version` other than `1`. |
| `ExtractionFile.Invalid` | Anything that does not fit [the JSON Schema](#the-json-schema), reported as `<path> does not fit the extraction file's JSON Schema: <reason>`; a `name` glob the engine cannot use; a namespace XML reserves; a top-level table's or a by-key child's `record` naming no `file`, or one `files` does not declare; a child table without a `join`, or a top-level table with one; a nested child's `record` naming a `file`; a by-key child whose parent repeats `accumulate` or has no primary key; a child table declaring `repeats`; or a child table whose parent table the file does not map, or that is not read itself. |
| `ExtractionFile.SchemaVersion` | A `schema` other than the API's own `name@version`. |
| `ExtractionFile.UnknownTable`, `ExtractionFile.UnknownColumn` | A table or column the target schema does not have. |
| `ExtractionFile.RequiredColumnNotMapped` | A required column, or a by-key child's key, without a `mapped` line. |
| `ExtractionFile.EngineFilledColumn` | A line for a nested child's parent key, which the engine fills. |
| `ExtractionFile.HintDoesNotFit` | A null value the line would otherwise read as a value of its column. |
| `ExtractionFile.Unsupported` | A reader or order the engine does not have; a table with foreign keys to more than one other table; a by-key child joining a child table, or joined on anything but its parent's whole primary key, or through more than one foreign key. |
| `ExtractionFile.InvalidSelector` | An XPath that does not compile, or uses a prefix its file kind does not declare. |
| `ExtractionFile.InvalidMatch` | A `match` that is not a regular expression. |
| `Extraction.DirectoryMissing` | A file kind's directory - the data directory, or the directory part of its `name` - does not exist. |
| `Extraction.NoDataFiles` | No data file matches a file kind's `name`. |

Every file kind's data files are found before any is read, so a missing directory never leaves a run half
done.

## Running the engine in biobank_api

biobank_api reads its exports through one `IPatientExportSource`, the engine-backed
`ExtractionPatientSource`, registered by `AddExportSource` when the host starts:

| Setting | Meaning |
|---------|---------|
| `BIOBANK_EXTRACTION_FILE` | The path of the extraction file the engine runs. Required: without it, or with it blank, the host stops at startup, so a misconfigured deployment never runs an ingest. |
| `BIOBANK_DATA_PATH` | The data directory holding the exports, against which the extraction file's `name` globs resolve. |

```bash
BIOBANK_EXTRACTION_FILE=extraction-files/mmci.json \
BIOBANK_DATA_PATH=data/exports \
  dotnet run --project src/BiobankApi/BiobankApi.Web
```

`AddExportSource` is kept apart from `AddInfrastructure`, which registers the database, the repositories
and the target schema: only an ingest needs an extraction file, so only the export source asks for one.

Each ingest:

1. **Loads the extraction file** once, through the file port (`ExtractionFileOnDisk`). A configured file
   that is missing fails the ingest, and `GET /admin/ingest` shows why: `"failure": "extraction file not
   found: <path>"`. So does a file that fails its [load checks](#load-checks), before any export is read,
   with every check it failed and where, joined by `; `: `"failure": "schema names 'biobank-api@2', but
   this API reads biobank-api@1; tables.patient.columns.patient_id is required by the target schema, so it
   needs a mapped line; it has none"`.
2. **Runs the engine** over the export directory against biobank_api's embedded target schema.
3. **Binds each `patient` record** with the records read under it (`PatientRecordBinder`): each
   `tissue_sample`, `serum_sample` and `genome_sample` through its sample type's `Create(...)`, each
   `diagnostic_specimen` through `DiagnosticSpecimen.Create(...)`, then the patient through
   `PatientAggregate.Create(...)`. Every refused sample or specimen is kept and the patient fails naming
   each, so a patient the domain refuses fails with the domain's reasons (`freeze_time cannot precede
   cut_time`). Under `accumulate` it then folds each patient's copies with the export history, and under
   either strategy a patient without consent keeps no clinical data
   ([biobank_api: the fold and the consent rule](#biobank_api-the-fold-and-the-consent-rule)).
4. **Reports each failure** as an `ExportParseError` whose `source` is `extraction:<export path>`, whose
   `reference` is the data file, and whose `reason` is `column: reason` when one column failed
   (`sex: 'X' is not one of male, female`, `tissue_sample.cut_time: 'yesterday' is not a date and time`).
   A data file that is not well-formed XML is reported against it with the parser's own message.
5. **Reports the extraction** on the port's `ExportParseResult.Extraction` - the extraction file's hash, its
   `source` and the [gap list](#the-gap-list) - which the ingest writes to its run log as it finishes.

## The gap list

Every ingest that runs the engine records two things in its run log besides its counts and errors: the
**extraction file's hash**, so an operator can tell which extraction file produced the data, and a **gap
list** - what that file left undone. The gap list is Tool 1's to-do list, as the uploader's
[unmapped list](ontology-mapping.md) is Tool 2's.

| Kind | Holds | Known |
|------|-------|-------|
| `undecided` | Every target schema column the extraction file has no line for - neither `mapped` nor `no_source` - in the target schema's order, minus a child table's key to its parent (`tissue_sample.patient_id`): the engine fills a nested child's, and a by-key child's must be mapped for the file to load. | When the extraction file loads. |
| `found_nothing` | Each `mapped` line whose column got no value in any record of its table, as `{column, records, empty}`: how many records the table read, and how many left the column empty. | When the extraction ends. |

- **Columns are named `table.column`** (`tissue_sample.material_type`), since the list spans tables.
- **A record leaves a column empty** when its line found no value there: nothing matched, or only text
  that trimming, `null_values` or `match` left empty - for a list, no item. A value that fails to
  [decode](#decoding) is not empty, since the source had something there; its record still counts in
  `records`, and the failure is one of the run's errors.
- **A table that read no records lists nothing** in `found_nothing`: an empty table says nothing about
  its columns.
- **A child table counts every record read under any of its parents** - a sample under every patient -
  including those under a parent that failed; a by-key child counts every record it read, attached or not.
  One patient's sample with a value is enough to keep the column off the list.
- **Both lists follow the target schema's order**, table by table and column by column, whatever order
  the extraction file maps them in.
- **`no_source` is not a gap.** It is the decision that the source has no such value, so its column is in
  neither list.
- **The gap list never holds a value or an identifier** - column names and counts only - so it can be
  handed to the LLM tool.
- A line is in `found_nothing` only when *every* record left it empty, so its `empty` equals its `records`;
  a threshold ("most records") is not built.

This is what tells a source that changed its format from one that never had the data. Were MMCI's exports
to rename the `sex` attribute, `patient.sex` would turn up in `found_nothing` instead of the column going
quietly empty. MMCI's extraction file has a line for every column of every table, so its `undecided` is
empty.

### The run log

An engine ingest stores them in three tables beside `ingest_run`, written as it finishes. An ingest that
could not run at all writes none of them, and neither did an ingest through the XML reader that came
before the engine, whose runs may still be in the table.

| Table | One row per | Holds |
|-------|-------------|-------|
| `ingest_run_extraction` | engine ingest, keyed on the run (`IngestRunId`) | `FileHash`, the sha256 of the extraction file's bytes as lowercase hex, and `Source`, the extraction file's `source`. |
| `extraction_undecided_column` | entry of `undecided` | `Column`, as `table.column`. |
| `extraction_empty_column` | entry of `found_nothing` | `Column`, `Records` and `Empty`. |

The two gap tables hang off the extraction row (`IngestRunId`, cascading from `ingest_run`), and each row
has a zero-based `Position` that keeps the target schema's order, which a query cannot otherwise restore.
The extraction row, not the gap rows, is what marks an engine ingest: one that left no gaps has its row
and an empty gap list.

### The endpoints

`GET /admin/ingest` shows the hash on the last run, as `extraction_file_hash` (null under the XML
reader). Compare it with `sha256sum` of an extraction file to know which version produced the data:

```bash
curl http://localhost:8001/admin/ingest   # {"running": false, "last_run": {..., "extraction_file_hash": "9f86d0..."}}
```

`GET /admin/extraction/gaps` serves the gap list without starting a run, from the most recent **finished**
ingest that recorded one - so neither a later XML ingest, nor an ingest that failed, nor one still running
hides it:

```bash
curl http://localhost:8001/admin/extraction/gaps
```

```json
{
  "run_id": "6f1c2a0e-...",
  "finished_at": "2026-11-29T17:40:12.345+00:00",
  "source": "mmci",
  "file_hash": "9f86d0...",
  "undecided": ["tissue_sample.sample_id", "tissue_sample.material_type", "..."],
  "found_nothing": [{ "column": "patient.accession_numbers", "records": 1, "empty": 1 }]
}
```

It answers `404` until an ingest that ran the engine has finished. Like the other admin endpoints it is a
query, served wherever the API is, and it carries no patient data.

## MMCI's extraction file

MMCI's extraction file is [`extraction-files/mmci.json`](../extraction-files/mmci.json), in the top-level
folder for extraction files. It is written by hand, standing in for the LLM and approval tools until they
exist, and reviewed through pull requests. It is in format version 1, and has one file kind, `exports` - every
`*.xml` file in the export directory, by file name, in the `http://www.bbmri.cz/schemas/biobank/data`
namespace as `bbm` - and lines for the `patient` table and the four tables read under it. The `patient`
table:

| Column | Line |
|--------|------|
| `patient_id`, `biobank`, `consent`, `sex`, `birth_year` | The `id`, `biobank`, `consent`, `sex` and `year` attributes of `<patient>`. |
| `birth_month` | The `month` attribute, an `xs:gMonth` written `--MM`. `match` `^(?:--)?([+-]?[0-9]+)$` drops the leading `--` and keeps the number after it - as the XML reader did, a bare `7` included - leaving the range (1-12) to the domain. |
| `accession_numbers` | Each `<Number>` in the `<AccessionNumbers>` directly under `<patient>`. |

The child tables, each joined `nested` and read relative to its `<patient>`:

| Table | `record.select` | Lines |
|-------|---------------|-------|
| `tissue_sample` | `bbm:LTS/bbm:tissue` | The `sampleId`, `number` (`event_number`), `year` (`collection_year`), `biopsy` and `predictive_number` attributes; the `materialType`, `samplesNo`, `availableSamplesNo`, `diagnosis`, `pTNM`, `morphology`, `cutTime`, `freezeTime` and `retrieved` elements; each `<Number>` in its own `<AccessionNumbers>`. |
| `serum_sample` | `bbm:LTS/bbm:serum` | The same attributes, the same counts and accession numbers, and `materialType`, `diagnosis`, `takingDate` and `retrieved`. |
| `genome_sample` | `bbm:LTS/bbm:genome` | The same attributes, the same counts and accession numbers, and `materialType`, `takingDate` and `retrieved`. |
| `diagnostic_specimen` | `.//bbm:diagnosisMaterial` | The `sampleId`, `number` (`specimen_number`) and `year` attributes, and `materialType`, `diagnosis`, `takingDate` and `retrieved`. `<diagnosisMaterial>` sits under `<STS>` and occasionally under `<LTS>`, so it is found anywhere under the patient, as the XML reader found it. |

- **`patient` declares `"repeats": "accumulate"`**: every weekly export lists the patient again, with only
  the last ~60 days of samples and specimens, so biobank_api folds the copies with the export history
  ([Repeats](#repeats)).
- **`biopsy` and `predictive_number` carry `"null_values": ["-"]`**: MMCI writes `-` for "no biopsy" and
  "no predictive number", which the XML reader read as empty.
- **Every child table declares `"join": "nested"`**, and none has a line for `patient_id`: the engine
  fills it from the patient ([Child tables and joins](#child-tables-and-joins)). MMCI's exports hold each
  patient's samples inside the patient's element, so nothing needs `by_key`.
- Every other value is kept as MMCI writes it - material codes, ICD-10 diagnoses without a dot, pTNM as
  the pathologist wrote it - and `retrieved` is one of the target schema's categories in any case.

`ExtractionPatientSourceTests` runs it over the recorded test exports and checks every patient's header,
samples and specimens; each spelling of a birth month; how values are cleaned (padding, case, blank
accession numbers, `-`); and that a malformed export, a patient the domain refuses and a sample the domain
refuses are reported against their file with their reason. Over one patient's successive exports it checks
that aged-out samples are kept, the header comes from the newest file and a newer listing of a sample
replaces its older rows, and that a patient without consent keeps no clinical data - under `accumulate`,
and under `once` with the file's `repeats` switched, which also refuses a patient id read twice. Its
expected values are the ones the XML reader gave.

## The parity run

Before the XML reader was deleted, #139 compared it with the engine over MMCI's real archive, on the
biobank host. Two throwaway biobank_api instances, beside production, each with its own database on tmpfs,
ingested the whole archive read-only: one through the XML reader, one through the engine and
`extraction-files/mmci.json`. The comparison ran on the host and printed only table and column names,
counts and the kind of each difference, never a value or an identifier. Its report, with the counts, is on
#139.

- **The stored patients were equal** in all five tables, row for row, every column but the surrogate ids
  compared as a multiset.
- **Both ingests had the same counts and failed the same records for the same reasons.** The only
  difference was the `extraction:` source prefix. No value failed to decode, so the engine's own wording
  for that never came up.
- **The gap list had no `undecided` column.**
- **No export says `consent="false"` and still lists a sample, a specimen or an accession number**, so the
  record failure kept from the XML reader ([Repeats](#repeats)) never happens on MMCI's data.
- **Every export that parses has MMCI's `<patient>` as its root.** A data file in which `/bbm:patient`
  matches nothing - a renamed root element or namespace - would give no record and no error, where the XML
  reader read the root's attributes whatever its name; MMCI's archive has none. The exports that do not
  parse are empty files, which both readers reported the same way.
