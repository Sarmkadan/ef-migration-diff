#nullable enable
using System.Globalization;
using System.Text.RegularExpressions;
using EfMigrationDiff.Models;
using EfMigrationDiff.Services;

namespace EfMigrationDiff.Analysis;

/// <summary>
/// Analyzes the impact of migrations on database schema and application compatibility.
/// Detects breaking changes, data loss scenarios, and compatibility issues.
/// </summary>
public class MigrationImpactAnalyzer
{
    // Migration content markers (matched case-insensitively)
    private const string DropColumnMarker = "DropColumn";
    private const string DropTableMarker = "DropTable";
    private const string CreateIndexMarker = "CreateIndex";
    private const string IsNullableMarker = "IsNullable";
    private const string RenameColumnMarker = "RenameColumn";
    private const string RenameTableMarker = "RenameTable";
    private const string AlterColumnMarker = "AlterColumn";
    private const string RawSqlMarker = ".Sql(";
    private const string AddColumnMarker = "AddColumn";

    // Issue messages
    private const string DropColumnMessage = "Column drop detected - potential data loss";
    private const string DropTableMessage = "Table drop detected - potential data loss";
    private const string CreateIndexMessage = "Index creation detected - may impact performance during migration";
    private const string IsNullableMessage = "Nullable constraint change detected";
    private const string RenameColumnMessage = "Column rename detected - running instances using the old name break during rolling deploys";
    private const string RenameTableMessage = "Table rename detected - running instances using the old name break during rolling deploys";
    private const string AlterColumnMessage = "Column alteration detected - possible narrowing or truncation of existing data";
    private const string RawSqlMessage = "Raw SQL detected - cannot be reviewed automatically";
    private const string NonNullableAddColumnMessage = "Non-nullable column added without a default value - fails on tables that already have rows";

