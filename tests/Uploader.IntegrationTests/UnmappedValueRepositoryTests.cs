using Uploader.Application.Abstractions;
using Uploader.Application.Mapping;
using Uploader.Infrastructure.Persistence;
using Xunit;

namespace Uploader.IntegrationTests;

/// <summary>
/// The <c>unmapped_value</c> table is what <c>GET /admin/ontology/unmapped</c> serves, so it has to
/// hold the list as the runs left it: replaced by a run that heard from every source, merged into by
/// one that did not, and keeping the moment each value was first seen either way.
/// </summary>
public sealed class UnmappedValueRepositoryTests
{
    private static readonly DateTimeOffset FirstRun = new(2026, 11, 23, 2, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset SecondRun = FirstRun.AddDays(2);

    private static readonly UnmappedValue Sex = new(
        new(OntologyFields.GenderAtBirth, "x", TermContext.Empty), TermHints.Empty);
    private static readonly UnmappedValue Kit = new(
        new(OntologyFields.LibraryPreparationKit, "KAPA HyperPlus Kit", TermContext.Empty), TermHints.Empty);
    private static readonly UnmappedValue Code = new(
        new(OntologyFields.StorageConditions, "9", TermContext.Material("tissue")),
        TermHints.Material("Malignant tumour (RNAlater)"));

    private static Dictionary<UnmappedKey, UnmappedTally> Misses(params (UnmappedValue Miss, int Rows)[] misses) =>
        misses.ToDictionary(miss => miss.Miss.Key, miss => new UnmappedTally(miss.Miss.Hints, miss.Rows));

    private static async Task<List<UnmappedListEntry>> ReadAsync(SqliteDatabase db) =>
        [.. (await new SqlUnmappedValueRepository(db.NewContext(), TimeProvider.System).GetAllAsync(default))
            .OrderBy(entry => entry.Key.Field.ToString(), StringComparer.Ordinal)
            .ThenBy(entry => entry.Key.Value, StringComparer.Ordinal)];

    [Fact]
    public async Task BeforeTheFirstRunTheListIsEmpty()
    {
        using var db = new SqliteDatabase();

        Assert.Empty(await ReadAsync(db));
    }

    [Fact]
    public async Task AValueReadsBackWithItsContextHintsCountAndFirstSighting()
    {
        using var db = new SqliteDatabase();
        await new SqlUnmappedValueRepository(db.NewContext(), new SettableClock(FirstRun))
            .ReplaceAsync("run-1", Misses((Code, 3), (Sex, 2)), default);

        Assert.Equal(
            [
                new UnmappedListEntry(Code.Key, Code.Hints, 3, FirstRun),
                new UnmappedListEntry(Sex.Key, TermHints.Empty, 2, FirstRun),
            ],
            await ReadAsync(db));
    }

    /// <summary>
    /// A clean run's misses are the list: one still present takes the new count and keeps the moment
    /// it was first seen, so the student can tell a new value from a long-standing one, and one the run
    /// did not meet has left the sources and drops off.
    /// </summary>
    [Fact]
    public async Task AReplaceKeepsTheFirstSightingOfAValueStillPresentAndDropsTheRest()
    {
        using var db = new SqliteDatabase();
        await new SqlUnmappedValueRepository(db.NewContext(), new SettableClock(FirstRun))
            .ReplaceAsync("run-1", Misses((Sex, 2), (Kit, 5)), default);

        await new SqlUnmappedValueRepository(db.NewContext(), new SettableClock(SecondRun))
            .ReplaceAsync("run-2", Misses((Sex, 4), (Code, 1)), default);

        Assert.Equal(
            [
                new UnmappedListEntry(Code.Key, Code.Hints, 1, SecondRun),
                new UnmappedListEntry(Sex.Key, TermHints.Empty, 4, FirstRun),
            ],
            await ReadAsync(db));
    }

    [Fact]
    public async Task AReplaceWithNothingEmptiesTheList()
    {
        using var db = new SqliteDatabase();
        await new SqlUnmappedValueRepository(db.NewContext(), new SettableClock(FirstRun))
            .ReplaceAsync("run-1", Misses((Sex, 2)), default);

        await new SqlUnmappedValueRepository(db.NewContext(), new SettableClock(SecondRun))
            .ReplaceAsync("run-2", Misses(), default);

        Assert.Empty(await ReadAsync(db));
    }

    /// <summary>
    /// A run a source did not answer adds what it met and updates the counts of what it met again, but
    /// a value it did not meet may only have been hidden by the outage, so it stays as it was.
    /// </summary>
    [Fact]
    public async Task AMergeAddsAndUpdatesAndRemovesNothing()
    {
        using var db = new SqliteDatabase();
        await new SqlUnmappedValueRepository(db.NewContext(), new SettableClock(FirstRun))
            .ReplaceAsync("run-1", Misses((Sex, 2), (Kit, 5)), default);

        await new SqlUnmappedValueRepository(db.NewContext(), new SettableClock(SecondRun))
            .MergeAsync("run-2", Misses((Sex, 4), (Code, 1)), default);

        Assert.Equal(
            [
                new UnmappedListEntry(Code.Key, Code.Hints, 1, SecondRun),
                new UnmappedListEntry(Sex.Key, TermHints.Empty, 4, FirstRun),
                new UnmappedListEntry(Kit.Key, TermHints.Empty, 5, FirstRun),
            ],
            await ReadAsync(db));
    }

    /// <summary>
    /// The list is keyed as the mapping table is - field, value and the whole context, which for a
    /// material code is its sample type - so one code in two sample types, or in two fields, is two
    /// entries.
    /// </summary>
    [Fact]
    public async Task AValueIsKeyedOnItsFieldValueAndWholeContext()
    {
        using var db = new SqliteDatabase();
        var serum = Code with { Key = Code.Key with { Context = TermContext.Material("serum") } };
        var otherField = Code with { Key = Code.Key with { Field = OntologyFields.PathologicalState } };

        await new SqlUnmappedValueRepository(db.NewContext(), new SettableClock(FirstRun))
            .ReplaceAsync("run-1", Misses((Code, 1), (serum, 2), (otherField, 3)), default);

        var entries = await ReadAsync(db);
        Assert.Equal(
            [Code.Key, serum.Key, otherField.Key],
            new[] { 1, 2, 3 }.Select(count => entries.Single(entry => entry.Count == count).Key));
        Assert.Equal(3, entries.Count);
    }

    /// <summary>
    /// The biobank's label is a hint stored beside the key, not in it: a run that meets the code
    /// under a reworded label - or under none - updates the one entry, which keeps the moment it was
    /// first seen, rather than adding a second.
    /// </summary>
    [Theory]
    [InlineData("Malignant tumour, RNAlater")]
    [InlineData(null)]
    public async Task ARewordedLabelUpdatesTheEntryRatherThanAddingOne(string? label)
    {
        using var db = new SqliteDatabase();
        await new SqlUnmappedValueRepository(db.NewContext(), new SettableClock(FirstRun))
            .ReplaceAsync("run-1", Misses((Code, 3)), default);
        var reworded = Code with { Hints = TermHints.Material(label) };

        await new SqlUnmappedValueRepository(db.NewContext(), new SettableClock(SecondRun))
            .ReplaceAsync("run-2", Misses((reworded, 4)), default);

        Assert.Equal(
            [new UnmappedListEntry(Code.Key, TermHints.Material(label), 4, FirstRun)],
            await ReadAsync(db));
    }
}
