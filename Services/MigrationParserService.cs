#nullable enable
using EfMigrationDiff.Models;
using EfMigrationDiff.Exceptions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.RegularExpressions;

namespace EfMigrationDiff.Services;

/// <summary>
/// Service for parsing EF migration files and extracting metadata.
/// </summary>
public class MigrationParserService
{
    private readonly ILogger<MigrationParserService> _logger;

    private static readonly Regex ClassNameRegex = new(@"public\s+partial\s+class\s+(\w+)\s*:", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex TimestampRegex = new(@"name:\s*""(\d{14})""", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex SqlOperationsRegex = new(@"migrationBuilder\.Sql\s*\(", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex CommentsRegex = new(@"//\s*(.+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex FileNameFormatRegex = new(@"\d{14}_\w+\.cs", RegexOptions.Compiled);
    private static readonly Regex MigrationDependencyRegex = new(@"\.(?:Has)?Annotation\s*\(\s*""([^""]+)""\s*,\s*""([^""]+)""", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex UpMethodSignatureRegex = new(@"protected\s+override\s+void\s+Up\s*\(\s*MigrationBuilder\s+(?<parameter>[A-Za-z_][A-Za-z0-9_]*)\s*\)\s*\{", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex DownMethodSignatureRegex = new(@"protected\s+override\s+void\s+Down\s*\(\s*MigrationBuilder\s+(?<parameter>[A-Za-z_][A-Za-z0-9_]*)\s*\)\s*\{", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Initializes a new instance of <see cref="MigrationParserService"/>.
    /// </summary>
    /// <param name="logger">Optional logger instance for diagnostic output.</param>
    public MigrationParserService(ILogger<MigrationParserService>? logger = null)
    {
        _logger = logger ?? NullLogger<MigrationParserService>.Instance;
    }

    /// <summary>
    /// Parses a migration file and creates a Migration object.
    /// </summary>
    public Migration? ParseMigrationFile(MigrationFile migrationFile)
    {
        ArgumentNullException.ThrowIfNull(migrationFile);

        _logger.LogDebug("Parsing migration file {FileName}", migrationFile.FileName);

        if (!migrationFile.IsValid())
        {
            _logger.LogWarning("Could not parse migration file {FileName}: {Reason}", migrationFile.FileName, "invalid file");
            return null;
        }

        var id = ExtractMigrationId(migrationFile.FileName);
        if (string.IsNullOrEmpty(id))
        {
            _logger.LogWarning("Could not parse migration file {FileName}: {Reason}", migrationFile.FileName, "missing timestamp id");
            return null;
        }

        var name = ExtractMigrationName(migrationFile.FileName);
        var dbContextName = migrationFile.DbContextName;

        var migration = new Migration(id, name, dbContextName)
        {
            Content = migrationFile.Content
        };

        ExtractMetadata(migrationFile.Content, migration);

        return migration;
    }

    /// <summary>
    /// Extracts the migration ID (timestamp) from the filename.
    /// </summary>
    private string? ExtractMigrationId(string fileName)
    {
        var baseName = Path.GetFileNameWithoutExtension(fileName);
        if (baseName.EndsWith(".Designer"))
        {
            baseName = baseName[..^".Designer".Length];
        }

        var parts = baseName.Split('_');
        if (parts.Length > 0 && parts[0].Length == 14 && parts[0].All(char.IsDigit))
        {
            return parts[0];
        }

        return null;
    }

    /// <summary>
    /// Extracts the migration name from the filename.
    /// </summary>
    private string ExtractMigrationName(string fileName)
    {
        var baseName = Path.GetFileNameWithoutExtension(fileName);
        if (baseName.EndsWith(".Designer"))
        {
            baseName = baseName[..^".Designer".Length];
        }

        var parts = baseName.Split('_');
        if (parts.Length > 1)
        {
            return string.Join("_", parts.Skip(1));
        }

        return baseName;
    }

    /// <summary>
    /// Extracts metadata from the migration content.
    /// </summary>
    private void ExtractMetadata(string content, Migration migration)
    {
        // Extract class name
        var classMatch = ClassNameRegex.Match(content);
        if (classMatch.Success)
        {
            migration.MetadataContent += $"ClassName: {classMatch.Groups[1].Value}\n";
        }

        // Extract timestamp
        var timestampMatch = TimestampRegex.Match(content);
        if (timestampMatch.Success)
        {
            migration.Timestamp = timestampMatch.Groups[1].Value;
        }

        // Check if it's a designer file
        if (content.Contains("partial class"))
        {
            migration.MetadataContent += "IsDesigner: true\n";
        }

        // Extract custom SQL operations count
        var sqlOpsCount = SqlOperationsRegex.Matches(content).Count;
        migration.MetadataContent += $"SqlOperationsCount: {sqlOpsCount}\n";
        _logger.LogDebug("Extracted {SqlOperationCount} SQL operations for migration {MigrationId}", sqlOpsCount, migration.Id);

        // Extract comments
        var commentMatches = CommentsRegex.Matches(content);
        if (commentMatches.Count > 0)
        {
            migration.MetadataContent += $"Comments: {commentMatches.Count}\n";
        }
    }

    /// <summary>
    /// Parses multiple migration files and returns Migration objects.
    /// </summary>
    public List<Migration> ParseMigrationFiles(List<MigrationFile> migrationFiles)
    {
        var migrations = new List<Migration>();

        foreach (var file in migrationFiles)
        {
            var migration = ParseMigrationFile(file);
            if (migration is not null)
            {
                migrations.Add(migration);
            }
        }

        return migrations;
    }

    /// <summary>
    /// Loads migrations from a directory.
    /// </summary>
    public async Task<List<Migration>> LoadMigrationsFromDirectoryAsync(string directoryPath, string dbContextName)
    {
        ArgumentException.ThrowIfNullOrEmpty(directoryPath);
        ArgumentException.ThrowIfNullOrEmpty(dbContextName);

        var migrations = new List<Migration>();

        if (!Directory.Exists(directoryPath))
            throw new FileOperationException(directoryPath, "read directory");

        var migrationFiles = Directory.GetFiles(directoryPath, "*.cs")
                                      .Where(f => !f.EndsWith(".Designer.cs"))
                                      .ToList();

        foreach (var filePath in migrationFiles)
        {
            var migrationFile = new MigrationFile(filePath, dbContextName);
            await migrationFile.LoadContentAsync();

            var migration = ParseMigrationFile(migrationFile);
            if (migration is not null)
            {
                migrations.Add(migration);
            }
        }

        return migrations.OrderBy(m => m.Timestamp).ToList();
    }

    /// <summary>
    /// Validates migration structure.
    /// </summary>
    public List<string> ValidateMigrationFile(MigrationFile migrationFile)
    {
        var errors = new List<string>();

        if (string.IsNullOrEmpty(migrationFile.Content))
        {
            errors.Add("Migration content is empty");
            return errors;
        }

        if (!migrationFile.Content.Contains("public partial class"))
        {
            errors.Add("Missing 'public partial class' declaration");
        }

        if (!migrationFile.Content.Contains("Down("))
        {
            errors.Add("Missing Down method");
        }

        if (!migrationFile.Content.Contains("Up("))
        {
            errors.Add("Missing Up method");
        }

        var classMatches = ClassNameRegex.Matches(migrationFile.Content);
        if (classMatches.Count != 1)
        {
            errors.Add("Should contain exactly one public partial class");
        }

        if (!FileNameFormatRegex.IsMatch(migrationFile.FileName))
        {
            errors.Add("File name format should be: YYYYMMDDHHmmss_MigrationName.cs");
        }

        return errors;
    }

    /// <summary>
    /// Gets migration dependencies from the content.
    /// </summary>
    public List<string> GetMigrationDependencies(Migration migration)
    {
        var dependencies = new List<string>();

        // Look for dependency declaration in the migration
        var depMatch = MigrationDependencyRegex.Match(migration.Content);

        if (depMatch.Success)
        {
            dependencies.Add(depMatch.Groups[2].Value);
        }

        _logger.LogDebug("Extracted {DependencyCount} dependencies for migration {MigrationId}", dependencies.Count, migration.Id);

        return dependencies;
    }

    /// <summary>
    /// Compares two migration files for differences.
    /// </summary>
    public Dictionary<string, object> CompareMigrations(Migration migration1, Migration migration2)
    {
        var comparison = new Dictionary<string, object>
        {
            { "AreIdentical", migration1.Content == migration2.Content },
            { "SizeRatio", migration1.GetContentSize() / (double)(migration2.GetContentSize() + 1) },
            { "StatementDifference", Math.Abs(migration1.CountStatements() - migration2.CountStatements()) },
            { "SameName", migration1.Name == migration2.Name },
            { "SameDbContext", migration1.DbContextName == migration2.DbContextName }
        };

        return comparison;
    }

    /// <summary>
    /// Extracts SQL operations from migration Up and Down methods.
    /// </summary>
    public List<string> ExtractSqlOperations(Migration migration)
    {
        var operations = new List<string>();

        var upMethodContent = ExtractMethodBody(migration.Content, UpMethodSignatureRegex, out var upParam);
        if (upMethodContent is not null)
        {
            operations.AddRange(ExtractMigrationBuilderOperations(upMethodContent, upParam!));
        }

        var downMethodContent = ExtractMethodBody(migration.Content, DownMethodSignatureRegex, out var downParam);
        if (downMethodContent is not null)
        {
            operations.AddRange(ExtractMigrationBuilderOperations(downMethodContent, downParam!));
        }

        return operations;
    }

    /// <summary>
    /// Extracts the source text between the braces of the Up method, skipping comments and string literals.
    /// </summary>
    /// <param name="content">Migration source text.</param>
    /// <param name="parameterName">The MigrationBuilder parameter name, or null when no Up method is found.</param>
    /// <param name="bodyStartIndex">Index in <paramref name="content"/> of the first character after the opening brace, or 0 when no Up method is found.</param>
    /// <returns>The body text, or null when no Up method is found or its braces are unbalanced.</returns>
    internal static string? ExtractUpMethodBody(string content, out string? parameterName, out int bodyStartIndex)
    {
        var signatureMatch = UpMethodSignatureRegex.Match(content);
        bodyStartIndex = signatureMatch.Success ? signatureMatch.Index + signatureMatch.Length : 0;
        return ExtractMethodBody(content, UpMethodSignatureRegex, out parameterName);
    }

    private static string? ExtractMethodBody(string content, Regex signatureRegex, out string? parameterName)
    {
        var signatureMatch = signatureRegex.Match(content);
        if (!signatureMatch.Success)
        {
            parameterName = null;
            return null;
        }

        parameterName = signatureMatch.Groups["parameter"].Value;
        var bodyStart = signatureMatch.Index + signatureMatch.Length;
        var depth = 1;

        for (var index = bodyStart; index < content.Length; index++)
        {
            if (content[index] == '/' && index + 1 < content.Length)
            {
                if (content[index + 1] == '/')
                {
                    index = SkipLineComment(content, index + 2);
                    continue;
                }

                if (content[index + 1] == '*')
                {
                    index = SkipBlockComment(content, index + 2);
                    continue;
                }
            }

            if (content[index] == '\'')
            {
                index = SkipCharacterLiteral(content, index + 1);
                continue;
            }

            if (content[index] == '"')
            {
                index = SkipStringLiteral(content, index);
                continue;
            }

            if (content[index] == '{')
            {
                depth++;
            }
            else if (content[index] == '}' && --depth == 0)
            {
                return content[bodyStart..index];
            }
        }

        return null;
    }

    private static int SkipLineComment(string content, int index)
    {
        while (index < content.Length && content[index] != '\n')
        {
            index++;
        }

        return index;
    }

    private static int SkipBlockComment(string content, int index)
    {
        while (index + 1 < content.Length)
        {
            if (content[index] == '*' && content[index + 1] == '/')
            {
                return index + 1;
            }

            index++;
        }

        return content.Length - 1;
    }

    private static int SkipCharacterLiteral(string content, int index)
    {
        while (index < content.Length)
        {
            if (content[index] == '\\')
            {
                index += 2;
                continue;
            }

            if (content[index] == '\'')
            {
                return index;
            }

            index++;
        }

        return content.Length - 1;
    }

    private static int SkipStringLiteral(string content, int quoteIndex)
    {
        var quoteCount = 1;
        while (quoteIndex + quoteCount < content.Length && content[quoteIndex + quoteCount] == '"')
        {
            quoteCount++;
        }

        if (quoteCount >= 3)
        {
            for (var index = quoteIndex + quoteCount; index < content.Length; index++)
            {
                var closingQuoteCount = 0;
                while (index + closingQuoteCount < content.Length && content[index + closingQuoteCount] == '"')
                {
                    closingQuoteCount++;
                }

                if (closingQuoteCount >= quoteCount)
                {
                    return index + quoteCount - 1;
                }
            }

            return content.Length - 1;
        }

        var isVerbatim = quoteIndex > 0 && content[quoteIndex - 1] == '@';
        for (var index = quoteIndex + 1; index < content.Length; index++)
        {
            if (isVerbatim && content[index] == '"' && index + 1 < content.Length && content[index + 1] == '"')
            {
                index++;
                continue;
            }

            if (!isVerbatim && content[index] == '\\')
            {
                index++;
                continue;
            }

            if (content[index] == '"')
            {
                return index;
            }
        }

        return content.Length - 1;
    }

    /// <summary>
    /// Returns the index of the last character of a comment or literal starting at <paramref name="index"/>,
    /// or -1 when the character does not start one.
    /// </summary>
    private static int SkipNonCodeToken(string content, int index)
    {
        if (content[index] == '/' && index + 1 < content.Length)
        {
            if (content[index + 1] == '/')
            {
                return SkipLineComment(content, index + 2);
            }

            if (content[index + 1] == '*')
            {
                return SkipBlockComment(content, index + 2);
            }
        }

        if (content[index] == '\'')
        {
            return SkipCharacterLiteral(content, index + 1);
        }

        if (content[index] == '"')
        {
            return SkipStringLiteral(content, index);
        }

        return -1;
    }

    /// <summary>
    /// Finds every <c>{parameterName}.Name(...)</c> or <c>{parameterName}.Name&lt;...&gt;(...)</c> call in a method body.
    /// Each returned string spans from the parameter name to the matching closing parenthesis.
    /// </summary>
    private static List<string> ExtractMigrationBuilderOperations(string methodBody, string parameterName)
    {
        var operations = new List<string>();
        var prefix = parameterName + ".";

        for (var index = 0; index < methodBody.Length; index++)
        {
            var skipTo = SkipNonCodeToken(methodBody, index);
            if (skipTo >= 0)
            {
                index = skipTo;
                continue;
            }

            if (index > 0 && (IsIdentifierChar(methodBody[index - 1]) || methodBody[index - 1] == '.'))
            {
                continue;
            }

            if (!methodBody.AsSpan(index).StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            var closeIndex = FindOperationEnd(methodBody, index + prefix.Length);
            if (closeIndex < 0)
            {
                continue;
            }

            operations.Add(methodBody[index..(closeIndex + 1)]);
            index = closeIndex;
        }

        return operations;
    }

    /// <summary>
    /// Given the index just after <c>parameter.</c>, returns the index of the ')' closing the call, or -1 if
    /// the text there is not a call.
    /// </summary>
    private static int FindOperationEnd(string content, int nameIndex)
    {
        var index = nameIndex;
        while (index < content.Length && IsIdentifierChar(content[index]))
        {
            index++;
        }

        if (index == nameIndex)
        {
            return -1;
        }

        index = SkipWhitespace(content, index);
        if (index < content.Length && content[index] == '<')
        {
            var typeArgumentsEnd = SkipTypeArguments(content, index);
            if (typeArgumentsEnd < 0)
            {
                return -1;
            }

            index = SkipWhitespace(content, typeArgumentsEnd + 1);
        }

        if (index >= content.Length || content[index] != '(')
        {
            return -1;
        }

        return FindClosingParenthesis(content, index);
    }

    /// <summary>
    /// Returns the index of the '>' matching the '&lt;' at <paramref name="openIndex"/>, or -1 if unbalanced.
    /// </summary>
    private static int SkipTypeArguments(string content, int openIndex)
    {
        var depth = 0;
        for (var index = openIndex; index < content.Length; index++)
        {
            if (content[index] == '<')
            {
                depth++;
            }
            else if (content[index] == '>' && --depth == 0)
            {
                return index;
            }
        }

        return -1;
    }

    /// <summary>
    /// Returns the index of the ')' matching the '(' at <paramref name="openIndex"/>, ignoring parentheses inside
    /// comments and literals. Returns -1 if unbalanced.
    /// </summary>
    private static int FindClosingParenthesis(string content, int openIndex)
    {
        var depth = 0;
        for (var index = openIndex; index < content.Length; index++)
        {
            var skipTo = SkipNonCodeToken(content, index);
            if (skipTo >= 0)
            {
                index = skipTo;
                continue;
            }

            if (content[index] == '(')
            {
                depth++;
            }
            else if (content[index] == ')' && --depth == 0)
            {
                return index;
            }
        }

        return -1;
    }

    private static int SkipWhitespace(string content, int index)
    {
        while (index < content.Length && char.IsWhiteSpace(content[index]))
        {
            index++;
        }

        return index;
    }

    private static bool IsIdentifierChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    /// <summary>
    /// Gets the sequence number for a migration based on timestamp.
    /// </summary>
    public int GetMigrationSequence(string migrationId)
    {
        if (string.IsNullOrEmpty(migrationId) || migrationId.Length < 14)
            return 0;

        if (long.TryParse(migrationId[..14], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var timestamp))
        {
            return (int)(timestamp % int.MaxValue);
        }

        return 0;
    }
}