    // Argument patterns for AddColumn calls
    private static readonly Regex NonNullableArgumentRegex = new(@"\bnullable\s*:\s*false\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex DefaultValueArgumentRegex = new(@"\bdefaultValue(?:Sql)?\s*:", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // Risk scoring weights
    private const double CriticalIssueScoreWeight = 25;
    private const double WarningIssueScoreWeight = 10;
    private const double RecentMigrationScoreReduction = 5;
    private const double MinRiskScore = 0;
    private const double MaxRiskScore = 100;

    // Risk level thresholds (inclusive lower bounds)
    private const double CriticalRiskThreshold = 75;
    private const double HighRiskThreshold = 50;
    private const double MediumRiskThreshold = 25;

    // Recent migration window and timestamp format
    private const int RecentMigrationWindowDays = 7;
    private const string MigrationTimestampFormat = "yyyyMMddHHmmss";

    // Line numbers are 1-based; FindLineWithContent returns this when not found
    private const int FirstLineNumber = 1;
    private const int LineNotFound = 0;

    // Accept CRLF, LF and CR endings so line numbers do not depend on the platform or file encoding
    private static readonly string[] LineTerminators = { "\r\n", "\n", "\r" };

    /// <summary>
    /// Returns a string representation of this analyzer.
    /// </summary>
    /// <returns>A fixed string identifying the analyzer type.</returns>
    public override string ToString() => "MigrationImpactAnalyzer { }";

    private readonly Dictionary<string, double> _riskScores = new();

    /// <summary>
    /// Analyzes migration impact and returns a comprehensive impact report.
    /// </summary>
    public MigrationImpactReport AnalyzeMigration(Migration migration)
    {
        var report = new MigrationImpactReport
        {
            MigrationName = migration.Name,
            AnalyzedAt = DateTime.UtcNow
        };

        // Analyze migration content for risky operations
        AnalyzeSchemaChanges(migration, report);
        CalculateRiskScore(migration, report);

        return report;
    }

    /// <summary>
    /// Analyzes the Up method of a migration for potential issues. Down is excluded because it runs only on rollback
    /// and naturally contains the reverse operations (for example DropTable for a CreateTable).
    /// Content without an Up method is analyzed as a whole.
    /// </summary>
    private void AnalyzeSchemaChanges(Migration migration, MigrationImpactReport report)
    {
        var content = migration.Content ?? string.Empty;
        var upBody = MigrationParserService.ExtractUpMethodBody(content, out _, out var upBodyStart);
        var scope = upBody ?? content;
        var lineOffset = upBody is null ? 0 : CountLineTerminators(content, upBodyStart);
        var lines = scope.Split(LineTerminators, StringSplitOptions.None);

        // Check for column drops (potential data loss)
        if (scope.Contains(DropColumnMarker, StringComparison.OrdinalIgnoreCase))
        {
            report.IssuesDetected.Add(new MigrationIssue
            {
                Severity = IssueSeverity.Critical,
                Message = DropColumnMessage,
                LineNumber = ToFileLine(FindLineWithContent(lines, DropColumnMarker), lineOffset)
            });
        }

        // Check for table drops
        if (scope.Contains(DropTableMarker, StringComparison.OrdinalIgnoreCase))
        {
            report.IssuesDetected.Add(new MigrationIssue
            {
                Severity = IssueSeverity.Critical,
                Message = DropTableMessage,
                LineNumber = ToFileLine(FindLineWithContent(lines, DropTableMarker), lineOffset)
            });
        }

        // Check for index changes
        if (scope.Contains(CreateIndexMarker, StringComparison.OrdinalIgnoreCase))
        {
            report.IssuesDetected.Add(new MigrationIssue
            {
                Severity = IssueSeverity.Warning,
                Message = CreateIndexMessage,
                LineNumber = ToFileLine(FindLineWithContent(lines, CreateIndexMarker), lineOffset)
            });
        }

        // Check for nullable column changes
        if (scope.Contains(IsNullableMarker, StringComparison.OrdinalIgnoreCase))
        {
            report.IssuesDetected.Add(new MigrationIssue
            {
                Severity = IssueSeverity.Info,
                Message = IsNullableMessage,
                LineNumber = ToFileLine(FindLineWithContent(lines, IsNullableMarker), lineOffset)
            });
        }

        // Check for renames: old names stay in running instances until the deploy completes
        if (scope.Contains(RenameColumnMarker, StringComparison.OrdinalIgnoreCase))
        {
            report.IssuesDetected.Add(new MigrationIssue
            {
                Severity = IssueSeverity.Warning,
                Message = RenameColumnMessage,
                LineNumber = ToFileLine(FindLineWithContent(lines, RenameColumnMarker), lineOffset)
            });
        }

        if (scope.Contains(RenameTableMarker, StringComparison.OrdinalIgnoreCase))
        {
            report.IssuesDetected.Add(new MigrationIssue
            {
                Severity = IssueSeverity.Warning,
                Message = RenameTableMessage,
                LineNumber = ToFileLine(FindLineWithContent(lines, RenameTableMarker), lineOffset)
            });
        }

        // Check for column type or nullability alterations that may narrow or truncate existing data
        if (scope.Contains(AlterColumnMarker, StringComparison.OrdinalIgnoreCase))
        {
            report.IssuesDetected.Add(new MigrationIssue
            {
                Severity = IssueSeverity.Warning,
                Message = AlterColumnMessage,
                LineNumber = ToFileLine(FindLineWithContent(lines, AlterColumnMarker), lineOffset)
            });
        }

        // Check for raw SQL, which cannot be reviewed automatically
        if (scope.Contains(RawSqlMarker, StringComparison.OrdinalIgnoreCase))
        {
            report.IssuesDetected.Add(new MigrationIssue
            {
                Severity = IssueSeverity.Warning,
                Message = RawSqlMessage,
                LineNumber = ToFileLine(FindLineWithContent(lines, RawSqlMarker), lineOffset)
            });
        }

        // Check for non-nullable columns added without a default: existing rows cannot satisfy NOT NULL
        AnalyzeNonNullableAddColumns(scope, lineOffset, report);
    }

    /// <summary>
    /// Reports one Critical issue for each AddColumn call that declares nullable: false and supplies no defaultValue
    /// or defaultValueSql.
    /// </summary>
    private static void AnalyzeNonNullableAddColumns(string scope, int lineOffset, MigrationImpactReport report)
    {
        var index = scope.IndexOf(AddColumnMarker, StringComparison.OrdinalIgnoreCase);
        while (index >= 0)
        {
            var openParen = scope.IndexOf('(', index + AddColumnMarker.Length);
            if (openParen < 0)
                break;

            var arguments = ExtractCallArguments(scope, openParen);
            if (NonNullableArgumentRegex.IsMatch(arguments) && !DefaultValueArgumentRegex.IsMatch(arguments))
            {
                report.IssuesDetected.Add(new MigrationIssue
                {
                    Severity = IssueSeverity.Critical,
                    Message = NonNullableAddColumnMessage,
                    LineNumber = CountLineTerminators(scope, index) + FirstLineNumber + lineOffset
                });
            }

            index = scope.IndexOf(AddColumnMarker, openParen, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// Returns the text between the parentheses opened at <paramref name="openParen"/> and their matching close.
    /// </summary>
    private static string ExtractCallArguments(string text, int openParen)
    {
        var depth = 0;
        for (var index = openParen; index < text.Length; index++)
        {
            if (text[index] == '(')
            {
                depth++;
            }
            else if (text[index] == ')' && --depth == 0)
            {
                return text[(openParen + 1)..index];
            }
        }

        return text[(openParen + 1)..];
    }

    /// <summary>
    /// Counts line terminators in the first <paramref name="endIndex"/> characters, treating CRLF as one terminator.
    /// </summary>
    private static int CountLineTerminators(string text, int endIndex)
    {
        var count = 0;
        for (var index = 0; index < endIndex; index++)
        {
            if (text[index] == '\n' || (text[index] == '\r' && (index + 1 >= text.Length || text[index + 1] != '\n')))
                count++;
        }
        return count;
    }

    /// <summary>
    /// Converts a 1-based line within the analyzed scope to a 1-based line in the full migration source.
    /// </summary>
    private static int ToFileLine(int scopeLine, int lineOffset)
        => scopeLine == LineNotFound ? LineNotFound : scopeLine + lineOffset;

    /// <summary>
    /// Calculates overall risk score for a migration.
    /// </summary>
    private void CalculateRiskScore(Migration migration, MigrationImpactReport report)
    {
        double score = 0;

        // Base score from issue count
        var criticalIssues = report.IssuesDetected.Count(i => i.Severity == IssueSeverity.Critical);
        var warningIssues = report.IssuesDetected.Count(i => i.Severity == IssueSeverity.Warning);

        score += criticalIssues * CriticalIssueScoreWeight;
        score += warningIssues * WarningIssueScoreWeight;

        // Adjust by migration timestamp (newer migrations have lower baseline risk)
        if (DateTime.TryParseExact(
                migration.Timestamp,
                MigrationTimestampFormat,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var migrationTimestamp) &&
            migrationTimestamp > DateTime.UtcNow.AddDays(-RecentMigrationWindowDays))
        {
            score -= RecentMigrationScoreReduction;
        }

        report.RiskScore = Math.Max(MinRiskScore, Math.Min(MaxRiskScore, score));
        report.RiskLevel = report.RiskScore switch
        {
            >= CriticalRiskThreshold => RiskLevel.Critical,
            >= HighRiskThreshold => RiskLevel.High,
            >= MediumRiskThreshold => RiskLevel.Medium,
            _ => RiskLevel.Low
        };
    }

    /// <summary>
    /// Finds the 1-based number of the first line containing the search text, or 0 if none does.
    /// </summary>
    private int FindLineWithContent(string[] lines, string searchText)
    {
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].Contains(searchText, StringComparison.OrdinalIgnoreCase))
                return i + FirstLineNumber;
        }
        return LineNotFound;
    }

    /// <summary>
    /// Analyzes multiple migrations and identifies dependencies and risks.
    /// </summary>
    public MigrationChainAnalysis AnalyzeMigrationChain(IEnumerable<Migration> migrations)
    {
        var analysis = new MigrationChainAnalysis();
        var migrationList = migrations.OrderBy(m => m.Timestamp).ToList();

        foreach (var migration in migrationList)
        {
            var report = AnalyzeMigration(migration);
            analysis.MigrationReports.Add(report);

            if (report.RiskLevel == RiskLevel.Critical)
                analysis.HasCriticalRisks = true;
        }

        analysis.TotalMigrations = migrationList.Count;
        analysis.HighRiskCount = analysis.MigrationReports.Count(r => r.RiskLevel >= RiskLevel.High);

        return analysis;
    }
}

/// <summary>
/// Report of migration impact analysis.
/// </summary>
public class MigrationImpactReport
{
    /// <summary>
    /// Returns a string representation of this report, including its key fields.
    /// </summary>
    /// <returns>A string with the migration name, analysis time, issue count, risk score and risk level.</returns>
    public override string ToString() => $"MigrationImpactReport {{ MigrationName = {MigrationName}, AnalyzedAt = {AnalyzedAt}, IssuesDetected = {IssuesDetected.Count}, RiskScore = {RiskScore}, RiskLevel = {RiskLevel}, HasCriticalIssues = {HasCriticalIssues} }}";

