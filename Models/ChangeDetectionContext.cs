#nullable enable
namespace EfMigrationDiff.Models;

/// <summary>
/// The schema changes of both sides of a comparison, handed to every change detector.
/// </summary>
public sealed class ChangeDetectionContext
{
    /// <summary>
    /// Initializes a new context for the given source and target changes.
    /// </summary>
    /// <param name="sourceChanges">Schema changes from the source branch. Cannot be null.</param>
    /// <param name="targetChanges">Schema changes from the target branch. Cannot be null.</param>
    /// <exception cref="ArgumentNullException">Thrown when either list is null.</exception>
    public ChangeDetectionContext(IReadOnlyList<SchemaChange> sourceChanges, IReadOnlyList<SchemaChange> targetChanges)
    {
        ArgumentNullException.ThrowIfNull(sourceChanges);
        ArgumentNullException.ThrowIfNull(targetChanges);
        SourceChanges = sourceChanges;
        TargetChanges = targetChanges;
    }

    /// <summary>
    /// Gets the schema changes from the source branch. Never null; may be empty.
    /// </summary>
    public IReadOnlyList<SchemaChange> SourceChanges { get; }

    /// <summary>
    /// Gets the schema changes from the target branch. Never null; may be empty.
    /// </summary>
    public IReadOnlyList<SchemaChange> TargetChanges { get; }

    /// <summary>
    /// Gets the source and target changes in one list, source changes first. Built on each access.
    /// </summary>
    public IReadOnlyList<SchemaChange> AllChanges => [.. SourceChanges, .. TargetChanges];
}
