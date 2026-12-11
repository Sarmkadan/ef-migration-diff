#nullable enable

using EfMigrationDiff.Interfaces;
using EfMigrationDiff.Models;
using Microsoft.Extensions.Logging;

namespace EfMigrationDiff.Services;

/// <summary>
/// Service that classifies schema changes as Breaking vs Safe based on the schema diff model.
/// </summary>
/// <remarks>
/// This service analyzes SchemaChange objects and determines whether each change is:
/// - Breaking: Changes that break backward compatibility (e.g., dropped columns/tables, narrowed types)
/// - Safe: Changes that maintain backward compatibility
/// </remarks>
public class BreakingChangeDetector : IChangeDetector<BreakingChangeClassification>
{
    private readonly ILogger<BreakingChangeDetector> _logger;

    public BreakingChangeDetector(ILogger<BreakingChangeDetector> logger)
        {
            ArgumentNullException.ThrowIfNull(logger);
            _logger = logger;
            _logger.LogInformation("Initializing BreakingChangeDetector", new { });
        }

    /// <summary>
    /// Classifies schema changes from a diff result as Breaking vs Safe.
    /// </summary>
    /// <param name="changes">List of schema changes to classify</param>
    /// <returns>List of classified changes with severity and reason</returns>
    public List<BreakingChangeClassification> ClassifyChanges(IReadOnlyList<SchemaChange> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        _logger.LogInformation("Classifying {ChangeCount} schema changes for breaking changes", changes.Count);

        var classifications = new List<BreakingChangeClassification>(changes.Count);

        foreach (var change in changes)
        {
            var classification = ClassifyChange(change);
            classifications.Add(classification);
            _logger.LogInformation("Classification result: {ClassificationResult}", classification);
        }

        return classifications;
    }

    /// <summary>
    /// Classifies every source and target change of the context as Breaking, Warning or Safe.
    /// Equivalent to <see cref="ClassifyChanges"/> over <see cref="ChangeDetectionContext.AllChanges"/>.
    /// </summary>
    /// <param name="context">The changes to classify. Cannot be null.</param>
    /// <returns>One classification per change, source changes first; empty when there are no changes.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="context"/> is null.</exception>
    public IReadOnlyList<BreakingChangeClassification> Detect(ChangeDetectionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return ClassifyChanges(context.AllChanges);
    }

    /// <summary>
    /// Classifies a single schema change as Breaking vs Safe, attaching the rule ID and finding severity for findings.
    /// </summary>
    /// <param name="change">Schema change to classify</param>
    /// <returns>Classification result with severity, rule ID and reason. Safe changes have no rule ID.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="change"/> is null.</exception>
    public BreakingChangeClassification ClassifyChange(SchemaChange change)
    {
        ArgumentNullException.ThrowIfNull(change);

        if (change.IsDestructive())
        {
            var (ruleId, severity) = change.ChangeType switch
            {
                SqlChangeType.DropTable => (BreakingChangeRuleIds.DropTable, FindingSeverity.DataLoss),
                SqlChangeType.DropColumn => (BreakingChangeRuleIds.DropColumn, FindingSeverity.DataLoss),
                _ => (BreakingChangeRuleIds.DropObject, FindingSeverity.Blocking)
            };
            return CreateFinding(change, ruleId, severity, "destructive operation: " + GetDestructiveReason(change));
        }

        if (change.ChangeType == SqlChangeType.ModifyColumn && CheckTypeNarrowing(change) is { } narrowingReason)
        {
            return CreateFinding(change, BreakingChangeRuleIds.TypeNarrowing, FindingSeverity.Blocking, narrowingReason);
        }

        if (change.ChangeType == SqlChangeType.AddColumn)
        {
            if (CheckNonNullableColumn(change) is { } nonNullableReason)
            {
                return CreateFinding(change, BreakingChangeRuleIds.NonNullableColumnWithoutDefault, FindingSeverity.Blocking, nonNullableReason);
            }

            if (CheckNullableColumn(change) is { } nullableReason)
            {
                return CreateSafe(change, nullableReason);
            }
        }

        // Renames may break application code that references the old name
        if (change.ChangeType == SqlChangeType.Rename)
        {
            return CreateFinding(
                change,
                BreakingChangeRuleIds.Rename,
                FindingSeverity.Warning,
                "object renamed - may affect application code that references old name");
        }

        // Foreign keys affect relationships and data integrity
        if (change.ChangeType == SqlChangeType.AddForeignKey)
        {
            return CreateFinding(
                change,
                BreakingChangeRuleIds.AddForeignKey,
                FindingSeverity.Warning,
                "foreign key added - may affect data integrity constraints");
        }

        return CreateSafe(change, "backward compatible change");
    }

