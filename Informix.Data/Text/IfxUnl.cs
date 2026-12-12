using System.Data;
using System.Text;
using Informix.Data.Text;

namespace Informix.Data;

/// <summary>
/// UNLOAD and LOAD for any table or query: text files with one record per line and a delimiter after
/// every field, as <c>dbaccess</c> writes and reads them. The columns' own types decide how each field
/// is converted (<see cref="IfxTextConvert"/>).
/// </summary>
/// <remarks>
/// <para>SQL NULL is an empty field and an empty string is a backslash and a blank. A backslash precedes
/// the delimiter, a backslash and a newline inside a value. CHAR values lose their padding.</para>
/// <para>Character, numeric, DATE, DATETIME, INTERVAL and BOOLEAN columns are supported. Any other type
/// (TEXT, BYTE, CLOB, BLOB, JSON, BSON, ROW, collections, opaque types) raises
/// <see cref="NotSupportedException"/> before the first row is processed.</para>
/// <para>Both directions stream: the size of the file does not matter for memory.</para>
/// </remarks>
public static class IfxUnl
{
    /// <summary>
    /// Writes the remaining rows of the reader's current result set to <paramref name="output"/> and
    /// returns their number. Neither object is closed.
    /// </summary>
    public static long Unload(IfxDataReader reader, TextWriter output, IfxUnlOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(output);
        options ??= IfxUnlOptions.Default;
        options.Validate();
        return UnloadCore(reader, Describe(reader, options), output, options);
    }

