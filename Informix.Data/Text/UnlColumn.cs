using System.Globalization;
using System.Text;
using Informix.Data.Sqli;
using Informix.Data.Types;

namespace Informix.Data.Text;

/// <summary>
/// The text conversion of one column in both directions, chosen once from its metadata. This is the
/// only place that says which types an UNLOAD file can carry and how.
/// </summary>
internal sealed class UnlColumn
{
    // The length of a character value travels in a 16-bit word.
    private const int MaxCharacterBytes = short.MaxValue;

    private UnlColumn(IfxColumnMetadata column, IfxType parameterType,
        Func<IfxDataReader, int, string> format, Func<string, object?> parse)
    {
        Name = column.Name;
        ParameterType = parameterType;
        Format = format;
        Parse = parse;
    }

    public string Name { get; }

    /// <summary>The type to declare to <see cref="IfxBulkLoader.DefineParameters"/>.</summary>
    public IfxType ParameterType { get; }

    /// <summary>The text of a non-NULL value, before escaping.</summary>
    public Func<IfxDataReader, int, string> Format { get; }

    /// <summary>The value of an unescaped field that is not SQL NULL.</summary>
    public Func<string, object?> Parse { get; }

    public static UnlColumn[] CreateAll(IReadOnlyList<IfxColumnMetadata> columns, IfxTextFormat format, Encoding encoding)
    {
        var result = new UnlColumn[columns.Count];
        for (int i = 0; i < result.Length; i++)
            result[i] = Create(columns[i], format, encoding);
        return result;
    }

    private static UnlColumn Create(IfxColumnMetadata c, IfxTextFormat f, Encoding encoding)
    {
        short qualifier = c.PrecisionScale;
        var start = (IfxTimeUnit)IfxQualifier.GetStartCode(qualifier);
        var end = (IfxTimeUnit)IfxQualifier.GetEndCode(qualifier);

        switch (c.SqliTypeCode)
        {
            // CHAR is blank-padded by the server; the padding is not part of the file.
            case SqliTypeCode.Char or SqliTypeCode.NChar:
                return new(c, IfxType.Char, (r, i) => r.GetString(i).TrimEnd(' '),
                    s => CheckLength(s.TrimEnd(' '), c.Length, encoding));

            // The length of a VARCHAR is encoded as (min << 8) | max.
            case SqliTypeCode.VarChar or SqliTypeCode.NVarChar:
                return new(c, IfxType.VarChar, (r, i) => r.GetString(i),
                    s => CheckLength(s, c.Length & 0xFF, encoding));

            case SqliTypeCode.LVarChar:
                return new(c, IfxType.LVarChar, (r, i) => r.GetString(i),
                    s => CheckLength(s, MaxCharacterBytes, encoding));

            // ParseInt32 is rstoi, which has the range of a SMALLINT; ParseInt64 is rstol, with that of an INT.
            case SqliTypeCode.SmallInt:
                return new(c, IfxType.SmallInt, FormatInteger, s => IfxTextConvert.ParseInt32(s));
            case SqliTypeCode.Int or SqliTypeCode.Serial:
                return new(c, IfxType.Integer, FormatInteger, s => IfxTextConvert.ParseInt64(s));
            case SqliTypeCode.Int8 or SqliTypeCode.Serial8 or SqliTypeCode.BigInt or SqliTypeCode.BigSerial:
                return new(c, IfxType.BigInt, FormatInteger, s => IfxTextConvert.ParseBigInt(s, f));

            case SqliTypeCode.SmFloat:
                return new(c, IfxType.SmallFloat,
                    (r, i) => FromInvariant(r.GetFloat(i).ToString("R", CultureInfo.InvariantCulture), f),
                    s => ParseFloat(s, f, single: true));
            case SqliTypeCode.Float:
                return new(c, IfxType.Float,
                    (r, i) => FromInvariant(r.GetDouble(i).ToString("R", CultureInfo.InvariantCulture), f),
                    s => ParseFloat(s, f, single: false));

            case SqliTypeCode.Decimal or SqliTypeCode.Money:
                int scale = c.NumericScale is { } n and <= 32 ? n : -1; // a floating DECIMAL(p) has scale 255
                return new(c, IfxType.Decimal, (r, i) => IfxTextConvert.FormatDecimal(r.GetIfxDecimal(i), scale, f),
                    s => IfxTextConvert.ParseDecimal(s, f));

            case SqliTypeCode.Bool:
                return new(c, IfxType.Boolean, (r, i) => r.GetBoolean(i) ? "t" : "f", ParseBoolean);

            case SqliTypeCode.Date:
                return new(c, IfxType.Date, (r, i) => IfxTextConvert.FormatDate(r.GetFieldValue<DateOnly>(i), f),
                    s => IfxTextConvert.ParseDate(s, f));

            case SqliTypeCode.DateTime:
                // A DateTime has no qualifier, the column does. A time-only column reads as a TimeOnly.
                return new(c, IfxType.DateTime,
                    (r, i) => IfxTextConvert.FormatDateTime(
                        start >= IfxTimeUnit.Hour ? r.GetIfxDateTime(i) : new IfxDateTime(r.GetDateTime(i), qualifier), f),
                    s => IfxTextConvert.ParseDateTime(s, start, end, f));

            // intoasc pads the leading field; an UNLOAD file does not.
            case SqliTypeCode.Interval when start < IfxTimeUnit.Day:
                return new(c, IfxType.IntervalYearMonth,
                    (r, i) => IfxTextConvert.FormatInterval(r.GetIfxMonthSpan(i)).Trim(),
                    s => IfxTextConvert.ParseYearMonthInterval(s, start, end, IfxQualifier.GetLeadingFieldWidth(qualifier)));
            case SqliTypeCode.Interval:
                return new(c, IfxType.IntervalDayFraction,
                    (r, i) => IfxTextConvert.FormatInterval(WithQualifier(r.GetTimeSpan(i), qualifier)).Trim(),
                    s => IfxTextConvert.ParseDayTimeInterval(s, start, end, IfxQualifier.GetLeadingFieldWidth(qualifier)));

            default:
                throw new NotSupportedException(
                    $"Column '{c.Name}' ({c.DataTypeName}) cannot be unloaded or loaded as a text field.");
        }
    }

