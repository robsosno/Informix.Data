namespace Informix.Data;

/// <summary>
/// The SQLSTATE values <see cref="IfxException.SqlState"/> carries for an Informix error.
/// </summary>
/// <remarks>
/// The server sends a SQLSTATE only with the errors of DataBlade modules and user-defined routines;
/// for all others the client derives it from the SQLCODE, as IBM's own drivers do. The values are
/// those of IBM Informix ODBC (its ODBC 3 table, <c>cli3xmsg.pam</c>), with three corrections:
/// <list type="bullet">
/// <item>numeric overflow is <c>22003</c>, not <c>HY019</c>, and a wrong cursor state is <c>24000</c>,
/// not <c>07005</c>. IBM's ODBC 2 table and its JDBC driver have these values as well;</item>
/// <item>-840 and -841 are <c>42000</c>: IBM's <c>42S00</c> is not an ODBC SQLSTATE.</item>
/// </list>
/// Two values are additions, for errors IBM leaves at <c>HY000</c> or at the SQLSTATE of the statement
/// that failed: <c>40001</c> for a deadlock and <c>22007</c> for a string that is no valid date.
/// <para>
/// A server error may carry a value that is not listed here. Several SQLCODEs share one SQLSTATE, so
/// <see cref="IfxException.IfxSqlCode"/> stays the more precise of the two.
/// </para>
/// </remarks>
public static class IfxSqlState
{
    /// <summary>No data.</summary>
    public const string NoData = "02000";

    /// <summary>Disconnect error.</summary>
    public const string DisconnectError = "01002";

    /// <summary>The parameters supplied do not match the parameter markers.</summary>
    public const string WrongParameterCount = "07001";

    /// <summary>A cursor specification cannot be executed.</summary>
    public const string CursorSpecificationCannotBeExecuted = "07003";

    /// <summary>The prepared statement is not a cursor specification.</summary>
    public const string NotACursorSpecification = "07005";

    /// <summary>Restricted data type attribute violation.</summary>
    public const string RestrictedDataTypeViolation = "07006";

    /// <summary>The connection name is in use.</summary>
    public const string ConnectionNameInUse = "08002";

    /// <summary>The connection does not exist.</summary>
    public const string ConnectionDoesNotExist = "08003";

    /// <summary>The connection could not be established.</summary>
    public const string ConnectionRejected = "08004";

    /// <summary>The connection failed.</summary>
    public const string ConnectionFailure = "08006";

    /// <summary>Multiple server transactions are not supported.</summary>
    public const string MultipleServerTransactions = "0A001";

    /// <summary>A subquery returned other than one row.</summary>
    public const string CardinalityViolation = "21000";

    /// <summary>The insert value list does not match the column list.</summary>
    public const string InsertValueListMismatch = "21S01";

    /// <summary>String data was truncated on the right.</summary>
    public const string StringDataRightTruncation = "22001";

    /// <summary>A null value was fetched without an indicator.</summary>
    public const string IndicatorVariableRequired = "22002";

    /// <summary>A numeric value is out of range.</summary>
    public const string NumericValueOutOfRange = "22003";

    /// <summary>A string is not a valid date, or a date format is invalid.</summary>
    public const string InvalidDateTimeFormat = "22007";

    /// <summary>A datetime or interval field overflowed.</summary>
    public const string DateTimeFieldOverflow = "22008";

    /// <summary>Division by zero.</summary>
    public const string DivisionByZero = "22012";

    /// <summary>A character value is invalid for the cast.</summary>
    public const string InvalidCharacterValueForCast = "22018";

    /// <summary>Invalid escape character.</summary>
    public const string InvalidEscapeCharacter = "22019";

    /// <summary>Unterminated string.</summary>
    public const string UnterminatedString = "22024";

    /// <summary>Invalid escape sequence.</summary>
    public const string InvalidEscapeSequence = "22025";

    /// <summary>Invalid use of TRIM.</summary>
    public const string TrimError = "22027";

    /// <summary>A unique, referential, check or NOT NULL constraint was violated.</summary>
    public const string IntegrityConstraintViolation = "23000";

    /// <summary>Invalid cursor state.</summary>
    public const string InvalidCursorState = "24000";

    /// <summary>Invalid transaction state.</summary>
    public const string InvalidTransactionState = "25000";

    /// <summary>Invalid user name or password.</summary>
    public const string InvalidAuthorization = "28000";

    /// <summary>Dependent privilege descriptors still exist.</summary>
    public const string DependentPrivilegesExist = "2B000";

    /// <summary>Invalid connection name.</summary>
    public const string InvalidConnectionName = "2E000";

    /// <summary>Invalid SQL descriptor name.</summary>
    public const string InvalidDescriptorName = "33000";