    /// <summary>
    /// Creates a classification for a finding, mapping its finding severity onto the coarse verdict.
    /// </summary>
    /// <param name="change">The schema change that produced the finding.</param>
    /// <param name="ruleId">The rule ID that matched, such as <c>EFMD001</c>.</param>
    /// <param name="severity">The finding severity. <see cref="FindingSeverity.DataLoss"/> and <see cref="FindingSeverity.Blocking"/> map to <see cref="BreakingChangeSeverity.Breaking"/>.</param>
    /// <param name="reason">Human-readable reason for the finding.</param>
    /// <returns>The classification, not suppressed.</returns>
    private static BreakingChangeClassification CreateFinding(
        SchemaChange change,
        string ruleId,
        FindingSeverity severity,
        string reason) =>
        new(
            change,
            severity == FindingSeverity.Warning ? BreakingChangeSeverity.Warning : BreakingChangeSeverity.Breaking,
            reason,
            ruleId,
            severity);

    /// <summary>
    /// Creates a classification for a change that is backward compatible.
    /// </summary>
    /// <param name="change">The schema change that was checked.</param>
    /// <param name="reason">Human-readable reason for the classification.</param>
    /// <returns>The safe classification, without a rule ID or finding severity.</returns>
    private static BreakingChangeClassification CreateSafe(SchemaChange change, string reason) =>
        new(change, BreakingChangeSeverity.Safe, reason);

    /// <summary>
    /// Gets the breaking change classification for a diff result.
    /// </summary>
    /// <param name="diffResult">Schema diff result to analyze</param>
    /// <returns>Classification summary with counts and details</returns>
    public BreakingChangeSummary ClassifyDiffResult(SchemaDiffResult diffResult)
    {
        ArgumentNullException.ThrowIfNull(diffResult);
        var allChanges = new List<SchemaChange>();
        allChanges.AddRange(diffResult.SourceOnlyChanges);
        allChanges.AddRange(diffResult.TargetOnlyChanges);
        allChanges.AddRange(diffResult.ModifiedChanges);

        var classifications = ClassifyChanges(allChanges);

        var breaking = classifications.Count(c => c.Severity == BreakingChangeSeverity.Breaking);
        var safe = classifications.Count(c => c.Severity == BreakingChangeSeverity.Safe);
        var warnings = classifications.Count(c => c.Severity == BreakingChangeSeverity.Warning);

        return new BreakingChangeSummary(
            TotalChanges: allChanges.Count,
            BreakingChanges: breaking,
            SafeChanges: safe,
            WarningChanges: warnings,
            Classifications: classifications,
            HasBreakingChanges: breaking > 0,
            IsSafe: breaking == 0 && warnings == 0
        );
    }