    /// <summary>
    /// Gets or sets the migration name.
    /// </summary>
    public string MigrationName { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the UTC timestamp when analysis completed.
    /// </summary>
    public DateTime AnalyzedAt { get; set; }

    /// <summary>
    /// Gets or sets the detected issues.
    /// </summary>
    public List<MigrationIssue> IssuesDetected { get; set; } = new();

    /// <summary>
    /// Gets or sets the calculated numeric risk score.
    /// </summary>
    public double RiskScore { get; set; }

    /// <summary>
    /// Gets or sets the derived risk level.
    /// </summary>
    public RiskLevel RiskLevel { get; set; }

    /// <summary>
    /// Gets a value indicating whether any critical issues were detected.
    /// </summary>
    public bool HasCriticalIssues => IssuesDetected.Any(i => i.Severity == IssueSeverity.Critical);
}

/// <summary>
/// Individual issue detected in migration analysis.
/// </summary>
public class MigrationIssue
{
    /// <summary>
    /// Gets or sets the issue severity.
    /// </summary>
    public IssueSeverity Severity { get; set; }

    /// <summary>
    /// Gets or sets the issue message.
    /// </summary>
    public string Message { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the source line number associated with the issue.
    /// </summary>
    public int LineNumber { get; set; }
}

/// <summary>
/// Analysis of a chain of migrations.
/// </summary>
public class MigrationChainAnalysis
{
    /// <summary>
    /// Gets or sets the per-migration reports in the analyzed chain.
    /// </summary>
    public List<MigrationImpactReport> MigrationReports { get; set; } = new();

