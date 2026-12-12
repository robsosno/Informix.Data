using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Informix.Data;
using Informix.Data.Sqli;
using Informix.Data.Text;
using Informix.Data.Types;
using Informix.Data.Wire;
using Xunit;
using static Informix.Data.Tests.SqliStatementKit;

namespace Informix.Data.Tests;

/// <summary>
/// <see cref="IfxUnl"/>: the file format and the per-type conversions run over an in-memory cursor,
/// the load's exchange with the server over the scripted transport.
/// </summary>
public class IfxUnlTests
{
    private sealed class FakeCursor(IfxColumnMetadata[] columns, params object[][] rows) : IIfxResultCursor
    {
        private int _row = -1;
        public IReadOnlyList<IfxColumnMetadata> Columns => columns;
        public bool Read() => ++_row < rows.Length;
        public object GetValue(int ordinal) => rows[_row][ordinal];
        public byte[]? GetRawBytes(int ordinal) => null;
        public double? GetDecimalAsDouble(int ordinal) => null;
        public byte[]? GetSmartLobLocator(int ordinal) => null;
        public int RecordsAffected => -1;
        public bool HasRows => rows.Length > 0;
        public void Dispose() { }
    }

    private static IfxColumnMetadata Column(SqliTypeCode type, int length = 0, short qualifier = 0) =>
        new() { Name = type.ToString().ToLowerInvariant(), SqliTypeCode = type, Length = length, PrecisionScale = qualifier };

    private static string Unload(IfxColumnMetadata[] columns, object[][] rows, IfxUnlOptions? options = null)
    {
        using var reader = new IfxDataReader(new FakeCursor(columns, rows));
        var output = new StringWriter();
        Assert.Equal(rows.Length, IfxUnl.Unload(reader, output, options));
        return output.ToString();
    }

    private static List<string?[]> Records(string text, char delimiter = '|')
    {
        var reader = new UnlRecordReader(new StringReader(text), delimiter);
        var records = new List<string?[]>();
        var fields = new List<string?>();
        while (reader.Read(fields))
            records.Add([.. fields]);
        return records;
    }

    private static object? Parse(IfxColumnMetadata column, string text, IfxTextFormat? format = null) =>
        UnlColumn.CreateAll([column], format ?? IfxTextFormat.Default, Encoding.UTF8)[0].Parse(text);

    // ---- every type, both ways ----

    private static readonly short YearToMinute = IfxQualifier.ForDateTime(IfxTimeUnit.Year, IfxTimeUnit.Minute);
    private static readonly short YearToFraction3 = IfxQualifier.ForDateTime(IfxTimeUnit.Year, IfxTimeUnit.Fraction3);
    private static readonly short HourToMinute = IfxQualifier.ForDateTime(IfxTimeUnit.Hour, IfxTimeUnit.Minute);
    private static readonly short Day3ToMinute = IfxQualifier.ForInterval(3, IfxTimeUnit.Day, IfxTimeUnit.Minute);
    private static readonly short Minute3ToFraction2 = IfxQualifier.ForInterval(3, IfxTimeUnit.Minute, IfxTimeUnit.Fraction2);

    public static TheoryData<string, object, string> Scalars() => new()
    {
        { "char", "ab   ", "ab" },
        { "varchar", "ab  ", "ab  " },
        { "smallint", (short)-5, "-5" },
        { "int", 123456, "123456" },
        { "serial", 70000, "70000" },
        { "bigint", -9876543210L, "-9876543210" },
        { "decimal", 12.5m, "12.50" },
        { "money", -0.5m, "-0.50" },
        { "float", 0.1d, "0.1" },
        { "smallfloat", 0.1f, "0.1" },
        { "bool", true, "t" },
        { "bool", false, "f" },
        { "date", new DateOnly(2008, 12, 31), "12/31/2008" },
        { "minute", new DateTime(2008, 12, 31, 13, 34, 0), "2008-12-31 13:34" },
        { "fraction3", new DateTime(2008, 12, 31, 13, 34, 5).AddMilliseconds(120), "2008-12-31 13:34:05.120" },
        { "time", new TimeOnly(7, 5), "07:05" },
        { "interval", new TimeSpan(12, 3, 4, 0), "12 03:04" },
        { "interval", -new TimeSpan(12, 3, 4, 0), "-12 03:04" },
        { "minutes", new TimeSpan(0, 2, 5, 6, 780), "125:06.78" },
    };

