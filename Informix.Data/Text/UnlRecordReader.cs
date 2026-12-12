using System.Text;

namespace Informix.Data.Text;

/// <summary>
/// Splits an UNLOAD file into records, streaming. An empty field is SQL NULL (<see langword="null"/>);
/// a field made of <c>\</c> and one blank is the empty string.
/// </summary>
internal sealed class UnlRecordReader(TextReader input, char delimiter)
{
    private readonly char[] _buffer = new char[32 * 1024];
    private int _position;
    private int _length;

    private readonly StringBuilder _field = new();
    private bool _startsWithEscapedBlank;

    /// <summary>Reads the next record into <paramref name="fields"/>; false at the end of the file.</summary>
    public bool Read(List<string?> fields)
    {
        fields.Clear();
        while (true)
        {
            int c = Next();
            if (c == delimiter)
            {
                EndField(fields);
            }
            else if (c == '\\')
            {
                c = Next();
                if (c == '\r' && Peek() == '\n')
                    c = Next(); // an escaped newline in a file that was converted to CRLF
                if (c == ' ' && _field.Length == 0)
                    _startsWithEscapedBlank = true;
                _field.Append(c < 0 ? '\\' : (char)c);
            }
            else if (c is '\n' or < 0)
            {
                if (_field.Length > 0)
                    EndField(fields); // the delimiter after the last field is missing
                if (fields.Count > 0)
                    return true;
                if (c < 0)
                    return false;
                // an empty line: go on
            }
            else if (c != '\r' || Peek() is not ('\n' or < 0))
            {
                _field.Append((char)c);
            }
        }
    }

    private void EndField(List<string?> fields)
    {
        fields.Add(_field.Length == 0 ? null
            : _startsWithEscapedBlank && _field.Length == 1 ? ""
            : _field.ToString());
        _field.Clear();
        _startsWithEscapedBlank = false;
    }

    private int Next()
    {
        int c = Peek();
        if (c >= 0)
            _position++;
        return c;
    }

    private int Peek()
    {
        if (_position == _length)
        {
            _length = input.Read(_buffer, 0, _buffer.Length);
            _position = 0;
            if (_length == 0)
                return -1;
        }
        return _buffer[_position];
    }
}
