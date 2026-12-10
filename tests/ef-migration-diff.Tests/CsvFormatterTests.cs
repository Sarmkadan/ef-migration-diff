#nullable enable
using System.Globalization;
using EfMigrationDiff.Formatters;
using FluentAssertions;

namespace EfMigrationDiff.Tests;

/// <summary>
/// Tests for <see cref="CsvFormatter"/> culture-invariant output, CSV injection neutralisation and quoting.
/// </summary>
public class CsvFormatterTests
{
    /// <summary>
    /// Verifies that numbers and dates are written with invariant formatting while <c>CurrentCulture</c> is de-DE.
    /// </summary>
    [Fact]
    public void Format_UnderGermanCulture_WritesInvariantNumbersAndDates()
    {
        // Arrange
        var original = CultureInfo.CurrentCulture;
        var rows = new[]
        {
            new NumericRow
            {
                Ratio = 1.5,
                Total = 1234.5m,
                Created = new DateTime(2026, 12, 10, 8, 30, 0, DateTimeKind.Unspecified),
                Offset = new DateTimeOffset(2026, 12, 10, 8, 30, 0, TimeSpan.Zero),
            },
        };
        var formatter = new CsvFormatter(lineSeparator: "\n");

        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");

            // Guard: make sure the culture really uses a comma decimal separator, otherwise the test proves nothing.
            (1.5).ToString(CultureInfo.CurrentCulture).Should().Be("1,5");

            // Act
            var csv = formatter.Format(rows);

            // Assert
            csv.Should().Be(
                "Ratio,Total,Created,Offset\n" +
                "1.5,1234.5,2026-12-10T08:30:00.0000000,2026-12-10T08:30:00.0000000+00:00");
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    /// <summary>
    /// Verifies that values starting with a spreadsheet formula trigger are prefixed with a single quote.
    /// </summary>
    [Theory]
    [InlineData("=cmd|' /C calc'!A0", "'=cmd|' /C calc'!A0")]
    [InlineData("+1+1", "'+1+1")]
    [InlineData("-2+3", "'-2+3")]
    [InlineData("@SUM(1+1)", "'@SUM(1+1)")]
    [InlineData("\t=1", "'\t=1")]
    [InlineData("\r=1", "\"'\r=1\"")]
    public void FormatRow_ValueStartingWithFormulaTrigger_IsPrefixedWithSingleQuote(string input, string expected)
    {
        // Arrange
        var formatter = new CsvFormatter(includeHeaders: false);

        // Act
        var line = formatter.FormatRow(new TextRow { Text = input });

        // Assert
        line.Should().Be(expected);
    }

    /// <summary>
    /// Verifies that a formula trigger that is not the first character is left untouched.
    /// </summary>
    [Fact]
    public void FormatRow_FormulaCharacterNotAtStart_IsNotPrefixed()
    {
        // Arrange
        var formatter = new CsvFormatter(includeHeaders: false);

        // Act
        var line = formatter.FormatRow(new TextRow { Text = "a=b+c" });

        // Assert
        line.Should().Be("a=b+c");
    }

    /// <summary>
    /// Verifies that a formula-prefixed value is still quoted and its embedded quotes doubled.
    /// </summary>
    [Fact]
    public void FormatRow_FormulaValueWithQuotes_IsNeutralisedAndQuoted()
    {
        // Arrange
        var formatter = new CsvFormatter(includeHeaders: false);

        // Act
        var line = formatter.FormatRow(new TextRow { Text = "=\"x\",y" });

        // Assert
        line.Should().Be("\"'=\"\"x\"\",y\"");
    }

    /// <summary>
    /// Verifies that embedded quotes and line breaks cause the value to be wrapped in quotes with doubled quotes.
    /// </summary>
    [Fact]
    public void FormatRow_ValueWithQuotesAndNewlines_IsQuotedAndEscaped()
    {
        // Arrange
        var formatter = new CsvFormatter(includeHeaders: false);

        // Act
        var line = formatter.FormatRow(new TextRow { Text = "say \"hi\"\nnext line" });

        // Assert
        line.Should().Be("\"say \"\"hi\"\"\nnext line\"");
    }

    /// <summary>
    /// Verifies that a custom delimiter is used for separating values and triggers quoting only for itself.
    /// </summary>
    [Fact]
    public void Format_WithCustomDelimiter_SeparatesValuesAndQuotesOnlyDelimiterOccurrences()
    {
        // Arrange
        var rows = new[] { new PairRow { Left = "a,b", Right = "x;y" } };
        var formatter = new CsvFormatter(delimiter: ";", includeHeaders: false, lineSeparator: "\n");

        // Act
        var csv = formatter.Format(rows);

        // Assert
        csv.Should().Be("a,b;\"x;y\"");
    }

    /// <summary>
    /// Simple row with a single text column.
    /// </summary>
    private sealed class TextRow
    {
        public string Text { get; set; } = string.Empty;
    }

    /// <summary>
    /// Row with numeric and date columns used to check culture-invariant output.
    /// </summary>
    private sealed class NumericRow
    {
        public double Ratio { get; set; }
        public decimal Total { get; set; }
        public DateTime Created { get; set; }
        public DateTimeOffset Offset { get; set; }
    }

    /// <summary>
    /// Row with two text columns used to check custom delimiters.
    /// </summary>
    private sealed class PairRow
    {
        public string Left { get; set; } = string.Empty;
        public string Right { get; set; } = string.Empty;
    }
}
