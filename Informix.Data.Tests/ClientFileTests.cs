using System.Data;
using System.Text;
using Informix.Data;
using Informix.Data.Sqli;
using Informix.Data.Wire;
using Xunit;

namespace Informix.Data.Tests;

/// <summary>SQ_FILE: LOTOFILE, FILETOBLOB and FILETOCLOB with the 'client' option.</summary>
public sealed class ClientFileTests : IDisposable
{
    private const int ReadFlags = unchecked((int)0xA0000010), WriteFlags = 0x20000021;

    private readonly string _folder = Directory.CreateTempSubdirectory("ifxfile").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string PathOf(string name) => Path.Combine(_folder, name);

    private static byte[] Frame(Action<IfxWireWriter> write)
    {
        var ms = new MemoryStream();
        var w = new IfxWireWriter(ms);
        write(w);
        w.WriteInt16((short)SqliMessage.Eot);
        return ms.ToArray();
    }

    private static byte[] OpenRequest(string path, int flags) => Frame(w =>
    {
        w.WriteInt16((short)SqliMessage.File);
        w.WriteInt16(0);
        w.WriteChar(path);
        w.WriteInt32(0x1B6);
        w.WriteInt32(flags);
        w.WriteInt32(0);
    });

    private static byte[] CloseRequest() => [0, 98, 0, 1, 0, 12];

    private static byte[] ReadRequest() => Frame(w =>
    {
        w.WriteInt16((short)SqliMessage.File);
        w.WriteInt16(2);
        w.WriteInt16(1024);
        w.WriteInt32(-1);
    });

    private static byte[] WriteRequest(params byte[][] chunks) => Frame(w =>
    {
        w.WriteInt16((short)SqliMessage.File);
        w.WriteInt16(3);
        foreach (byte[] chunk in chunks)
        {
            w.WriteInt16((short)SqliMessage.FileWrite);
            w.WriteInt16((short)chunk.Length);
            w.WritePadded(chunk);
        }
    });

    private static byte[] ServerError(short code) => Frame(w =>
    {
        w.WriteInt16((short)SqliMessage.Err);
        w.WriteInt16(code);
        w.WriteInt16(0);
        w.WriteInt32(0);
        w.WriteChar("");
    });

    private static byte[] Done() => SqliStatementKit.Join(SqliStatementKit.DoneFrame(rows: 1), SqliStatementKit.EotFrame());

    private static int Execute(IfxConnection cn, string sql)
    {
        using var command = cn.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteNonQuery();
    }

    [Fact]
    public void File_is_sent_in_chunks()
    {
        byte[] content = [.. Enumerable.Range(0, 1501).Select(i => (byte)i)];
        File.WriteAllBytes(PathOf("in"), content);
        using var cn = SqliStatementKit.OpenConnection(SqliStatementKit.Join(
            OpenRequest(PathOf("in"), ReadFlags), ReadRequest(), CloseRequest(), Done()), out var duplex);

        Assert.Equal(1, Execute(cn, "INSERT INTO t VALUES (FILETOBLOB('in', 'client'))"));

        byte[] expected = Frame(w =>
        {
            w.WriteInt16((short)SqliMessage.Eot); // opened
            w.WriteInt16((short)SqliMessage.FileRead);
            w.WriteInt32(1501);
            w.WriteInt16((short)SqliMessage.FileRead);
            w.WriteInt16(1024);
            w.WritePadded(content.AsSpan(0, 1024));
            w.WriteInt16((short)SqliMessage.FileRead);
            w.WriteInt16(477);
            w.WritePadded(content.AsSpan(1024));
            w.WriteInt16((short)SqliMessage.Eot);
        }); // Frame's own SQ_EOT answers the close
        Assert.Equal(expected, duplex.Output.ToArray()[^expected.Length..]);
        File.Delete(PathOf("in")); // no longer open
    }

    [Fact]
    public void File_is_written()
    {
        using var cn = SqliStatementKit.OpenConnection(SqliStatementKit.Join(
            OpenRequest(PathOf("out"), WriteFlags), WriteRequest("abc"u8.ToArray(), "de"u8.ToArray()), CloseRequest(), Done()),
            out var duplex);

        Execute(cn, "EXECUTE PROCEDURE p()");

        Assert.Equal("abcde", File.ReadAllText(PathOf("out")));
        Assert.Equal([0, 107, 0, 0, 0, 5, 0, 12, 0, 12], duplex.Output.ToArray()[^10..]);
    }

    [Theory]
    [InlineData("missing", ReadFlags, "", 2)]
    [InlineData("taken", WriteFlags, "", 17)]
    [InlineData("taken", ReadFlags, "Client File Access=false", 13)]
    [InlineData("taken", ReadFlags, "Client File Access=true;Select Only=true", 13)]
    public void Failure_is_reported_to_the_server_and_the_caller(string name, int flags, string settings, short errno)
    {
        File.WriteAllText(PathOf("taken"), "old");
        using var cn = SqliStatementKit.OpenConnection(SqliStatementKit.Join(
            OpenRequest(PathOf(name), flags), ServerError((short)-errno), Done()), out var duplex, settings);

        var ex = Assert.Throws<IfxException>(() => Execute(cn, "UPDATE t SET a = FILETOBLOB('x', 'client')"));

        Assert.Equal(-errno, ex.IfxSqlCode);
        Assert.Contains(PathOf(name), ex.Message);
        Assert.Equal([0, 13, 0, (byte)errno, 0, 0, 0, 0, 0, 0, 0, 0, 0, 12], duplex.Output.ToArray()[^14..]);
        Assert.Equal("old", File.ReadAllText(PathOf("taken")));
        Assert.Equal(ConnectionState.Open, cn.State);
    }

    [Fact]
    public void Batch_sends_statements_that_use_a_file_one_at_a_time()
    {
        File.WriteAllText(PathOf("in"), "x");
        byte[] one = SqliStatementKit.Join(OpenRequest(PathOf("in"), ReadFlags), ReadRequest(), CloseRequest(), Done());
        using var cn = SqliStatementKit.OpenConnection(SqliStatementKit.Join(one, one), out var duplex);
        using var batch = cn.CreateBatch();
        for (int i = 0; i < 2; i++)
        {
            var command = batch.CreateBatchCommand();
            command.CommandText = $"INSERT INTO t VALUES ({i}, filetoclob('in', 'client'))";
            batch.BatchCommands.Add(command);
        }

        Assert.Equal(2, batch.ExecuteNonQuery());

        // The answers about the first file come before the second statement.
        string sent = Encoding.Latin1.GetString(duplex.Output.ToArray());
        int answer = sent.IndexOf("\0\x6a\0\0\0\x01", StringComparison.Ordinal);
        Assert.InRange(answer, sent.IndexOf("(0, file", StringComparison.Ordinal), sent.IndexOf("(1, file", StringComparison.Ordinal));
    }

    [Fact]
    public void File_request_amid_a_batch_breaks_the_connection()
    {
        using var cn = SqliStatementKit.OpenConnection(OpenRequest(PathOf("out"), WriteFlags), out _);
        using var batch = cn.CreateBatch();
        for (int i = 0; i < 2; i++)
        {
            var command = batch.CreateBatchCommand();
            command.CommandText = "EXECUTE PROCEDURE p()"; // nothing here shows that the routine writes a file
            batch.BatchCommands.Add(command);
        }

        var ex = Assert.ThrowsAny<Exception>(() => batch.ExecuteNonQuery());

        Assert.Contains("must run on its own", ex.ToString());
        Assert.Equal(ConnectionState.Broken, cn.State);
        Assert.False(File.Exists(PathOf("out")));
    }
}
