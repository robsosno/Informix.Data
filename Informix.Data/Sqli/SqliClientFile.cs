using System.IO;
using Informix.Data.Wire;

namespace Informix.Data.Sqli;

/// <summary>
/// The client's side of SQ_FILE: while it runs <c>LOTOFILE</c>, <c>FILETOBLOB</c> or <c>FILETOCLOB</c> with the
/// <c>'client'</c> option, the server asks the client to open a file, to read or write its contents and to close it.
/// </summary>
/// <remarks>
/// Every request ends with SQ_EOT and gets one answer; a failure is answered with SQ_ERR and an errno, upon which
/// the server fails the statement with the negated errno and no text. <see cref="TakeError"/> has the real reason.
/// The bytes travel unchanged: no code set conversion is done for a CLOB. Layouts checked against IDS 15.0.1.
/// </remarks>
internal sealed class SqliClientFile(IfxWireReader input, IfxWireWriter output) : IDisposable
{
    private const short Open = 0, Close = 1, ReadFile = 2, WriteFile = 3;

    // Bits of the flags word of an open request.
    private const int FlagExisting = 0x10; // read an existing file
    private const int FlagExclusive = 0x01; // the file must not exist yet

    private const int ErrNoEntry = 2, ErrIo = 5, ErrBadFile = 9, ErrAccess = 13, ErrExists = 17, ErrInvalid = 22,
        ErrTooBig = 27, ErrNoSpace = 28;

    private string _name = "";
    private FileStream? _file;
    private IfxException? _error;

    /// <summary>
    /// Whether the text mentions a function that can use a client file. The server may then send SQ_FILE while the
    /// statement runs, and nothing else may follow the statement in its request.
    /// </summary>
    public static bool IsUsedBy(string sql) =>
        sql.Contains("lotofile", StringComparison.OrdinalIgnoreCase)
        || sql.Contains("filetoblob", StringComparison.OrdinalIgnoreCase)
        || sql.Contains("filetoclob", StringComparison.OrdinalIgnoreCase);

    /// <summary>The reason of the failure last reported to the server, once.</summary>
    public IfxException? TakeError()
    {
        var error = _error;
        _error = null;
        return error;
    }

    /// <summary>Reads one request and writes the answer, all but its closing SQ_EOT.</summary>
    public void Answer(bool allowed, SqliCapabilities caps)
    {
        short operation = input.ReadInt16();
        int errno = operation switch
        {
            Open => AnswerOpen(allowed),
            Close => AnswerClose(),
            ReadFile => AnswerRead(),
            WriteFile => AnswerWrite(),
            _ => throw new IfxException($"Unknown SQ_FILE operation {operation} (-408).", -408),
        };
        if (errno == 0)
            return;
        Dispose();
        output.WriteInt16((short)SqliMessage.Err);
        output.WriteInt16((short)errno);
        output.WriteInt16(0); // isam code
        if (caps.IsRemove64KLimitSupported)
            output.WriteInt32(0); // offset in the statement
        else
            output.WriteInt16(0);
        output.WriteInt16(0); // no message
    }

    /// <summary>Closes a file the server did not close, because the statement failed.</summary>
    public void Dispose()
    {
        var file = _file;
        _file = null;
        try { file?.Dispose(); }
        catch (IOException) { /* the last buffered bytes could not be written; the statement has failed anyway */ }
    }

    private int AnswerOpen(bool allowed)
    {
        Dispose();
        _name = IfxWireConverter.DecodeChar(input.ReadPadded(input.ReadInt16()), input.DbEncoding);
        _ = input.ReadInt32(); // Unix permissions
        int flags = input.ReadInt32();
        int offset = input.ReadInt32();
        ExpectEot();
        if (!allowed)
            return Fail(ErrAccess, "access to client files is turned off for this connection", null);
        return Try(() =>
        {
            bool existing = (flags & FlagExisting) != 0;
            _file = new FileStream(_name,
                existing ? FileMode.Open : (flags & FlagExclusive) != 0 ? FileMode.CreateNew : FileMode.Create,
                existing ? FileAccess.Read : FileAccess.Write, FileShare.Read);
            _file.Position = offset;
        });
    }

    private int AnswerClose()
    {
        ExpectEot();
        return Try(() =>
        {
            var file = _file;
            _file = null;
            file?.Dispose(); // writes what is still buffered
        });
    }

    // The answer announces the total before the data, so a file that shrinks meanwhile ends the conversation.
    private int AnswerRead()
    {
        int chunkSize = input.ReadInt16() & 0xFFFF;
        int amount = input.ReadInt32(); // -1 = the whole file
        ExpectEot();
        if (_file is null)
            return Fail(ErrBadFile, "the file is not open", null);

        long size = _file.Length - _file.Position;
        if (amount >= 0)
            size = Math.Min(size, amount);
        if (size > int.MaxValue)
            return Fail(ErrTooBig, "the file is larger than 2 GB", null);

        output.WriteInt16((short)SqliMessage.FileRead);
        output.WriteInt32((int)size);
        var buffer = new byte[Math.Clamp(chunkSize, 1024, short.MaxValue - 1)];
        while (size > 0)
        {
            int count = (int)Math.Min(size, buffer.Length);
            _file.ReadExactly(buffer, 0, count);
            output.WriteInt16((short)SqliMessage.FileRead);
            output.WriteInt16((short)count);
            output.WritePadded(buffer.AsSpan(0, count));
            size -= count;
        }
        return 0;
    }

    // All the data is read even after a failed write: the next message starts behind it.
    private int AnswerWrite()
    {
        long total = 0;
        int errno = _file is null ? Fail(ErrBadFile, "the file is not open", null) : 0;
        short message;
        while ((message = input.ReadInt16()) == (short)SqliMessage.FileWrite)
        {
            byte[] data = input.ReadPadded(input.ReadInt16() & 0xFFFF);
            total += data.Length;
            if (errno == 0)
                errno = Try(() => _file!.Write(data));
        }
        RequireEot(message);
        if (errno == 0)
        {
            output.WriteInt16((short)SqliMessage.FileWrite);
            output.WriteInt32((int)total);
        }
        return errno;
    }

    private int Try(Action action)
    {
        try
        {
            action();
            return 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            int errno = e switch
            {
                FileNotFoundException or DirectoryNotFoundException => ErrNoEntry,
                UnauthorizedAccessException => ErrAccess,
                IOException when (e.HResult & 0xFFFF) is 80 or 183 => ErrExists, // ERROR_FILE_EXISTS, ERROR_ALREADY_EXISTS
                IOException when (e.HResult & 0xFFFF) is 112 => ErrNoSpace,      // ERROR_DISK_FULL
                IOException => ErrIo,
                _ => ErrInvalid,
            };
            return Fail(errno, e.Message, e);
        }
    }

    private int Fail(int errno, string reason, Exception? cause)
    {
        _error = new IfxException($"Client file '{_name}': {reason} ({-errno})", -errno, inner: cause);
        return errno;
    }

    private void ExpectEot() => RequireEot(input.ReadInt16());

    private static void RequireEot(short message)
    {
        if (message != (short)SqliMessage.Eot)
            throw new IfxException($"Unexpected message {message} in an SQ_FILE request (-408).", -408);
    }
}