    /// <summary>Invalid cursor name.</summary>
    public const string InvalidCursorName = "34000";

    /// <summary>The transaction was rolled back.</summary>
    public const string TransactionRollback = "40000";

    /// <summary>
    /// The server detected a deadlock (ISAM -143). It fails only the statement: roll the transaction
    /// back before running it again.
    /// </summary>
    public const string SerializationFailure = "40001";

    /// <summary>Syntax error or access rule violation.</summary>
    public const string SyntaxErrorOrAccessViolation = "42000";

    /// <summary>The table or view already exists.</summary>
    public const string TableAlreadyExists = "42S01";

    /// <summary>The table or view does not exist.</summary>
    public const string TableNotFound = "42S02";

    /// <summary>The index already exists.</summary>
    public const string IndexAlreadyExists = "42S11";

    /// <summary>The index does not exist.</summary>
    public const string IndexNotFound = "42S12";

    /// <summary>The column already exists.</summary>
    public const string ColumnAlreadyExists = "42S21";

    /// <summary>The column does not exist.</summary>
    public const string ColumnNotFound = "42S22";

    /// <summary>WITH CHECK OPTION violation.</summary>
    public const string WithCheckOptionViolation = "44000";

    /// <summary>Any SQLCODE without a more specific SQLSTATE.</summary>
    public const string GeneralError = "HY000";

    /// <summary>Memory allocation failed.</summary>
    public const string MemoryAllocationError = "HY001";

    /// <summary>The statement was interrupted, for example by a command timeout.</summary>
    public const string OperationCanceled = "HY008";

    private const int Deadlock = -143;

    /// <summary>The SQLSTATE for an error; <see langword="null"/> for SQLCODE 0, which is no Informix error.</summary>
    /// <remarks>
    /// A deadlock is usually reported as the ISAM code of whatever SQLCODE the statement failed with
    /// (-243, -244, -346, ...), so there the ISAM code decides.
    /// </remarks>
    internal static string? FromCodes(int sqlCode, int isamCode) =>
        isamCode == Deadlock ? SerializationFailure : FromSqlCode(sqlCode);

    private static string? FromSqlCode(int sqlCode) => sqlCode switch
    {
        0 => null,
        100 => NoData,
        -1810 => DisconnectError,
        -254 => WrongParameterCount,
        -404 => CursorSpecificationCannotBeExecuted,
        -260 => NotACursorSpecification,
        -617 => RestrictedDataTypeViolation,
        -1802 => ConnectionNameInUse,
        -1803 => ConnectionDoesNotExist,
        -908 or -930 or -1809 => ConnectionRejected,
        -934 or -1806 => ConnectionFailure,
        -1801 => MultipleServerTransactions,
        -284 => CardinalityViolation,
        -236 => InsertValueListMismatch,
        -1279 => StringDataRightTruncation,
        -467 => IndicatorVariableRequired,
        -306 or -472 or -1214 or -1215 or -1222 or -1226 or -22283 =>
            NumericValueOutOfRange,
        -1204 or -1205 or -1206 or -1209 or -1212 or -1218 or -1233 => InvalidDateTimeFormat,
        -1260 or -1261 or -1262 or -1263 or -1264 or -1265 or -1266 or -1267 or -1268 =>
            DateTimeFieldOverflow,
        -1202 => DivisionByZero,
        -1213 => InvalidCharacterValueForCast,
        -543 => InvalidEscapeCharacter,
        -766 => UnterminatedString,
        -1278 => InvalidEscapeSequence,
        -879 => TrimError,
        -239 or -268 or -371 or -391 or -525 or -530 or -536 or -551 or -676 or -691 or
            -692 => IntegrityConstraintViolation,
        -259 or -262 or -266 or -276 or -285 or -400 or -586 => InvalidCursorState,
        -1800 => InvalidTransactionState,
        -901 or -902 or -951 or -952 => InvalidAuthorization,
        -887 => DependentPrivilegesExist,
        -1805 => InvalidConnectionName,
        -471 => InvalidDescriptorName,
        -290 or -507 or -598 => InvalidCursorName,
        -699 => TransactionRollback,
        Deadlock => SerializationFailure,
        -201 or -272 or -273 or -274 or -275 or -382 or -410 or -481 or -483 or -840 or
            -841 or -886 => SyntaxErrorOrAccessViolation,
        -310 => TableAlreadyExists,
        -206 or -839 => TableNotFound,
        -316 or -350 => IndexAlreadyExists,
        -319 => IndexNotFound,
        -328 => ColumnAlreadyExists,
        -217 or -352 => ColumnNotFound,
        -385 => WithCheckOptionViolation,
        -208 or -406 => MemoryAllocationError,
        -213 => OperationCanceled,
        _ => GeneralError,
    };
}
