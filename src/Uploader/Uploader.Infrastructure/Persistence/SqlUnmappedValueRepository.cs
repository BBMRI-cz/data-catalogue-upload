using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Uploader.Application.Abstractions;
using Uploader.Application.Mapping;
using Uploader.Infrastructure.Persistence.Entities;

namespace Uploader.Infrastructure.Persistence;

/// <summary>EF Core implementation of <see cref="IUnmappedValueRepository"/>.</summary>
internal sealed class SqlUnmappedValueRepository : IUnmappedValueRepository
{
    private static readonly JsonSerializerOptions ContextJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly UploaderDbContext _context;
    private readonly TimeProvider _timeProvider;

    public SqlUnmappedValueRepository(UploaderDbContext context, TimeProvider timeProvider)
    {
        _context = context;
        _timeProvider = timeProvider;
    }

    public Task ReplaceAsync(
        string runId,
        IReadOnlyDictionary<UnmappedKey, UnmappedTally> misses,
        CancellationToken cancellationToken) =>
        WriteAsync(runId, misses, removeTheRest: true, cancellationToken);

    public Task MergeAsync(
        string runId,
        IReadOnlyDictionary<UnmappedKey, UnmappedTally> misses,
        CancellationToken cancellationToken) =>
        WriteAsync(runId, misses, removeTheRest: false, cancellationToken);

    public async Task<IReadOnlyList<UnmappedListEntry>> GetAllAsync(CancellationToken cancellationToken)
    {
        var entries = await _context.UnmappedValues.AsNoTracking().ToListAsync(cancellationToken);
        return [.. entries.Select(ToEntry)];
    }

    /// <summary>
    /// The list is a few hundred rows at most - one per distinct value nobody has mapped - so it is read
    /// whole and written back in one save, which is also one transaction: a reader never sees a list
    /// half replaced.
    /// </summary>
    private async Task WriteAsync(
        string runId,
        IReadOnlyDictionary<UnmappedKey, UnmappedTally> misses,
        bool removeTheRest,
        CancellationToken cancellationToken)
    {
        var listed = await _context.UnmappedValues.ToDictionaryAsync(
            entity => (entity.Field, entity.Value, entity.Context), cancellationToken);
        var now = _timeProvider.GetUtcNow();
        var met = new HashSet<(string Field, string Value, string Context)>();

        foreach (var (key, tally) in misses)
        {
            (string Field, string Value, string Context) row =
                (key.Field.ToString(), key.Value, WriteContext(key.Context));
            met.Add(row);

            // The hints are not part of the key, so a value met with new ones keeps its row and takes them.
            if (listed.TryGetValue(row, out var entity))
            {
                entity.Label = tally.Hints.Label;
                entity.Count = tally.Rows;
                entity.LastRunId = runId;
                continue;
            }

            _context.UnmappedValues.Add(new UnmappedValueEntity
            {
                Field = row.Field,
                Value = row.Value,
                Context = row.Context,
                Label = tally.Hints.Label,
                Count = tally.Rows,
                FirstSeenAt = now,
                LastRunId = runId,
            });
        }

        if (removeTheRest)
        {
            _context.UnmappedValues.RemoveRange(
                listed.Where(pair => !met.Contains(pair.Key)).Select(pair => pair.Value));
        }

        await _context.SaveChangesAsync(cancellationToken);
    }

    private static UnmappedListEntry ToEntry(UnmappedValueEntity entity)
    {
        // A field is stored as its Table.Column name; a table id has no dot in it.
        var field = entity.Field.Split('.', 2);
        return new UnmappedListEntry(
            new UnmappedKey(new OntologyField(field[0], field[1]), entity.Value, ReadContext(entity.Context)),
            TermHints.Material(entity.Label),
            entity.Count,
            entity.FirstSeenAt);
    }

    /// <summary>
    /// The context as the keys that are set, in a fixed order, so one context is always one string -
    /// it is part of the key. The empty context is <c>{}</c>.
    /// </summary>
    private static string WriteContext(TermContext context) =>
        JsonSerializer.Serialize(new ContextColumn(context.SampleType), ContextJson);

    /// <summary>
    /// The material-code context is the only one with keys, and a material context with none set is
    /// the empty one, so this reads back exactly the context that was written.
    /// </summary>
    private static TermContext ReadContext(string json)
    {
        var column = JsonSerializer.Deserialize<ContextColumn>(json, ContextJson)
            ?? throw new InvalidOperationException($"Unreadable unmapped-value context: {json}");
        return TermContext.Material(column.SampleType);
    }

    private sealed record ContextColumn(string? SampleType);
}
