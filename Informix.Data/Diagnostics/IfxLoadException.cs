namespace Informix.Data;

/// <summary>
/// A failed <see cref="IfxUnl.Load(IfxConnection, string, TextReader, IReadOnlyList{string}?, IfxUnlOptions?)"/>:
/// a record of the file that cannot be converted, or an error the server raised. It names the record
/// where there is one to name; the original error is the <see cref="Exception.InnerException"/>, and its
/// SQLCODE, ISAM code and SQLSTATE are repeated here.
/// </summary>
public sealed class IfxLoadException : IfxException
{
    // ISAM -113: the whole table is locked. The server refuses whichever row comes first, so its
    // position says nothing about the data.
    private const int IsamTableLocked = -113;

    internal IfxLoadException(long row, string? column, string? text, Exception error)
        : base(BuildMessage(ref row, column, error),
            (error as IfxException)?.IfxSqlCode ?? (error is IOException ? -908 : 0),
            (error as IfxException)?.IsamCode ?? 0,
            (error as IfxException)?.ServerSqlState,
            error)
    {
        Row = row;
        Column = column;
        Text = text;
    }

    internal IfxLoadException(long row, string message) : base($"Load failed at row {row}: {message}") => Row = row;

    /// <summary>
    /// The 1-based number of the record in the file that failed - a duplicate key, a locked row, a bad
    /// field. Every record before it was accepted by the server. 0 when the error is not about one
    /// record: the table is missing or locked as a whole, the connection was lost.
    /// </summary>
    /// <remarks>
    /// The accepted records are in the table only as far as the transaction is: after a rollback the load
    /// resumes after the last committed batch, not at <see cref="Row"/>. A text field may contain
    /// newlines, so this counts records rather than lines, and empty lines are not counted.
    /// </remarks>
    public long Row { get; }

    /// <summary>The column whose field could not be converted; <see langword="null"/> for a server error.</summary>
    public string? Column { get; }

    /// <summary>The text of that field; not part of <see cref="Exception.Message"/>, since it is the caller's data.</summary>
    public string? Text { get; }

    private static string BuildMessage(ref long row, string? column, Exception error)
    {
        var server = error as IfxException;
        if (server is { IsamCode: IsamTableLocked } or { IfxSqlCode: IsamTableLocked })
            row = 0;
        string where = row == 0 ? "" : column is null ? $" at row {row}" : $" at row {row}, column '{column}'";
        string code = server is null or { IfxSqlCode: 0 } ? ""
            : server.IsamCode == 0 ? $" ({server.IfxSqlCode})"
            : $" ({server.IfxSqlCode}, ISAM {server.IsamCode})";
        return $"Load failed{where}: {error.Message}{code}";
    }
}
