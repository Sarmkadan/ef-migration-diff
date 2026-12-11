#nullable enable
using System.Globalization;
using System.Reflection;
using EfMigrationDiff.Analysis;
using EfMigrationDiff.Models;
using FluentAssertions;

namespace EfMigrationDiff.Tests;

/// <summary>
/// Tests the risk scoring of <see cref="MigrationImpactAnalyzer"/> for single migrations and migration chains.
/// Scoring constants are read from the analyzer by reflection so the expectations follow any retuning of the weights.
/// </summary>
public class MigrationImpactAnalyzerTests
{
    private const string OldTimestamp = "20190101000000";
    private const string DropTableLine = "migrationBuilder.DropTable(name: \"Legacy\");";
    private const string DropColumnLine = "migrationBuilder.DropColumn(name: \"Legacy\", table: \"Users\");";

    private static readonly double CriticalIssueScoreWeight = ReadConstant<double>("CriticalIssueScoreWeight");
    private static readonly double WarningIssueScoreWeight = ReadConstant<double>("WarningIssueScoreWeight");
    private static readonly double RecentMigrationScoreReduction =
        ReadConstant<double>("RecentMigrationScoreReduction");
    private static readonly double MinRiskScore = ReadConstant<double>("MinRiskScore");
    private static readonly double MaxRiskScore = ReadConstant<double>("MaxRiskScore");
    private static readonly double CriticalRiskThreshold = ReadConstant<double>("CriticalRiskThreshold");
    private static readonly double HighRiskThreshold = ReadConstant<double>("HighRiskThreshold");
    private static readonly string MigrationTimestampFormat = ReadConstant<string>("MigrationTimestampFormat");

    /// <summary>
    /// Verifies that content without any risky markers scores the minimum with a Low risk level.
    /// </summary>
    [Fact]
    public void AnalyzeMigration_NoMarkers_ReturnsMinimumScoreAndLowRisk()
    {
        // Arrange
        var migration = CreateMigration("migrationBuilder.AddColumn<string>(name: \"Phone\", table: \"Users\");");

        // Act
        var report = new MigrationImpactAnalyzer().AnalyzeMigration(migration);

        // Assert
        report.IssuesDetected.Should().BeEmpty();
        report.RiskScore.Should().Be(MinRiskScore);
        report.RiskLevel.Should().Be(RiskLevel.Low);
        report.HasCriticalIssues.Should().BeFalse();
    }

    /// <summary>
    /// Verifies that one DropTable yields one Critical issue, sets HasCriticalIssues and scores one critical weight.
    /// </summary>
    [Fact]
    public void AnalyzeMigration_SingleDropTable_ReportsCriticalIssueAndScoresOneCriticalWeight()
    {
        // Arrange
        var migration = CreateMigration(DropTableLine);

        // Act
        var report = new MigrationImpactAnalyzer().AnalyzeMigration(migration);

        // Assert
        report.IssuesDetected.Should().ContainSingle()
            .Which.Severity.Should().Be(IssueSeverity.Critical);
        report.HasCriticalIssues.Should().BeTrue();
        report.RiskScore.Should().Be(CriticalIssueScoreWeight);
    }

    /// <summary>
    /// Verifies that DropColumn plus DropTable scores two critical weights and maps to the risk level
    /// that the configured thresholds assign to that score.
    /// </summary>
    [Fact]
    public void AnalyzeMigration_DropColumnAndDropTable_ReachesRiskLevelFromThresholds()
    {
        // Arrange
        var migration = CreateMigration(DropColumnLine + "\n" + DropTableLine);
        var expectedScore = 2 * CriticalIssueScoreWeight;

        // Act
        var report = new MigrationImpactAnalyzer().AnalyzeMigration(migration);

        // Assert
        expectedScore.Should().BeInRange(HighRiskThreshold, CriticalRiskThreshold - 1,
            "the expected band must be High for this test to be meaningful");
        report.RiskScore.Should().Be(expectedScore);
        report.RiskLevel.Should().Be(RiskLevel.High);
        report.HasCriticalIssues.Should().BeTrue();
    }

    /// <summary>
    /// Verifies that repeated markers are reported once per marker kind, so the score is bounded by the
    /// largest achievable combination and stays within the maximum risk score.
    /// </summary>
    [Fact]
    public void AnalyzeMigration_RepeatedAndAllMarkers_ReportsOncePerKindAndStaysWithinMaximum()
    {
        // Arrange
        var content = string.Join("\n", Enumerable.Repeat(DropTableLine, 10)) + "\n" + DropColumnLine
            + "\nmigrationBuilder.CreateIndex(name: \"IX\");\nmigrationBuilder.AlterColumn<string>(nullable: true);"
            + "\n// IsNullable";
        var migration = CreateMigration(content);

        // Act
        var report = new MigrationImpactAnalyzer().AnalyzeMigration(migration);

        // Assert
        report.IssuesDetected.Should().HaveCount(4, "one issue is reported per marker kind, not per occurrence");
        report.RiskScore.Should().Be(2 * CriticalIssueScoreWeight + WarningIssueScoreWeight);
        report.RiskScore.Should().BeLessThanOrEqualTo(MaxRiskScore);
    }

