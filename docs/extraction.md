# Extraction: reading a source through an extraction file

A source API stores what a source holds, but how it reads that source is written in C#: biobank_api
knows one format, MMCI's weekly XML exports, through `XmlPatientReader`. The **extraction engine**
replaces that code with a file. An approved **extraction file** says, for every column the API stores,
where the value comes from in the source and how the source spells it; the engine reads the data files
that way and hands back plain records. A new biobank, or a change in MMCI's export format, then means a
new or changed file, not a new reader.

The work is tracked in #131. This document grows with it, and is the reference for what the Tool 1
tools (the LLM that proposes an extraction file and the tool a human approves it in) must produce. So
far it covers:

- [The engine](#the-engine) - the shared library and where it may be used.
- [The target schema](#the-target-schema) - what an API publishes about the columns it stores.

The extraction file format, decoding, repeats, the gap list, choosing the reader and the parity run
come with the tickets that build them. Until then biobank_api reads its exports with the XML reader
exactly as before.

## The engine

The engine is one library project, [`src/ExtractionEngine`](../src/ExtractionEngine), with its own
unit tests in `tests/ExtractionEngine.UnitTests`. It is the one exception to "no shared project between
the services", and the exception is narrow:

- **It has no domain.** It knows tables, columns, types and keys, never patients or samples. Each API
  turns the engine's records into its own aggregates through its own `Create(...)` factories.
- **It is referenced only from an API's Infrastructure.** Today that is `BiobankApi.Infrastructure`.
  No Domain, Application, Web or Host project references it, so the services' domains stay as
  decoupled as before.
- **Its only dependency is ErrorOr**, through central package management. No EF Core, no ASP.NET, no
  Mediator, and no reference to any service. `EngineDependencyTests` fails the build if that changes.

For now the engine parses target schemas and nothing else. Its public surface is `TargetSchema.Parse`
and the read-only model it returns (`TargetSchema`, `SchemaTable`, `SchemaField`, `SchemaForeignKey`,
`FieldType`); the parser behind it is internal.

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
  will refuse one written for another version, so a target schema change cannot silently invalidate an
  approved extraction file. Bump `version` with any change to a table, column, type, key, `required` or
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
| field | `categories` | On a `string` only: the values the column allows, as a non-empty list of strings. Decoding, which comes with the extraction file, will accept a listed value regardless of case. |

### Types

| Type | Holds |
|------|-------|
| `string` | Text, kept as the source spells it. With `categories`, only one of the listed values. |
| `integer` | A whole number, with an optional sign. |
| `boolean` | `true` or `false`. |
| `date` | A calendar date. |
| `datetime` | A date with a time of day. |
| `list` | **A list of strings**, with `itemType` `string`. |

A `list` is **not** a delimited string. Table Schema v2 also lets a list be one value split on a
`delimiter`; the engine does not, and refuses `delimiter`. A list column is filled from every node an
extraction file's selector matches - each `<Number>` under `<AccessionNumbers>` becomes one item - and
any other column takes the first match. An empty list is a list with no values, so biobank-api marks
no list column `required` (its pin test holds it to that; the engine does not forbid it).

Every other type in the standard (`number`, `time`, `year`, `object`, `any`, ...) is a load error, as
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
- **The child tables' `patient_id` is the foreign key to their patient.** The engine fills it from the
  patient record a sample was read under, so an extraction file never maps it.
- **`sex` and `retrieved` carry `categories`** that mirror the domain enums `Sex` (`male`, `female`) and
  `Retrieved` (`operational`, `unknown`).
- **A column is `required` exactly when the database cannot leave it empty**: `patient_id`, and each
  child table's `sample_id`, `patient_id` and, for the three sample tables, `material_type`.

`ExtractionSchemaPinTests` pins the file to the EF Core model and the two enums: every table and
column by name and type, the keys, `required` and the categories. A column added, renamed, retyped or
made optional fails there until the target schema says so too - change the target schema in the same
pull request, and bump its version.