    /// <summary>
    /// Gets or sets the total number of analyzed migrations.
    /// </summary>
    public int TotalMigrations { get; set; }

    /// <summary>
    /// Gets or sets the count of high-risk migrations.
    /// </summary>
    public int HighRiskCount { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether critical risks were detected.
    /// </summary>
    public bool HasCriticalRisks { get; set; }

    /// <summary>
    /// Gets the average risk score across all analyzed migrations.
    /// </summary>
    public double GetAverageRiskScore() => MigrationReports.Any() ? MigrationReports.Average(r => r.RiskScore) : 0;
}

/// <summary>
/// Severity levels for migration analysis issues.
/// </summary>
public enum IssueSeverity
{
    /// <summary>
    /// Informational issue.
    /// </summary>
    Info,

    /// <summary>
    /// Warning issue.
    /// </summary>
    Warning,

    /// <summary>
    /// Critical issue.
    /// </summary>
    Critical
}

/// <summary>
/// Overall risk levels assigned to a migration.
/// </summary>
public enum RiskLevel
{
    /// <summary>
    /// Low risk.
    /// </summary>
    Low,

    /// <summary>
    /// Medium risk.
    /// </summary>
    Medium,

    /// <summary>
    /// High risk.
    /// </summary>
    High,

    /// <summary>
    /// Critical risk.
    /// </summary>
    Critical
}