    private static IfxColumnMetadata ColumnOf(string name) => name switch
    {
        "char" => Column(SqliTypeCode.Char, 5),
        "varchar" => Column(SqliTypeCode.VarChar, (2 << 8) | 20),
        "smallint" => Column(SqliTypeCode.SmallInt, 2),
        "int" => Column(SqliTypeCode.Int, 4),
        "serial" => Column(SqliTypeCode.Serial, 4),
        "bigint" => Column(SqliTypeCode.BigInt, 8),
        "decimal" => Column(SqliTypeCode.Decimal, (12 << 8) | 2),
        "money" => Column(SqliTypeCode.Money, (16 << 8) | 2),
        "float" => Column(SqliTypeCode.Float, 8),
        "smallfloat" => Column(SqliTypeCode.SmFloat, 4),
        "bool" => Column(SqliTypeCode.Bool, 1),
        "date" => Column(SqliTypeCode.Date, 4),
        "minute" => Column(SqliTypeCode.DateTime, YearToMinute, YearToMinute),
        "fraction3" => Column(SqliTypeCode.DateTime, YearToFraction3, YearToFraction3),
        "time" => Column(SqliTypeCode.DateTime, HourToMinute, HourToMinute),
        "interval" => Column(SqliTypeCode.Interval, Day3ToMinute, Day3ToMinute),
        "minutes" => Column(SqliTypeCode.Interval, Minute3ToFraction2, Minute3ToFraction2),
        _ => throw new ArgumentException(name),
    };