    /// <summary>
    /// Runs <paramref name="command"/> and writes its result set to a file, replacing it, and returns the
    /// number of rows. The file is not touched when the command itself fails.
    /// </summary>
    /// <param name="command">A SELECT or a routine that returns rows.</param>
    /// <param name="path">The file to write.</param>
    /// <param name="options">The file format and the batch callback.</param>
    /// <param name="encoding">The file's encoding; UTF-8 without a byte order mark by default.</param>
    public static long Unload(IfxCommand command, string path, IfxUnlOptions? options = null, Encoding? encoding = null)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentException.ThrowIfNullOrEmpty(path);
        options ??= IfxUnlOptions.Default;
        options.Validate();
        using var reader = command.ExecuteReader();
        var columns = Describe(reader, options);
        using var output = new StreamWriter(path, append: false, encoding ?? new UTF8Encoding(false));
        return UnloadCore(reader, columns, output, options);
    }

    /// <summary>
    /// Inserts every record of <paramref name="input"/> into <paramref name="table"/> and returns their number.
    /// </summary>
    /// <param name="connection">An open connection. The load runs in its current transaction, if there is one.</param>
    /// <param name="table">The table, as written in SQL. It becomes part of the statement text: never take it from untrusted input.</param>
    /// <param name="input">The file's text.</param>
    /// <param name="columns">The columns the fields belong to, in file order, as written in SQL; by default all columns of the table.</param>
    /// <param name="options">The file format and the batch callback.</param>
    /// <remarks>
    /// <para>The load never begins, commits or rolls back a transaction. Without one, on a logged database,
    /// rows are committed as they are sent, and an error leaves the earlier ones in the table.</para>
    /// <para>To load a large file in portions, begin a transaction, commit it and begin the next one in
    /// <see cref="IfxUnlOptions.OnBatch"/>, and commit the last one after this method returns.</para>
    /// </remarks>
    /// <exception cref="IfxLoadException">A record or the server stopped the load; see <see cref="IfxLoadException.Row"/>.</exception>
    public static long Load(IfxConnection connection, string table, TextReader input,
        IReadOnlyList<string>? columns = null, IfxUnlOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        ArgumentNullException.ThrowIfNull(input);
        if (columns is { Count: 0 })
            throw new ArgumentException("The column list is empty.", nameof(columns));
        options ??= IfxUnlOptions.Default;
        options.Validate();
        if (connection.State != ConnectionState.Open)
            throw new InvalidOperationException("The connection is not open.");

        var target = OnServer(null, () => Describe(connection, table, columns, options));
        string names = columns is null ? "" : $" ({string.Join(", ", columns)})";
        string markers = string.Join(", ", Enumerable.Repeat("?", target.Length));

        // No `using`: Dispose would send what is still buffered after an error.
        var loader = connection.CreateBulkLoader($"INSERT INTO {table}{names} VALUES ({markers})");
        loader.HoldCursor = true; // the caller may commit in OnBatch
        loader.DefineParameters([.. target.Select(c => c.ParameterType)]);
        try
        {
            OnServer(loader, () => { loader.Open(); return true; });
            long rows = InsertAll(loader, target, new UnlRecordReader(input, options.Delimiter), options);
            OnServer(loader, loader.Complete);
            return rows;
        }
        catch
        {
            loader.Discard();
            throw;
        }
    }

    /// <summary>
    /// Inserts every record of a file into <paramref name="table"/> and returns their number; see
    /// <see cref="Load(IfxConnection, string, TextReader, IReadOnlyList{string}?, IfxUnlOptions?)"/>.
    /// </summary>
    /// <param name="connection">An open connection. The load runs in its current transaction, if there is one.</param>
    /// <param name="table">The table, as written in SQL. It becomes part of the statement text: never take it from untrusted input.</param>
    /// <param name="path">The file to read.</param>
    /// <param name="columns">The columns the fields belong to, in file order, as written in SQL; by default all columns of the table.</param>
    /// <param name="options">The file format and the batch callback.</param>
    /// <param name="encoding">The file's encoding, UTF-8 by default; a byte order mark in the file overrides it.</param>
    /// <exception cref="IfxLoadException">A record or the server stopped the load; see <see cref="IfxLoadException.Row"/>.</exception>
    public static long Load(IfxConnection connection, string table, string path,
        IReadOnlyList<string>? columns = null, IfxUnlOptions? options = null, Encoding? encoding = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        using var input = new StreamReader(path, encoding ?? new UTF8Encoding(false));
        return Load(connection, table, input, columns, options);
    }

    private static long InsertAll(IfxBulkLoader loader, UnlColumn[] target, UnlRecordReader records, IfxUnlOptions options)
    {
        long row = 0;
        var fields = new List<string?>(target.Length);
        var values = new object?[target.Length];
        Func<IfxLoadException?> put = () => Put(loader, values, row);
        while (records.Read(fields))
        {
            row++;
            var bad = Convert(fields, target, values, row) ?? OnServer(loader, put);
            if (bad is not null)
            {
                // Everything before the reported row is on the server, whichever side found the error.
                OnServer(loader, loader.Flush);
                throw bad;
            }
            if (options.OnBatch is { } onBatch && row % options.BatchSize == 0)
            {
                OnServer(loader, loader.Flush);
                onBatch(row);
            }
        }
        return row;
    }

    private static IfxLoadException? Convert(List<string?> fields, UnlColumn[] target, object?[] values, long row)
    {
        if (fields.Count != target.Length)
            return new IfxLoadException(row, $"the record has {fields.Count} field(s), {target.Length} expected.");
        for (int i = 0; i < values.Length; i++)
        {
            string? text = fields[i];
            try
            {
                values[i] = text is null ? null : target[i].Parse(text);
            }
            catch (Exception e) when (e is IfxException or FormatException or OverflowException or ArgumentException)
            {
                return new IfxLoadException(row, target[i].Name, text, e);
            }
        }
        return null;
    }

    // The loader has range checks of its own (a DECIMAL too wide for its column); a value it refuses is not buffered.
    private static IfxLoadException? Put(IfxBulkLoader loader, object?[] values, long row)
    {
        try
        {
            loader.Put(values);
            return null;
        }
        catch (Exception e) when (e is OverflowException or InvalidCastException or ArgumentException)
        {
            return new IfxLoadException(row, null, null, e);
        }
    }

    private static UnlColumn[] Describe(IfxConnection connection, string table, IReadOnlyList<string>? columns, IfxUnlOptions options)
    {
        using var command = connection.CreateInternalCommand(); // joins the caller's transaction without naming it
        command.CommandText = $"SELECT {(columns is null ? "*" : string.Join(", ", columns))} FROM {table} WHERE 1 = 0";
        using var reader = command.ExecuteReader();
        return Describe(reader, options);
    }

    private static UnlColumn[] Describe(IfxDataReader reader, IfxUnlOptions options)
    {
        var columns = reader.ColumnMetadata;
        if (columns.Count == 0)
            throw new InvalidOperationException("The statement returned no result set.");
        return UnlColumn.CreateAll(columns,
            options.TextFormat ?? reader.Connection?.TextFormat ?? IfxTextFormat.Default,
            reader.Connection?.DbEncoding ?? Encoding.UTF8);
    }

    private static long UnloadCore(IfxDataReader reader, UnlColumn[] columns, TextWriter output, IfxUnlOptions options)
    {
        long rows = 0;
        var line = new StringBuilder();
        while (reader.Read())
        {
            line.Clear();
            for (int i = 0; i < columns.Length; i++)
            {
                if (!reader.IsDBNull(i))
                    AppendEscaped(line, columns[i].Format(reader, i), options.Delimiter);
                line.Append(options.Delimiter);
            }
            output.Write(line.Append('\n'));
            rows++;
            if (options.OnBatch is { } onBatch && rows % options.BatchSize == 0)
            {
                output.Flush();
                onBatch(rows);
            }
        }
        output.Flush();
        return rows;
    }

    private static void AppendEscaped(StringBuilder line, string text, char delimiter)
    {
        if (text.Length == 0)
        {
            line.Append("\\ "); // an empty string; nothing at all would be NULL
            return;
        }
        if (text.AsSpan().IndexOfAny(delimiter, '\\', '\n') < 0)
        {
            line.Append(text);
            return;
        }
        foreach (char c in text)
        {
            if (c == delimiter || c is '\\' or '\n')
                line.Append('\\');
            line.Append(c);
        }
    }

    // Reports an error of the exchange with the server as a load error, at the row the loader can name.
    private static T OnServer<T>(IfxBulkLoader? loader, Func<T> call)
    {
        try
        {
            return call();
        }
        catch (Exception e) when (e is IfxException or IOException)
        {
            throw new IfxLoadException(loader?.FailedRow ?? 0, null, null, e);
        }
    }
}
