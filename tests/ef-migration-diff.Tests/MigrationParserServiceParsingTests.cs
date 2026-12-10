#nullable enable

using System;
using System.IO;
using System.Runtime.CompilerServices;
using EfMigrationDiff.Models;
using EfMigrationDiff.Services;
using Xunit;

namespace EfMigrationDiff.Tests;

public class MigrationParserServiceParsingTests
{
    private readonly MigrationParserService _parser = new();

    [Fact]
    public void ParseMigrationFile_InvalidMigrationFile_ReturnsNull()
    {
        var migrationFile = new MigrationFile
        {
            Content = "public partial class AddUsers : Migration { }",
            DbContextName = "TestDbContext"
        };

        var result = _parser.ParseMigrationFile(migrationFile);

        Assert.Null(result);
    }

    [Fact]
    public void ParseMigrationFile_FileNameWithoutTimestamp_ReturnsNull()
    {
        var migrationFile = new MigrationFile
        {
            FileName = "AddUsers.cs",
            Content = "public partial class AddUsers : Migration { }",
            DbContextName = "TestDbContext"
        };

        var result = _parser.ParseMigrationFile(migrationFile);

        Assert.Null(result);
    }

    [Fact]
    public void ParseMigrationFile_ValidFileName_ExtractsMigrationIdAndName()
    {
        var migrationFile = new MigrationFile
        {
            FileName = "20240101120000_AddUsers.cs",
            Content = "public partial class AddUsers : Migration { }",
            DbContextName = "TestDbContext"
        };

        var result = _parser.ParseMigrationFile(migrationFile);

        Assert.NotNull(result);
        Assert.Equal("20240101120000", result.Id);
        Assert.Equal("AddUsers", result.Name);
    }

    [Fact]
    public void ParseMigrationFile_ContentWithSqlOperations_DetectsSqlOperations()
    {
        var migrationFile = new MigrationFile
        {
            FileName = "20240101120000_AddUsers.cs",
            Content = """
                public partial class AddUsers : Migration
                {
                    protected override void Up(MigrationBuilder migrationBuilder)
                    {
                        migrationBuilder.Sql("CREATE TABLE Users (Id int);");
                        migrationBuilder.Sql("CREATE INDEX IX_Users_Id ON Users (Id);");
                    }
                }
                """,
            DbContextName = "TestDbContext"
        };

        var result = _parser.ParseMigrationFile(migrationFile);

        Assert.NotNull(result);
        Assert.Contains("SqlOperationsCount: 2", result.MetadataContent);
    }

    [Fact]
    public void ParseMigrationFile_PublicPartialMigrationClass_ExtractsClassName()
    {
        var migrationFile = new MigrationFile
        {
            FileName = "20240101120000_AddUsers.cs",
            Content = "public partial class AddUsers : Migration { }",
            DbContextName = "TestDbContext"
        };

        var result = _parser.ParseMigrationFile(migrationFile);

        Assert.NotNull(result);
        Assert.Contains("ClassName: AddUsers", result.MetadataContent);
    }

    [Fact]
    public void ParseMigrationFile_NullArgument_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => _parser.ParseMigrationFile(null!));
    }

    [Fact]
    public void ExtractSqlOperations_CreateUsersFixture_CapturesFullCreateTableCall()
    {
        const string fileName = "20240115093045_CreateUsersTable.cs";
        var migration = ParseMigration(fileName, ReadFixture(fileName));

        var operations = _parser.ExtractSqlOperations(migration);

        // Up: CreateTable, CreateIndex x2, AddColumn<int>, AddForeignKey
        // Down: DropForeignKey, DropIndex x2, DropColumn, DropTable
        Assert.Equal(10, operations.Count);

        var createTable = Assert.Single(
            operations, op => op.StartsWith("migrationBuilder.CreateTable(", StringComparison.Ordinal));
        Assert.Contains("PasswordHash = table.Column<string>(type: \"nvarchar(max)\", nullable: false)", createTable);
        Assert.Contains("table.PrimaryKey(\"PK_Users\", x => x.Id);", createTable);
        Assert.EndsWith("})", createTable);

        Assert.Single(operations, op => op.StartsWith("migrationBuilder.AddColumn<int>(", StringComparison.Ordinal));
    }

    [Fact]
    public void ExtractSqlOperations_GenericAddColumnAndParenthesisInString_CapturesEachOperationWhole()
    {
        const string content = """
            public partial class AddTitle : Migration
            {
                protected override void Up(MigrationBuilder migrationBuilder)
                {
                    migrationBuilder.AddColumn<string>(
                        name: "Title",
                        table: "Users",
                        type: "nvarchar(max)",
                        nullable: true,
                        defaultValueSql: "(N'untitled')");
                    migrationBuilder.Sql("SELECT (1)");
                    migrationBuilder.DropColumn(name: "Legacy", table: "Users");
                }
            }
            """;

        var migration = ParseMigration("20240101120000_AddTitle.cs", content);

        var operations = _parser.ExtractSqlOperations(migration);

        Assert.Equal(3, operations.Count);
        Assert.StartsWith("migrationBuilder.AddColumn<string>(", operations[0]);
        Assert.EndsWith("defaultValueSql: \"(N'untitled')\")", operations[0]);
        Assert.Equal("migrationBuilder.Sql(\"SELECT (1)\")", operations[1]);
        Assert.Equal("migrationBuilder.DropColumn(name: \"Legacy\", table: \"Users\")", operations[2]);
    }

    private static MigrationFile CreateMigrationFile(string fileName, string content) => new()
    {
        FileName = fileName,
        Content = content,
        DbContextName = "TestDbContext"
    };

    private Migration ParseMigration(string fileName, string content)
        => _parser.ParseMigrationFile(CreateMigrationFile(fileName, content))!;

    private static string ReadFixture(string fileName, [CallerFilePath] string testFilePath = "")
    {
        var testsDirectory = Path.GetDirectoryName(testFilePath)!;
        return File.ReadAllText(Path.Combine(testsDirectory, "..", "Fixtures", fileName));
    }
}
