#nullable enable
using EfMigrationDiff.Configuration;
using EfMigrationDiff.Models;
using EfMigrationDiff.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EfMigrationDiff.Tests;

/// <summary>
/// Tests that <see cref="SqlGenerator"/> escapes bracketed SQL Server identifiers.
/// </summary>
public class SqlGeneratorIdentifierEscapingTests
{
    /// <summary>
    /// Verifies that a ']' in a table name is doubled so the injected text stays inside the identifier.
    /// </summary>
    [Fact]
    public void GenerateStatement_TableNameContainingBracket_DoublesBracketInsideIdentifier()
    {
        // Arrange
        using var generator = CreateGenerator();
        var change = new SchemaChange("m1", SqlChangeType.DropTable, "unused")
        {
            TableName = "Users]; DROP TABLE [Orders"
        };

        // Act
        var sql = generator.GenerateStatement(change);

        // Assert
        sql.Should().Be("DROP TABLE [Users]]; DROP TABLE [Orders];");
    }

    /// <summary>
    /// Verifies that ']' characters in table and column names are doubled in every column operation.
    /// </summary>
    [Fact]
    public void GenerateStatement_ColumnOperationsWithBracketInNames_EscapesBothIdentifiers()
    {
        // Arrange
        using var generator = CreateGenerator();
        var add = new SchemaChange("m1", SqlChangeType.AddColumn, "unused")
        {
            TableName = "T]x", ColumnName = "C]y", NewValue = "INT"
        };
        var drop = new SchemaChange("m1", SqlChangeType.DropColumn, "unused")
        {
            TableName = "T]x", ColumnName = "C]y"
        };
        var modify = new SchemaChange("m1", SqlChangeType.ModifyColumn, "unused")
        {
            TableName = "T]x", ColumnName = "C]y", NewValue = "BIGINT"
        };

        // Act / Assert
        generator.GenerateStatement(add).Should().Be("ALTER TABLE [T]]x] ADD [C]]y] INT;");
        generator.GenerateStatement(drop).Should().Be("ALTER TABLE [T]]x] DROP COLUMN [C]]y];");
        generator.GenerateStatement(modify).Should().Be("ALTER TABLE [T]]x] ALTER COLUMN [C]]y] BIGINT;");
    }

    /// <summary>
    /// Verifies that CREATE TABLE escapes the table name while keeping the body unchanged.
    /// </summary>
    [Fact]
    public void GenerateStatement_CreateTableWithBracketInName_EscapesTableName()
    {
        // Arrange
        using var generator = CreateGenerator();
        var change = new SchemaChange("m1", SqlChangeType.CreateTable, "Id INT NOT NULL") { TableName = "Odd]Name" };

        // Act
        var sql = generator.GenerateStatement(change);

        // Assert
        sql.Should().Be("CREATE TABLE [Odd]]Name] (\n    Id INT NOT NULL\n);");
    }

    /// <summary>
    /// Verifies that ordinary names without ']' are wrapped in brackets exactly as before.
    /// </summary>
    [Fact]
    public void GenerateStatement_NormalNames_ProduceUnchangedOutput()
    {
        // Arrange
        using var generator = CreateGenerator();
        var change = new SchemaChange("m1", SqlChangeType.DropColumn, "unused")
        {
            TableName = "Users", ColumnName = "Email"
        };

        // Act
        var sql = generator.GenerateStatement(change);

        // Assert
        sql.Should().Be("ALTER TABLE [Users] DROP COLUMN [Email];");
    }

    private static SqlGenerator CreateGenerator() =>
        new(NullLogger<SqlGenerator>.Instance, Options.Create(new EfMigrationDiffOptions()));
}
