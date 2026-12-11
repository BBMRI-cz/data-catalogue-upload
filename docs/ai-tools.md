# AI tools

## Before

![Before: the source API reads the source data with a C# reader into its database. The uploader translates values with C# rules and saves them to the MOLGENIS EMX2 catalogue over GraphQL; unknown values are dropped.](ai-tools-diagrams/before.svg)

## Now

![Now: Tool 1, an AI model, reads the target schema, the source data and the gap list and writes the extraction file that the source API's extraction engine runs. Tool 2, an AI model, reads the unmapped list and the catalogue's live terms and writes the mapping file the uploader's term resolver reads.](ai-tools-diagrams/now.svg)

## Proposed

![Proposed: the same architecture with an approval application between the AI tools and the services. The gap list and the unmapped list are pushed to it as to-do lists, the AI tools propose files to it, a reviewer approves them, and the services take the approved files.](ai-tools-diagrams/proposed.svg)

## Inputs and outputs

### Tool 1 · AI attribute extraction

![Tool 1 reads the gap list and the target schema from the source API and the source data files, and writes the extraction file.](ai-tools-diagrams/tool-1.svg)

#### Gap list

**GET /admin/extraction/gaps · Source API**

```jsonc
{
  "run_id": "6f1c2a0e-...",
  "finished_at": "2026-11-29T17:40:12.345+00:00",
  "source": "mmci",
  "file_hash": "9f86d0...",
  "undecided": ["tissue_sample.sample_id", "tissue_sample.material_type", "..."],
  "found_nothing": [{ "column": "patient.accession_numbers", "records": 1, "empty": 1 }]
}
```

#### Extraction file

**extraction file · MMCI sequencing**

```jsonc
{
  "format_version": 1,
  "source": "mmci",
  "schema": "sequencing-api@1",
  "files": {
    "run_info":       { "reader": "xml",  "name": "RunInfo.xml" },
    "run_parameters": { "reader": "xml",  "name": "RunParameters.xml" },
    "analysis_log":   { "reader": "text", "name": "AnalysisLog.txt" },
    "libraries":      { "reader": "csv",  "name": "libraries/LibrariesV*.csv",
                        "delimiter": ";", "encoding": "windows-1250", "order": "file-name" },
    "mapping":        { "reader": "json", "name": "mapping-table/predictive.json" }
  },
  "tables": {
    "sequencing_run": {
      "record": { "folders": ["organised-runs/*/MiSEQ/*/*",
                             "organised-runs/*/NextSeq/*"] },
      "repeats": "once",
      "columns": {
        "run_id":         { "decision": "mapped", "folder_name": 0 },
        "instrument_id":  { "decision": "mapped", "first_of": [
                            { "file": "run_info", "select": "/RunInfo/Run/Instrument" },
                            { "file": "run_parameters", "select": "//ScannerID" } ] },
        "platform":       { "decision": "constant", "value": "Illumina" },
        "percentage_q30": { "decision": "mapped", "file": "analysis_log", "select": ">= Q30: ([\d.]+)%" },
        // …
      }
    },
    "run_sample": {
      "record": { "join": "nested", "folders": ["Samples/*"] },
      "columns": {
        "pseudonymized_predictive_number": { "decision": "mapped", "folder_name": 0 }, // …
      }
    },
    "library": {
      "record": { "file": "libraries" },
      "repeats": "accumulate",
      "columns": {
        "name":     { "decision": "mapped", "select": "Panel" },
        "pcr_free": { "decision": "mapped", "select": "PCR Free",
                      "map": { "PRAVDA": true, "NEPRAVDA": false } },
        // …
      }
    },
    "predictive_mapping": {
      "record": { "file": "mapping", "select": "$.predictive[*]" },
      "columns": {
        "predictive_number": { "decision": "mapped", "select": "$.predictive_number" }, // …
      }
    },
    // …
  }
}
```

#### Decision

| Property | Example | Means |
| --- | --- | --- |
| `mapped` | `"run_id": { "decision": "mapped", "folder_name": 0 }` | The value is read from the source |
| `no_source` | `"sex": { "decision": "no_source", "about": "This source does not record sex." }` | The source has no such value |
| `constant` | `"platform": { "decision": "constant", "value": "Illumina" }` | One value for every record |
| `when` | `{ "decision": "constant", "value": "Illumina", "when": { "folder_name": 1, "equals": ["MiSeq", "NextSeq"] } }` | The constant only where the test matches |
| `about` | `"about": "The sex attribute of <patient>, written male or female."` | One sentence for the reviewer |

#### Where the value is

| Property | Example | Means |
| --- | --- | --- |
| `select` | `"select": "Panel"` | In the record: XPath, CSV header, JSONPath or regex |
| `folder_name` | `"folder_name": 0` | The record folder's name; 1 is the folder above |
| `file + select` | `"file": "run_info", "select": "/RunInfo/Run/Instrument"` | A file inside the record folder |
| `file_names` | `"file_names": ["*", "Reports/*"]` | The names of the files in the folder |
| `first_of` | `"first_of": [{ "file": "run_info", "select": "/RunInfo/Run/Date" }, { "folder_name": 0, "match": "^(\d{6})_" }]` | Alternatives, tried in order |
| `record.folders` | `"record": { "folders": ["Samples/*"] }` | Each matching folder is one record |

#### How the source spells it

| Property | Example | Means |
| --- | --- | --- |
| `null_values` | `"null_values": ["None"]` | Placeholders that mean no value |
| `match` | `"match": "^(\d+)"` | Keep the first capture group |
| `map` | `"map": { "PRAVDA": true, "NEPRAVDA": false }` | Source spelling to the column's value |
| `split` | `"split": "[;,\s]*[^;,:]*:\s*\|[,;\s]+"` | Cut one cell into a list |
| `formats` | `"formats": ["d.M.yyyy"]` | Date patterns, tried in order |
| `decimal` | `"decimal": ","` | The decimal separator |

### Tool 2 · AI ontology mapping

![Tool 2 reads the uploader's unmapped list and the catalogue's live terms, and writes the mapping file.](ai-tools-diagrams/tool-2.svg)

#### Unmapped list

**GET /admin/ontology/unmapped · Uploader**

```jsonc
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

#### Mapping file

**mapping file · MMCI**

```jsonc
{
  "$schema": "../src/Uploader/Uploader.Infrastructure/MappingFiles/mapping-file.schema.json",
  "format_version": 1,
  "source": "mmci",
  "fields": {
    "Personal.genderAtBirth": [
      { "values": ["female"], "decision": "term", "term": "assigned female at birth" },
      { "values": ["male"],   "decision": "term", "term": "assigned male at birth" }
    ],
    "Material.materialType": [
      { "sample_type": "serum", "values": ["PR"], "decision": "no_term", "about": "A primary cell culture is grown, not collected from the patient." },
      // …
    ],
    // …
  }
}
```

#### Decision

| Property | Example | Means |
| --- | --- | --- |
| `term` | `{ "values": ["female"], "decision": "term", "term": "assigned female at birth" }` | The values mean this live term |
| `no_term` | `{ "sample_type": "serum", "values": ["PR"], "decision": "no_term", "about": "A primary cell culture is grown, not collected from the patient." }` | No term on purpose; about says why |
| `no entry` | — | Not decided yet; stays on the unmapped list |