    private static string FormatInteger(IfxDataReader r, int i) => r.GetInt64(i).ToString(CultureInfo.InvariantCulture);

    private static IfxTimeSpan WithQualifier(TimeSpan value, short qualifier) =>
        new(new IfxIntervalDayFraction(
            value.Ticks / TimeSpan.TicksPerSecond, value.Ticks % TimeSpan.TicksPerSecond * 100, qualifier));

    // Without this check the server may cut the value silently.
    private static string CheckLength(string s, int maxBytes, Encoding encoding)
    {
        int bytes = encoding.GetByteCount(s);
        return bytes <= maxBytes
            ? s
            : throw new OverflowException($"The text has {bytes} byte(s); the column takes at most {maxBytes}.");
    }

    private static object? ParseBoolean(string s) => s.Trim() switch
    {
        "" => null,
        "t" or "T" => true,
        "f" or "F" => false,
        _ => throw new FormatException("A BOOLEAN is written as 't' or 'f'."),
    };

    // A floating-point number uses the same decimal separator as a DECIMAL.
    private static string FromInvariant(string s, IfxTextFormat f) =>
        f.DecimalSeparator == '.' ? s : s.Replace('.', f.DecimalSeparator);

    private static object? ParseFloat(string s, IfxTextFormat f, bool single)
    {
        if (string.IsNullOrWhiteSpace(s))
            return null;
        string text = f.DecimalSeparator == '.' ? s : s.Replace(f.DecimalSeparator, '.');
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
            throw new FormatException("The text is not a floating-point number.");
        // Parsed as a float directly, so the value is not rounded twice.
        float narrow = single ? float.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture) : 0f;
        if (!double.IsFinite(value) || !float.IsFinite(narrow))
            throw new OverflowException("The number does not fit the column's type.");
        return single ? narrow : (object)value;
    }
}