    /// <summary>
    /// Verifies that a migration stamped today gets the recent-migration reduction, while a 2019 migration does not.
    /// </summary>
    [Fact]
    public void AnalyzeMigration_RecentTimestamp_AppliesReductionAndOldTimestampDoesNot()
    {
        // Arrange
        var analyzer = new MigrationImpactAnalyzer();
        var today = DateTime.UtcNow.ToString(MigrationTimestampFormat, CultureInfo.InvariantCulture);
        var recent = CreateMigration(DropTableLine, today);
        var old = CreateMigration(DropTableLine, OldTimestamp);

        // Act
        var recentReport = analyzer.AnalyzeMigration(recent);
        var oldReport = analyzer.AnalyzeMigration(old);

        // Assert
        recentReport.RiskScore.Should().Be(CriticalIssueScoreWeight - RecentMigrationScoreReduction);
        oldReport.RiskScore.Should().Be(CriticalIssueScoreWeight);
    }

    /// <summary>
    /// Verifies that a malformed timestamp does not throw and receives no recent-migration reduction.
    /// </summary>
    [Fact]
    public void AnalyzeMigration_MalformedTimestamp_DoesNotThrowAndAppliesNoReduction()
    {
        // Arrange
        var migration = CreateMigration(DropTableLine, "not-a-timestamp");

        // Act
        var act = () => new MigrationImpactAnalyzer().AnalyzeMigration(migration);

        // Assert
        var report = act.Should().NotThrow().Subject;
        report.RiskScore.Should().Be(CriticalIssueScoreWeight);
    }

    /// <summary>
    /// Verifies that null content is treated as empty content: no issues and the minimum score.
    /// </summary>
    [Fact]
    public void AnalyzeMigration_NullContent_TreatedAsEmpty()
    {
        // Arrange
        var migration = CreateMigration(null!);

        // Act
        var act = () => new MigrationImpactAnalyzer().AnalyzeMigration(migration);

        // Assert
        var report = act.Should().NotThrow().Subject;
        report.IssuesDetected.Should().BeEmpty();
        report.RiskScore.Should().Be(MinRiskScore);
        report.RiskLevel.Should().Be(RiskLevel.Low);
    }

    /// <summary>
    /// Verifies that an empty chain has no reports and an average risk score of zero.
    /// </summary>
    [Fact]
    public void AnalyzeMigrationChain_EmptyList_ReturnsZeroAverage()
    {
        // Act
        var analysis = new MigrationImpactAnalyzer().AnalyzeMigrationChain(Array.Empty<Migration>());

        // Assert
        analysis.TotalMigrations.Should().Be(0);
        analysis.MigrationReports.Should().BeEmpty();
        analysis.GetAverageRiskScore().Should().Be(0);
    }

    /// <summary>
    /// Verifies that a mixed chain's average risk score equals the mean of the individual migration scores.
    /// </summary>
    [Fact]
    public void AnalyzeMigrationChain_MixedList_ReturnsAverageOfPerMigrationScores()
    {
        // Arrange
        var analyzer = new MigrationImpactAnalyzer();
        var migrations = new[]
        {
            CreateMigration("migrationBuilder.AddColumn<string>(name: \"Phone\", table: \"Users\");", OldTimestamp),
            CreateMigration(DropTableLine, OldTimestamp),
            CreateMigration(DropColumnLine + "\n" + DropTableLine, OldTimestamp)
        };
        var expectedAverage = migrations.Select(m => analyzer.AnalyzeMigration(m).RiskScore).Average();

        // Act
        var analysis = analyzer.AnalyzeMigrationChain(migrations);

        // Assert
        analysis.TotalMigrations.Should().Be(3);
        analysis.HasCriticalRisks.Should().BeFalse();
        analysis.GetAverageRiskScore().Should().BeApproximately(expectedAverage, 0.0001);
        analysis.GetAverageRiskScore().Should().BeApproximately(
            (MinRiskScore + CriticalIssueScoreWeight + 2 * CriticalIssueScoreWeight) / 3, 0.0001);
    }

    private static Migration CreateMigration(string content, string timestamp = OldTimestamp)
    {
        return new Migration
        {
            Id = $"{timestamp}_Test",
            Name = "Test",
            Timestamp = timestamp,
            Content = content
        };
    }

    private static T ReadConstant<T>(string name)
    {
        var field = typeof(MigrationImpactAnalyzer).GetField(name, BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException($"Constant '{name}' not found on MigrationImpactAnalyzer.");
        return (T)field.GetRawConstantValue()!;
    }
}