    /// <summary>
    /// Checks if a column modification is a type narrowing (breaking change).
    /// </summary>
    private string? CheckTypeNarrowing(SchemaChange change)
    {
        // Check for precision/scale reductions first (more specific message)
        if (change.Metadata.TryGetValue("OldPrecision", out var oldPrecisionObj) &&
            change.Metadata.TryGetValue("NewPrecision", out var newPrecisionObj))
        {
            if (int.TryParse(oldPrecisionObj?.ToString(), out var oldPrecision) &&
                int.TryParse(newPrecisionObj?.ToString(), out var newPrecision) &&
                newPrecision < oldPrecision)
            {
                return $"column precision reduced from {oldPrecision} to {newPrecision}";
            }
        }

        if (change.Metadata.TryGetValue("OldScale", out var oldScaleObj) &&
            change.Metadata.TryGetValue("NewScale", out var newScaleObj))
        {
            if (int.TryParse(oldScaleObj?.ToString(), out var oldScale) &&
                int.TryParse(newScaleObj?.ToString(), out var newScale) &&
                newScale < oldScale)
            {
                return $"column scale reduced from {oldScale} to {newScale}";
            }
        }

        // Check metadata for type changes
        if (change.Metadata.TryGetValue("OldType", out var oldTypeObj) &&
            change.Metadata.TryGetValue("NewType", out var newTypeObj))
        {
            var oldType = oldTypeObj?.ToString();
            var newType = newTypeObj?.ToString();

            if (!string.IsNullOrEmpty(oldType) && !string.IsNullOrEmpty(newType))
            {
                if (IsNarrowingType(oldType, newType))
                {
                    return $"column type narrowed from {oldType} to {newType}";
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Checks if a new column is non-nullable without a default value (breaking change).
    /// </summary>
    private string? CheckNonNullableColumn(SchemaChange change)
    {
        // Check if column is explicitly non-nullable
        if (change.GetMetadata("Nullable") is string nullable &&
            nullable.Equals("false", StringComparison.OrdinalIgnoreCase))
        {
            // Check if there's a default value
            if (change.DefaultValue == null || string.IsNullOrWhiteSpace(change.DefaultValue.ToString()))
            {
                return $"added non-nullable column '{change.ColumnName}' without default value";
            }
        }

        return null;
    }

    /// <summary>
    /// Checks if a new column is nullable (safe change).
    /// </summary>
    private string? CheckNullableColumn(SchemaChange change)
    {
        // Check if column is explicitly nullable
        if (change.GetMetadata("Nullable") is string nullable &&
            nullable.Equals("true", StringComparison.OrdinalIgnoreCase))
        {
            return $"added nullable column '{change.ColumnName}' - backward compatible";
        }

        return null;
    }

    /// <summary>
    /// Determines if one type is a narrowing of another.
    /// </summary>
    private bool IsNarrowingType(string oldType, string newType)
    {
        // Remove whitespace and normalize
        oldType = oldType.Replace(" ", "").ToLowerInvariant();
        newType = newType.Replace(" ", "").ToLowerInvariant();

        // varchar(max)/nvarchar(max) narrowed to any fixed length
        if ((oldType == "varchar(max)" && newType.StartsWith("varchar(") && newType != "varchar(max)") ||
            (oldType == "nvarchar(max)" && newType.StartsWith("nvarchar(") && newType != "nvarchar(max)"))
            return true;

        // Common narrowing patterns
        return (oldType, newType) switch
        {
            ("nvarchar(max)", "nvarchar") => true,
            ("varchar(max)", "varchar") => true,
            ("nvarchar", "nvarchar(255)") => true,
            ("varchar", "varchar(255)") => true,
            ("decimal(19,4)", "decimal(18,2)") => true,
            ("int", "smallint") => true,
            ("bigint", "int") => true,
            ("datetime2", "datetime") => true,
            _ => false
        };
    }

    /// <summary>
    /// Gets a human-readable reason for destructive changes.
    /// </summary>
    private string GetDestructiveReason(SchemaChange change)
    {
        return change.ChangeType switch
        {
            SqlChangeType.DropTable => $"table '{change.TableName}' is dropped",
            SqlChangeType.DropColumn => $"column '{change.ColumnName}' is dropped from table '{change.TableName}'",
            SqlChangeType.DropIndex => $"index on table '{change.TableName}' is dropped",
            SqlChangeType.DropForeignKey => $"foreign key on table '{change.TableName}' is dropped",
            SqlChangeType.DropProcedure => "stored procedure is dropped",
            SqlChangeType.DropView => "view is dropped",
            _ => "destructive operation"
        };
    }
}

/// <summary>
/// Represents the severity of a breaking change classification.
/// </summary>
public enum BreakingChangeSeverity
{
    /// <summary>Change is backward compatible and safe to apply</summary>
    Safe = 0,

    /// <summary>Change may cause issues but is not strictly breaking</summary>
    Warning = 1,

    /// <summary>Change breaks backward compatibility and may break application code</summary>
    Breaking = 2
}

/// <summary>
/// Represents a classification of a schema change as Breaking vs Safe.
/// </summary>
/// <param name="Change">The schema change that was classified</param>
/// <param name="Severity">The severity level (Safe/Breaking/Warning)</param>
/// <param name="Reason">Human-readable reason for the classification</param>
/// <param name="RuleId">The rule that produced a finding, such as <c>EFMD001</c>; null for safe changes.</param>
/// <param name="FindingSeverity">The finding severity; null for safe changes.</param>
/// <param name="IsSuppressed">True when a configured suppression accepts the finding, so it does not fail CI.</param>
public sealed record BreakingChangeClassification(
    SchemaChange Change,
    BreakingChangeSeverity Severity,
    string Reason,
    string? RuleId = null,
    FindingSeverity? FindingSeverity = null,
    bool IsSuppressed = false
);

/// <summary>
/// Finding severity of a breaking change rule, from most to least severe in terms of data impact.
/// </summary>
public enum FindingSeverity
{
    /// <summary>Change may be a warning only and does not break existing consumers by itself.</summary>
    Warning = 0,

    /// <summary>Change breaks existing consumers or constraints without removing stored data.</summary>
    Blocking = 1,

    /// <summary>Change removes stored data (dropped tables or columns).</summary>
    DataLoss = 2
}

/// <summary>
/// Stable rule identifiers emitted with breaking change findings. Use them in suppression entries.
/// </summary>
public static class BreakingChangeRuleIds
{
    /// <summary>Dropping a table (<see cref="FindingSeverity.DataLoss"/>).</summary>
    public const string DropTable = "EFMD001";

    /// <summary>Dropping a column (<see cref="FindingSeverity.DataLoss"/>).</summary>
    public const string DropColumn = "EFMD002";

    /// <summary>Dropping an index, foreign key, view or stored procedure (<see cref="FindingSeverity.Blocking"/>).</summary>
    public const string DropObject = "EFMD003";

    /// <summary>Narrowing a column type, precision or scale (<see cref="FindingSeverity.Blocking"/>).</summary>
    public const string TypeNarrowing = "EFMD004";

    /// <summary>Adding a non-nullable column without a default value (<see cref="FindingSeverity.Blocking"/>).</summary>
    public const string NonNullableColumnWithoutDefault = "EFMD005";

    /// <summary>Renaming a table, column or other object (<see cref="FindingSeverity.Warning"/>).</summary>
    public const string Rename = "EFMD006";

    /// <summary>Adding a foreign key (<see cref="FindingSeverity.Warning"/>).</summary>
    public const string AddForeignKey = "EFMD007";
}

/// <summary>
/// Summary of breaking change analysis for a schema diff result.
/// </summary>
public sealed record BreakingChangeSummary(
    int TotalChanges,
    int BreakingChanges,
    int SafeChanges,
    int WarningChanges,
    IReadOnlyList<BreakingChangeClassification> Classifications,
    bool HasBreakingChanges,
    bool IsSafe
);
