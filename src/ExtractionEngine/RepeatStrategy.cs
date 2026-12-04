namespace ExtractionEngine;

/// <summary>
/// How the records of a top-level table recur across data files - its <c>repeats</c> in the extraction
/// file. Only a top-level table has one: a child table is read under its parent's records. The result
/// reports it, so an API knows whether it has copies to fold.
/// </summary>
public enum RepeatStrategy
{
    /// <summary>
    /// <c>once</c>, the default: each record is read from one place. A key read more than once is one
    /// error, and none of its copies is returned.
    /// </summary>
    Once,

    /// <summary>
    /// <c>accumulate</c>: a record recurs across data files, and every copy is returned in file order, for
    /// the API to fold.
    /// </summary>
    Accumulate,
}
