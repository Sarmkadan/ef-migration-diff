#nullable enable

using EfMigrationDiff.Models;
using EfMigrationDiff.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging;

namespace EfMigrationDiff.Tests;

/// <summary>
/// Verifies the logging emitted by <see cref="SchemaDiffer"/> through a capturing logger.
/// </summary>
public class SchemaDifferLoggingTests
{
    [Fact]
    public void Constructor_NoLogger_UsesNullLoggerAndWorks()
    {
        var differ = new SchemaDiffer();
        var source = new List<SchemaChange> { CreateChange("Users", "Email") };

        var act = () => differ.DiffByTable(source, []);

        act.Should().NotThrow();
        differ.DiffByTable(source, []).Should().ContainKey("Users");
    }

    [Fact]
    public void DiffByTable_DebugEnabled_LogsOneDebugEntryPerTable()
    {
        var logger = new CapturingLogger(LogLevel.Debug);
        var differ = new SchemaDiffer(logger);
        var source = new List<SchemaChange> { CreateChange("Users", "Email"), CreateChange("Orders", "Total") };
        var target = new List<SchemaChange> { CreateChange("Users", "Name") };

        differ.DiffByTable(source, target);

        var perTable = logger.Entries
            .Where(e => e.Level == LogLevel.Debug && e.EventId.Id == 2)
            .ToList();

        perTable.Should().HaveCount(2);
        perTable.Select(e => e.Message).Should().Contain(m => m.StartsWith("Compared table Users:"));
        perTable.Select(e => e.Message).Should().Contain(m => m.StartsWith("Compared table Orders:"));
        perTable.Single(e => e.Message.StartsWith("Compared table Users:")).Message
            .Should().Be("Compared table Users: 1 source-only, 1 target-only, 0 shared");
    }

    [Fact]
    public void DiffByTable_InformationMinLevel_SuppressesPerTableDebugLogs()
    {
        var logger = new CapturingLogger(LogLevel.Information);
        var differ = new SchemaDiffer(logger);
        var source = new List<SchemaChange> { CreateChange("Users", "Email") };

        differ.DiffByTable(source, []);

        logger.Entries.Should().NotContain(e => e.Level == LogLevel.Debug);
        logger.Entries.Should().Contain(e => e.Level == LogLevel.Information);
    }

    [Fact]
    public void DiffByTable_Always_LogsStartAndSummaryCountsAtInformation()
    {
        var logger = new CapturingLogger(LogLevel.Information);
        var differ = new SchemaDiffer(logger);
        var shared = CreateChange("Users", "Email");
        var source = new List<SchemaChange> { shared, CreateChange("Orders", "Total") };
        var target = new List<SchemaChange> { shared, CreateChange("Products", "Sku") };

        differ.DiffByTable(source, target);

        var info = logger.Entries.Where(e => e.Level == LogLevel.Information).Select(e => e.Message).ToList();
        info.Should().Contain("Diffing 2 source vs 2 target changes");
        info.Should().Contain("Diffed 3 tables: 2 with differences");
    }

    [Fact]
    public void FindConflicting_Always_LogsConflictCountAtInformation()
    {
        var logger = new CapturingLogger(LogLevel.Trace);
        var differ = new SchemaDiffer(logger);
        var source = new List<SchemaChange> { CreateChange("Users", "Email", SqlChangeType.AddColumn) };
        var target = new List<SchemaChange> { CreateChange("Users", "Email", SqlChangeType.DropColumn) };

        var conflicts = differ.FindConflicting(source, target);

        conflicts.Should().HaveCount(1);
        logger.Entries.Should().ContainSingle(e =>
            e.Level == LogLevel.Information && e.Message == "Found 1 conflicting change pairs");
    }

    [Fact]
    public void Constructor_NullLogger_IsAcceptedWithoutThrowing()
    {
        var act = () => new SchemaDiffer(null);

        act.Should().NotThrow();
    }

    private static SchemaChange CreateChange(
        string table,
        string column,
        SqlChangeType type = SqlChangeType.AddColumn)
    {
        return new SchemaChange("20260101000000_Test", type, "ALTER TABLE")
        {
            TableName = table,
            ColumnName = column
        };
    }

    private sealed record LogEntry(LogLevel Level, EventId EventId, string Message);

    /// <summary>Logger that records every entry at or above <see cref="MinLevel"/>.</summary>
    private sealed class CapturingLogger : ILogger<SchemaDiffer>
    {
        private readonly LogLevel _minLevel;

        public CapturingLogger(LogLevel minLevel)
        {
            _minLevel = minLevel;
        }

        public List<LogEntry> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= _minLevel && logLevel != LogLevel.None;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            Entries.Add(new LogEntry(logLevel, eventId, formatter(state, exception)));
        }
    }
}
