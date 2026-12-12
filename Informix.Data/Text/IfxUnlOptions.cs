namespace Informix.Data;

/// <summary>How <see cref="IfxUnl"/> writes or reads a file, and how often it calls back.</summary>
public sealed class IfxUnlOptions
{
    internal static readonly IfxUnlOptions Default = new();

    /// <summary>
    /// The field delimiter, <c>|</c> by default. As in Informix it cannot be a backslash, a newline or
    /// a hexadecimal digit.
    /// </summary>
    public char Delimiter { get; init; } = '|';

    /// <summary>
    /// The date and number formats; <see langword="null"/> (the default) follows the connection
    /// (<see cref="IfxConnection.TextFormat"/>).
    /// </summary>
    public IfxTextFormat? TextFormat { get; init; }

    /// <summary>Rows between two calls of <see cref="OnBatch"/>; 10,000 by default.</summary>
    public int BatchSize { get; init; } = 10_000;

    /// <summary>
    /// Called after every <see cref="BatchSize"/> rows with the number of rows processed so far - to report
    /// progress, or to commit a load in portions. It is not called for an incomplete last batch. An
    /// exception it throws ends the operation and reaches the caller unchanged.
    /// </summary>
    /// <remarks>
    /// In a load the rows counted have been accepted by the server when it runs, so the caller may commit
    /// its transaction and begin the next one on the same connection. In an unload a commit closes the
    /// cursor being read unless the command has <see cref="IfxCommand.HoldCursor"/> set.
    /// </remarks>
    public Action<long>? OnBatch { get; init; }

    internal void Validate()
    {
        if (Delimiter is '\\' or '\n' or '\r' || char.IsAsciiHexDigit(Delimiter))
            throw new ArgumentException("The delimiter cannot be a backslash, a newline or a hexadecimal digit.", nameof(Delimiter));
        if (BatchSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(BatchSize), BatchSize, "The batch size must be positive.");
    }
}