    [Theory]
    [MemberData(nameof(Scalars))]
    public void A_value_is_written_by_its_column_type_and_reads_back(string type, object value, string text)
    {
        var column = ColumnOf(type);
        Assert.Equal(text + "|\n", Unload([column], [[value]]));

        object? parsed = Parse(column, text);
        object expected = value switch
        {
            string s when type == "char" => s.TrimEnd(),
            decimal d => new IfxDecimal(d),
            DateTime dt => new IfxDateTime(dt, column.PrecisionScale).Ticks,
            TimeSpan ts => (decimal)ts.Ticks,
            TimeOnly or string or bool or float or double or DateOnly => value,
            _ => Convert.ToInt64(value),
        };
        object? actual = parsed switch
        {
            IfxDateTime dt when value is TimeOnly => TimeOnly.FromDateTime(new DateTime(dt.Ticks)),
            IfxDateTime dt => dt.Ticks,
            IfxTimeSpan ts => (decimal)ts.Ticks,
            int i => (long)i,
            _ => parsed,
        };
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Year_to_month_intervals_round_trip()
    {
        short qualifier = IfxQualifier.ForInterval(4, IfxTimeUnit.Year, IfxTimeUnit.Month);
        var column = Column(SqliTypeCode.Interval, qualifier, qualifier);
        var value = Assert.IsType<IfxMonthSpan>(Parse(column, "12-07"));
        Assert.Equal("12-07|\n", Unload([column], [[value]]));
    }

    [Fact]
    public void Formats_follow_the_options()
    {
        var options = new IfxUnlOptions
        {
            Delimiter = ';',
            TextFormat = new IfxTextFormat { DbDate = "DMY4.", DecimalSeparator = ',' },
        };
        Assert.Equal("31.12.2008;1,50;0,25;\n", Unload(
            [ColumnOf("date"), ColumnOf("decimal"), ColumnOf("float")],
            [[new DateOnly(2008, 12, 31), 1.5m, 0.25d]], options));
        Assert.Equal(0.25d, Parse(ColumnOf("float"), "0,25", options.TextFormat));
    }

    // ---- the file format ----

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\\")]
    [InlineData("\\ ")]
    [InlineData("a|b\\c")]
    [InlineData("two\nlines")]
    [InlineData("crlf\r\nline")]
    [InlineData("ends with cr\r")]
    [InlineData("\n")]
    public void Text_survives_the_round_trip_unchanged(string value)
    {
        string file = Unload([ColumnOf("varchar"), ColumnOf("int")], [[value, 1], [DBNull.Value, 2]]);
        var records = Records(file);
        Assert.Equal(2, records.Count);
        Assert.Equal(new string?[] { value, "1" }, records[0]!);
        Assert.Equal(new string?[] { null, "2" }, records[1]!);
    }

    [Fact]
    public void Null_and_the_empty_string_are_different_fields()
    {
        Assert.Equal("|\\ |\n", Unload([ColumnOf("varchar"), ColumnOf("varchar")], [[DBNull.Value, ""]]));
        // A CHAR of nothing but padding is not NULL either.
        Assert.Equal("\\ |\n", Unload([ColumnOf("char")], [["     "]]));
    }

    [Fact]
    public void The_reader_accepts_crlf_a_missing_last_delimiter_and_empty_lines()
    {
        var records = Records("1|a|\r\n\r\n2|b\r\n3|x\\\r\ny|");
        Assert.Equal(3, records.Count);
        Assert.Equal(new string?[] { "1", "a" }, records[0]!);
        Assert.Equal(new string?[] { "2", "b" }, records[1]!);
        Assert.Equal(new string?[] { "3", "x\ny" }, records[2]!);
        Assert.Empty(Records(""));
    }

    [Fact]
    public void Records_may_cross_the_read_buffer()
    {
        string big = new('x', 40_000);
        var records = Records($"{big}|1|\n{big}\\|{big}|2|\n");
        Assert.Equal(new string?[] { big, "1" }, records[0]!);
        Assert.Equal(new string?[] { big + "|" + big, "2" }, records[1]!);
    }

    [Theory]
    [InlineData('\\')]
    [InlineData('\n')]
    [InlineData('7')]
    [InlineData('a')]
    public void Delimiters_Informix_forbids_are_rejected(char delimiter) =>
        Assert.Throws<ArgumentException>(() => Unload([ColumnOf("int")], [], new IfxUnlOptions { Delimiter = delimiter }));

    [Theory]
    [InlineData((short)SqliTypeCode.Text)]
    [InlineData((short)SqliTypeCode.Byte)]
    [InlineData((short)SqliTypeCode.Clob)]
    [InlineData((short)SqliTypeCode.Json)]
    [InlineData((short)SqliTypeCode.Row)]
    public void An_unsupported_type_is_refused_before_the_first_row(short type)
    {
        var e = Assert.Throws<NotSupportedException>(() => Unload([Column((SqliTypeCode)type)], []));
        Assert.Contains(((SqliTypeCode)type).ToString().ToLowerInvariant(), e.Message);
    }

    [Fact]
    public void Unload_reports_full_batches_only()
    {
        var seen = new List<long>();
        object[][] rows = [[1], [2], [3], [4], [5]];
        Unload([ColumnOf("int")], rows, new IfxUnlOptions { BatchSize = 2, OnBatch = seen.Add });
        Assert.Equal([2L, 4L], seen);
    }

    [Theory]
    [InlineData("char", "abcdef")]
    [InlineData("varchar", "123456789012345678901")]
    [InlineData("smallint", "40000")]
    [InlineData("int", "3000000000")]
    [InlineData("smallfloat", "1e300")]
    [InlineData("bool", "x")]
    [InlineData("date", "13/13/2008")]
    [InlineData("float", "abc")]
    public void A_value_that_does_not_fit_the_column_is_an_error(string type, string text) =>
        Assert.ThrowsAny<Exception>(() => Parse(ColumnOf(type), text));

    // ---- load: the exchange with the server ----

    private static readonly Col[] TwoInts =
        [new("a", (short)SqliTypeCode.Int, 4, 0), new("b", (short)SqliTypeCode.Int, 4, 4)];
    private static readonly Col[] IntVarchar =
        [new("a", (short)SqliTypeCode.Int, 4, 0), new("s", (short)SqliTypeCode.VarChar, 20, 4)];

    // SELECT ... WHERE 1 = 0: prepare, an empty fetch, release. With a variable-length column the open is answered first.
    private static byte[] DescribeTable(Col[] columns) => Join(
        DescribeFrame((short)SqliStatementType.Select, stmtId: 1, tupleSize: 24, columns), DoneFrame(), EotFrame(),
        columns == IntVarchar ? EotFrame() : [],
        DoneFrame(), CloseFrame(), EotFrame(),
        EotFrame());

    private static byte[] PrepareInsert(Col[] columns) => Join(
        DescribeFrame((short)SqliStatementType.Insert, stmtId: 2, tupleSize: (short)(columns == TwoInts ? 8 : 24), columns),
        DoneFrame(), EotFrame());

    private static byte[] PutReply(int rows) => Join(DoneFrame(rows: rows), EotFrame());

    private static byte[] PutErr(int rowsInserted, short sqlcode, short isam)
    {
        var ms = new MemoryStream();
        var w = new IfxWireWriter(ms);
        w.WriteInt16((short)SqliMessage.PutErr);
        w.WriteInt32(rowsInserted);
        w.WriteInt16(sqlcode);
        w.WriteInt16(isam);
        w.WriteInt32(0);
        w.WriteChar("informix.u100_1");
        w.WriteInt16((short)SqliMessage.Eot);
        return ms.ToArray();
    }

    private static TextReader Lines(params string[] lines) => new StringReader(string.Concat(lines.Select(l => l + "\n")));

    [Fact]
    public void Load_inserts_every_record()
    {
        byte[] script = Join(DescribeTable(TwoInts), PrepareInsert(TwoInts), EotFrame(), PutReply(3), EotFrame(), EotFrame());
        using var cn = OpenConnection(script, out var duplex);
        Assert.Equal(3, IfxUnl.Load(cn, "t", Lines("1|10|", "2||", "3|30|"), ["a", "b"]));

        string sent = Encoding.Latin1.GetString(duplex.Output.ToArray());
        Assert.Contains("SELECT a, b FROM t WHERE 1 = 0", sent);
        Assert.Contains("INSERT INTO t (a, b) VALUES (?, ?)", sent);
        Assert.False(cn.SqliSession!.InsertCursorOpen);
    }

    [Fact]
    public void A_duplicate_key_names_its_record_across_batches()
    {
        // Two records went with the first batch; in the second flush the server took one and refused the next.
        byte[] script = Join(DescribeTable(TwoInts), PrepareInsert(TwoInts), EotFrame(),
            PutReply(2), PutErr(rowsInserted: 1, -268, -100), EotFrame());
        using var cn = OpenConnection(script, out _);
        var batches = new List<long>();

        var e = Assert.Throws<IfxLoadException>(() => IfxUnl.Load(cn, "t",
            Lines("1|1|", "2|2|", "3|3|", "1|4|", "5|5|"), null, new IfxUnlOptions { BatchSize = 2, OnBatch = batches.Add }));

        Assert.Equal(4, e.Row);
        Assert.Equal(-268, e.IfxSqlCode);
        Assert.Equal(-100, e.IsamCode);
        Assert.Null(e.Column);
        Assert.IsType<IfxException>(e.InnerException);
        Assert.Equal([2L], batches);
    }

    [Fact]
    public void The_bind_engine_names_the_record_too()
    {
        byte[] script = Join(DescribeTable(IntVarchar), PrepareInsert(IntVarchar),
            DoneFrame(rows: 1), DoneFrame(rows: 1), ErrorReply(-268, "informix.u100_1"));
        using var cn = OpenConnection(script, out _);
        var e = Assert.Throws<IfxLoadException>(() => IfxUnl.Load(cn, "t", Lines("1|a|", "2|b|", "2|c|", "4|d|")));
        Assert.Equal(3, e.Row);
        Assert.Equal(-268, e.IfxSqlCode);
    }

    [Fact]
    public void A_locked_table_and_a_missing_one_have_no_row()
    {
        byte[] script = Join(DescribeTable(TwoInts), PrepareInsert(TwoInts), EotFrame(), PutErr(0, -271, -113), EotFrame());
        using (var cn = OpenConnection(script, out _))
        {
            var e = Assert.Throws<IfxLoadException>(() => IfxUnl.Load(cn, "t", Lines("1|1|")));
            Assert.Equal(0, e.Row);
            Assert.True(e.IsTransient);
        }
        using (var cn = OpenConnection(ErrorReply(-206, "t"), out _))
        {
            var e = Assert.Throws<IfxLoadException>(() => IfxUnl.Load(cn, "t", Lines("1|1|")));
            Assert.Equal((0L, -206), (e.Row, e.IfxSqlCode));
        }
    }

    [Fact]
    public void A_locked_row_is_named()
    {
        byte[] script = Join(DescribeTable(TwoInts), PrepareInsert(TwoInts), EotFrame(), PutErr(1, -271, -107), EotFrame());
        using var cn = OpenConnection(script, out _);
        Assert.Equal(2, Assert.Throws<IfxLoadException>(() => IfxUnl.Load(cn, "t", Lines("1|1|", "2|2|"))).Row);
    }

    [Fact]
    public void A_lost_connection_has_no_row()
    {
        byte[] script = Join(DescribeTable(TwoInts), PrepareInsert(TwoInts), EotFrame()); // nothing answers the PUT
        using var cn = OpenConnection(script, out _);
        var e = Assert.Throws<IfxLoadException>(() => IfxUnl.Load(cn, "t", Lines("1|1|")));
        Assert.Equal(0, e.Row);
        Assert.IsAssignableFrom<IOException>(e.InnerException);
    }

    [Theory]
    [InlineData("x|3|", "a", "x")]
    [InlineData("3|", null, null)]
    public void A_bad_record_is_named_after_the_ones_before_it_were_sent(string bad, string? column, string? text)
    {
        byte[] script = Join(DescribeTable(TwoInts), PrepareInsert(TwoInts), EotFrame(),
            PutReply(2), EotFrame() /*close*/, EotFrame() /*release*/);
        using var cn = OpenConnection(script, out _);
        var e = Assert.Throws<IfxLoadException>(() => IfxUnl.Load(cn, "t", Lines("1|1|", "2|2|", bad, "4|4|")));
        Assert.Equal((3L, column, text), (e.Row, e.Column, e.Text));
        Assert.False(cn.SqliSession!.InsertCursorOpen);
    }

    [Fact]
    public void The_caller_commits_each_batch_in_the_callback()
    {
        byte[] script = Join(
            EotFrame() /*begin*/, DescribeTable(TwoInts), PrepareInsert(TwoInts), EotFrame() /*open*/,
            PutReply(2), EotFrame() /*commit*/, EotFrame() /*begin*/,
            PutReply(1), EotFrame() /*close*/, EotFrame() /*release*/, EotFrame() /*commit*/);
        using var cn = OpenConnection(script, out _);
        var tx = cn.BeginTransaction();
        long rows = IfxUnl.Load(cn, "t", Lines("1|1|", "2|2|", "3|3|"), options: new IfxUnlOptions
        {
            BatchSize = 2,
            OnBatch = _ =>
            {
                tx.Commit();
                tx = cn.BeginTransaction();
            },
        });
        tx.Commit();
        Assert.Equal(3, rows);
    }

    [Fact]
    public void An_exception_from_the_callback_reaches_the_caller_unchanged()
    {
        byte[] script = Join(DescribeTable(TwoInts), PrepareInsert(TwoInts), EotFrame(), PutReply(1), EotFrame(), EotFrame());
        using var cn = OpenConnection(script, out _);
        var cancelled = new OperationCanceledException();
        Assert.Same(cancelled, Assert.Throws<OperationCanceledException>(() => IfxUnl.Load(cn, "t", Lines("1|1|", "2|2|"),
            options: new IfxUnlOptions { BatchSize = 1, OnBatch = _ => throw cancelled })));
        Assert.False(cn.SqliSession!.InsertCursorOpen);
    }

    [Fact]
    public void Files_default_to_utf8_without_a_byte_order_mark()
    {
        string path = Path.GetTempFileName();
        try
        {
            byte[] select = Join(
                DescribeFrame((short)SqliStatementType.Select, stmtId: 1, tupleSize: 4, new Col("a", (short)SqliTypeCode.Int, 4, 0)),
                DoneFrame(), EotFrame(), DoneFrame(), TupleFrame([0, 0, 0, 7]), CloseFrame(), EotFrame(), EotFrame());
            using (var cn = OpenConnection(select, out _))
            using (var cmd = new IfxCommand("select a from t", cn))
                Assert.Equal(1, IfxUnl.Unload(cmd, path));
            Assert.Equal("7|\n"u8.ToArray(), File.ReadAllBytes(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
