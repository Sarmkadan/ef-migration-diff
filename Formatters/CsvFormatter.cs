#nullable enable
using System.Globalization;
using System.Reflection;
using EfMigrationDiff.Extensions;

namespace EfMigrationDiff.Formatters;

/// <summary>
/// CSV formatter for exporting data in comma-separated values format.
/// Handles complex objects through reflection and property extraction.
/// Properly escapes values containing special characters.
/// </summary>
public class CsvFormatter
{
    private const string DefaultDelimiter = ",";
    private const string Quote = "\"";
    private const string EscapedQuote = "\"\"";
    private const string CollectionSeparator = ";";
    private const string TrueValue = "true";
    private const string FalseValue = "false";
    private const string ErrorValue = "[Error]";
    private const string DateTimeFormat = "O";
    private const string FormulaPrefix = "'";
    private const string FormulaTriggers = "=+-@\t\r";

    private readonly string _delimiter;
    private readonly string _lineSeparator;
    private readonly bool _includeHeaders;

    /// <summary>
    /// Initializes a new instance of the <see cref="CsvFormatter"/> class.
    /// </summary>
    /// <param name="delimiter">The string used to separate values within a row. Defaults to a comma.</param>
    /// <param name="includeHeaders">Whether <see cref="Format{T}"/> writes a header row with property names.</param>
    /// <param name="lineSeparator">The string used to separate rows. Defaults to <see cref="Environment.NewLine"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="delimiter"/> is <see langword="null"/>.</exception>
    public CsvFormatter(string delimiter = DefaultDelimiter, bool includeHeaders = true, string? lineSeparator = null)
    {
        ArgumentNullException.ThrowIfNull(delimiter);

        _delimiter = delimiter;
        _includeHeaders = includeHeaders;
        _lineSeparator = lineSeparator ?? Environment.NewLine;
    }

    /// <summary>
    /// Formats a collection of objects as CSV.
    /// </summary>
    public string Format<T>(IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        var itemList = items.ToList();
        if (!itemList.Any())
            return string.Empty;

        var type = typeof(T);
        var properties = type.GetPublicProperties();

        var lines = new List<string>();

        // Add headers if requested
        if (_includeHeaders)
        {
            var headers = properties.Select(p => EscapeCsvValue(p.Name));
            lines.Add(string.Join(_delimiter, headers));
        }

        // Add data rows
        foreach (var item in itemList)
        {
            var values = properties.Select(p => EscapeCsvValue(GetPropertyValueAsString(item, p)));
            lines.Add(string.Join(_delimiter, values));
        }

        return string.Join(_lineSeparator, lines);
    }

    /// <summary>
    /// Formats a single object as a CSV row.
    /// </summary>
    public string FormatRow<T>(T item)
    {
        ArgumentNullException.ThrowIfNull(item);

        var type = typeof(T);
        var properties = type.GetPublicProperties();
        var values = properties.Select(p => EscapeCsvValue(GetPropertyValueAsString(item, p)));
        return string.Join(_delimiter, values);
    }

    /// <summary>
    /// Writes CSV data to a file.
    /// </summary>
    public void WriteToFile<T>(string filePath, IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        ArgumentNullException.ThrowIfNull(items);

        var csv = Format(items);
        File.WriteAllText(filePath, csv);
    }

    /// <summary>
    /// Escapes a CSV value by wrapping in quotes if necessary and doubling internal quotes.
    /// Values starting with a formula trigger (<c>=</c>, <c>+</c>, <c>-</c>, <c>@</c>, tab, CR) are prefixed with
    /// a single quote so spreadsheet applications treat them as text (CSV injection guard).
    /// </summary>
    private string EscapeCsvValue(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        if (FormulaTriggers.Contains(value[0]))
            value = FormulaPrefix + value;

        // If value contains delimiter, quotes, or line breaks, wrap in quotes and escape quotes
        if (value.Contains(_delimiter) || value.Contains(Quote) || value.Contains('\n') || value.Contains('\r'))
        {
            return $"{Quote}{value.Replace(Quote, EscapedQuote)}{Quote}";
        }

        return value;
    }

    /// <summary>
    /// Gets the string representation of a property value.
    /// </summary>
    private string GetPropertyValueAsString<T>(T item, PropertyInfo property)
    {
        try
        {
            var value = property.GetValue(item);
            if (value is null)
                return string.Empty;

            if (value is bool b)
                return b ? TrueValue : FalseValue;

            if (value is IEnumerable<object> enumerable && !(value is string))
                return string.Join(CollectionSeparator, enumerable.Select(FormatScalar));

            return FormatScalar(value);
        }
        catch
        {
            return ErrorValue;
        }
    }

    /// <summary>
    /// Formats a non-null scalar with <see cref="CultureInfo.InvariantCulture"/>, so output does not depend on the
    /// current culture's decimal separator, digits or date layout. Null yields an empty string.
    /// </summary>
    private static string FormatScalar(object? value) => value switch
    {
        null => string.Empty,
        DateTime dt => dt.ToString(DateTimeFormat, CultureInfo.InvariantCulture),
        DateTimeOffset dto => dto.ToString(DateTimeFormat, CultureInfo.InvariantCulture),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty,
        _ => value.ToString() ?? string.Empty,
    };
}
