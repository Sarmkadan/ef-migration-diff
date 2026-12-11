#nullable enable
using EfMigrationDiff.Analysis;
using EfMigrationDiff.Models;
using FluentAssertions;

namespace EfMigrationDiff.Tests;

/// <summary>
/// Tests that issue line numbers reported by <see cref="MigrationImpactAnalyzer"/> do not depend on the
/// line-ending convention of the migration source.
/// </summary>
public class MigrationImpactAnalyzerLineTests
{
    private static readonly string[] Body =
    {
        "public partial class AddPhone : Migration",
        "{",
        "    protected override void Up(MigrationBuilder migrationBuilder)",
        "    {",
        "        migrationBuilder.AddColumn<string>(name: \"Phone\", table: \"Users\");",
        "        migrationBuilder.AddColumn<int>(name: \"Age\", table: \"Users\");",
        "        migrationBuilder.DropColumn(name: \"Legacy\", table: \"Users\");",
        "    }",
        "}"
    };

    /// <summary>
    /// Verifies that a DropColumn call on line 7 is reported as line 7 when the source uses LF endings.
    /// </summary>
    [Fact]
    public void AnalyzeMigration_DropColumnWithLfEndings_ReportsLineSeven()
    {
        // Arrange
        var migration = CreateMigration(string.Join("\n", Body));

        // Act
        var report = new MigrationImpactAnalyzer().AnalyzeMigration(migration);

        // Assert
        var issue = report.IssuesDetected.Should().ContainSingle().Subject;
        issue.Message.Should().Contain("Column drop");
        issue.LineNumber.Should().Be(7);
    }

    /// <summary>
    /// Verifies that a DropColumn call on line 7 is reported as line 7 when the source uses CRLF endings.
    /// </summary>
    [Fact]
    public void AnalyzeMigration_DropColumnWithCrlfEndings_ReportsLineSeven()
    {
        // Arrange
        var migration = CreateMigration(string.Join("\r\n", Body));

        // Act
        var report = new MigrationImpactAnalyzer().AnalyzeMigration(migration);

        // Assert
        var issue = report.IssuesDetected.Should().ContainSingle().Subject;
        issue.LineNumber.Should().Be(7);
    }

    /// <summary>
    /// Verifies that a DropColumn call on line 7 is reported as line 7 when the source uses CR-only endings.
    /// </summary>
    [Fact]
    public void AnalyzeMigration_DropColumnWithCrEndings_ReportsLineSeven()
    {
        // Arrange
        var migration = CreateMigration(string.Join("\r", Body));

        // Act
        var report = new MigrationImpactAnalyzer().AnalyzeMigration(migration);

        // Assert
        var issue = report.IssuesDetected.Should().ContainSingle().Subject;
        issue.LineNumber.Should().Be(7);
    }

    /// <summary>
    /// Verifies that LF and CRLF versions of the same migration produce identical issue line numbers.
    /// </summary>
    [Fact]
    public void AnalyzeMigration_LfAndCrlfEndings_ReportSameLineNumbers()
    {
        // Arrange
        var analyzer = new MigrationImpactAnalyzer();
        var lf = CreateMigration(string.Join("\n", Body));
        var crlf = CreateMigration(string.Join("\r\n", Body));

        // Act
        var lfLines = analyzer.AnalyzeMigration(lf).IssuesDetected.Select(i => i.LineNumber).ToList();
        var crlfLines = analyzer.AnalyzeMigration(crlf).IssuesDetected.Select(i => i.LineNumber).ToList();

        // Assert
        crlfLines.Should().Equal(lfLines);
    }

    /// <summary>
    /// Verifies that a multi-line migration with several markers reports each marker on its own line
    /// when the source uses LF endings.
    /// </summary>
    [Fact]
    public void AnalyzeMigration_MultipleMarkersWithLfEndings_ReportsEachOnItsOwnLine()
    {
        // Arrange
        var lines = new[]
        {
            "migrationBuilder.CreateIndex(name: \"IX_Users_Email\", table: \"Users\");",
            "migrationBuilder.AlterColumn<string>(name: \"Email\", IsNullable: true);",
            "migrationBuilder.DropTable(name: \"Audit\");"
        };
        var migration = CreateMigration(string.Join("\n", lines));

        // Act
        var report = new MigrationImpactAnalyzer().AnalyzeMigration(migration);

        // Assert
        report.IssuesDetected.Should().HaveCount(4);
        report.IssuesDetected.Single(i => i.Message.Contains("Index")).LineNumber.Should().Be(1);
        report.IssuesDetected.Single(i => i.Message.Contains("Nullable")).LineNumber.Should().Be(2);
        report.IssuesDetected.Single(i => i.Message.Contains("alteration")).LineNumber.Should().Be(2);
        report.IssuesDetected.Single(i => i.Message.Contains("Table drop")).LineNumber.Should().Be(3);
    }

    private static Migration CreateMigration(string content) => new()
    {
        Name = "AddPhone",
        Timestamp = "20240101000000",
        Content = content
    };
}
