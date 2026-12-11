#nullable enable

using System.Text.RegularExpressions;

namespace EfMigrationDiff.Services;

/// <summary>
/// Applies configured suppression entries to breaking change classifications so that accepted findings do not fail CI.
/// </summary>
/// <remarks>
/// Each entry has one of three forms:
/// <list type="bullet">
/// <item><description><c>EFMD002</c> - suppresses every finding with that rule ID.</description></item>
/// <item><description><c>Audit*</c> - suppresses every finding on tables matching the glob (<c>*</c> and <c>?</c>, case-insensitive).</description></item>
/// <item><description><c>EFMD002:Audit*</c> - suppresses only the given rule on tables matching the glob.</description></item>
/// </list>
/// Non-finding (safe) classifications have no rule ID and are never suppressed.
/// </remarks>
public static class BreakingChangeSuppressionMatcher
{
    private static readonly Regex RuleIdPattern = new(
        @"^EFMD\d{3}$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly TimeSpan GlobMatchTimeout = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Marks the classifications matched by any suppression entry as suppressed.
    /// </summary>
    /// <param name="classifications">The classifications to check. Cannot be null.</param>
    /// <param name="entries">The suppression entries (rule IDs, table globs or <c>RULE:TABLE</c> pairs). Cannot be null.</param>
    /// <returns>
    /// One classification per input, in the same order. Matched findings have <see cref="BreakingChangeClassification.IsSuppressed"/> set to <see langword="true"/>.
    /// </returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="classifications"/> or <paramref name="entries"/> is null.</exception>
    /// <exception cref="ArgumentException">Thrown when an entry is empty, whitespace, or has an invalid rule ID or table glob.</exception>
    public static IReadOnlyList<BreakingChangeClassification> Apply(
        IReadOnlyList<BreakingChangeClassification> classifications,
        IEnumerable<string> entries)
    {
        ArgumentNullException.ThrowIfNull(classifications);
        ArgumentNullException.ThrowIfNull(entries);

        var rules = entries.Select(Parse).ToList();
        if (rules.Count == 0)
        {
            return classifications;
        }

        return classifications
            .Select(classification => classification with
            {
                IsSuppressed = classification.RuleId is not null &&
                               rules.Any(rule => rule.Matches(classification))
            })
            .ToList();
    }

    /// <summary>
    /// Parses one suppression entry into a matcher.
    /// </summary>
    /// <param name="entry">The entry text. Cannot be null, empty or whitespace.</param>
    /// <returns>The matcher for the entry.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="entry"/> is null.</exception>
    /// <exception cref="ArgumentException">Thrown when the entry is empty, whitespace, or contains an invalid rule ID or table glob.</exception>
    private static SuppressionRule Parse(string entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var text = entry.Trim();
        if (text.Length == 0)
        {
            throw new ArgumentException("Breaking change suppression entries cannot be empty or whitespace.", nameof(entry));
        }

        var separator = text.IndexOf(':');
        if (separator < 0)
        {
            return RuleIdPattern.IsMatch(text)
                ? new SuppressionRule(text, null)
                : new SuppressionRule(null, CreateTableGlob(text, entry));
        }

        var rulePart = text[..separator].Trim();
        var tablePart = text[(separator + 1)..].Trim();

        if (!RuleIdPattern.IsMatch(rulePart))
        {
            throw new ArgumentException($"Breaking change suppression '{entry}' must start with a rule ID such as EFMD001.", nameof(entry));
        }

        if (tablePart.Length == 0)
        {
            throw new ArgumentException($"Breaking change suppression '{entry}' has an empty table pattern after ':'.", nameof(entry));
        }

        return new SuppressionRule(rulePart, CreateTableGlob(tablePart, entry));
    }

    /// <summary>
    /// Converts a table glob into an anchored, case-insensitive regular expression.
    /// </summary>
    /// <param name="glob">The glob text. Cannot be null or empty.</param>
    /// <param name="entry">The original entry, used in the error message. Cannot be null.</param>
    /// <returns>The compiled table pattern.</returns>
    /// <exception cref="ArgumentException">Thrown when the glob cannot be compiled.</exception>
    private static Regex CreateTableGlob(string glob, string entry)
    {
        var body = string.Join(
            ".*",
            glob.Split('*').Select(part => string.Join(".", part.Split('?').Select(Regex.Escape))));

        try
        {
            return new Regex(
                "^" + body + "$",
                RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
                GlobMatchTimeout);
        }
        catch (ArgumentException ex)
        {
            throw new ArgumentException($"Breaking change suppression '{entry}' has an invalid table pattern: {ex.Message}", nameof(entry), ex);
        }
    }

    /// <summary>
    /// A parsed suppression entry: an optional rule ID and an optional table pattern. At least one is set.
    /// </summary>
    /// <param name="RuleId">The rule ID to match, or null to match every rule.</param>
    /// <param name="TablePattern">The table pattern to match, or null to match every table.</param>
    private sealed record SuppressionRule(string? RuleId, Regex? TablePattern)
    {
        /// <summary>
        /// Determines whether this entry covers the given classification.
        /// </summary>
        /// <param name="classification">The classification to check. Cannot be null.</param>
        /// <returns><see langword="true"/> when the rule ID and table pattern both match (or are not set).</returns>
        public bool Matches(BreakingChangeClassification classification) =>
            (RuleId is null || string.Equals(RuleId, classification.RuleId, StringComparison.OrdinalIgnoreCase)) &&
            (TablePattern is null || TablePattern.IsMatch(classification.Change.TableName ?? string.Empty));
    }
}
