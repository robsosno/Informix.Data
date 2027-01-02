using Xunit;

namespace Informix.Data.Tests;

public class SqlStateTests
{
    [Theory]
    [InlineData(-201, "42000")]
    [InlineData(-206, "42S02")]
    [InlineData(-213, "HY008")]
    [InlineData(-217, "42S22")]
    [InlineData(-268, "23000")]
    [InlineData(-310, "42S01")]
    [InlineData(-908, "08004")]
    [InlineData(-951, "28000")]
    [InlineData(-1202, "22012")]
    [InlineData(-1213, "22018")]
    [InlineData(-1263, "22008")]
    // Where IBM's ODBC 3 table is not followed: it has HY019, 07005 and 42S00.
    [InlineData(-1215, "22003")]
    [InlineData(-22283, "22003")]
    [InlineData(-259, "24000")]
    [InlineData(-400, "24000")]
    [InlineData(-260, "07005")]
    [InlineData(-840, "42000")]
    // Additions to IBM's table, which has no entry for these.
    [InlineData(-143, "40001")]
    [InlineData(-1204, "22007")]
    [InlineData(-1205, "22007")]
    [InlineData(-1206, "22007")]
    [InlineData(-1209, "22007")]
    [InlineData(-1212, "22007")]
    [InlineData(-1218, "22007")]
    [InlineData(-1233, "22007")]
    // Not in any table.
    [InlineData(-329, "HY000")]
    [InlineData(-79716, "HY000")]
    public void Sqlcode_gives_the_sqlstate(int sqlCode, string expected)
    {
        var ex = new IfxException("boom", sqlCode, isamCode: -111);

        Assert.Equal(expected, ex.SqlState);
        Assert.All(ex.Errors.Cast<IfxError>(), e => Assert.Equal(expected, e.SQLState));
    }

    [Fact]
    public void Error_without_a_sqlcode_has_no_sqlstate() =>
        Assert.Null(new IfxException("boom").SqlState);

    [Theory]
    [InlineData(-244, -143, "40001")]
    [InlineData(-346, -143, "40001")]
    [InlineData(-206, -143, "40001")]   // also where the SQLCODE has a SQLSTATE of its own
    // A lock held by another session is no deadlock.
    [InlineData(-244, -107, "HY000")]
    [InlineData(-244, -144, "HY000")]
    [InlineData(-244, -154, "HY000")]
    public void Deadlock_is_recognised_by_its_isam_code(int sqlCode, int isamCode, string expected)
    {
        var ex = new IfxException("boom", sqlCode, isamCode);

        Assert.Equal(expected, ex.SqlState);
        Assert.Equal(sqlCode.ToString(), IfxActivitySource.ErrorType(ex));
    }

    [Fact]
    public void Sqlstate_from_the_server_wins_over_a_deadlock() =>
        Assert.Equal("UBD01", new IfxException("boom", -937, -143, "UBD01").SqlState);

    [Fact]
    public void Sqlstate_from_the_server_wins() =>
        Assert.Equal("UBD01", new IfxException("boom", -937, sqlState: "UBD01").SqlState);

    [Fact]
    public void Blank_sqlstate_from_the_server_is_derived() =>
        Assert.Equal("HY000", new IfxException("boom", -937, sqlState: "").SqlState);

    [Theory]
    [InlineData(-206, null, "42S02", "-206")]
    [InlineData(-937, "UBD01", "UBD01", "UBD01")]
    public void Load_exception_repeats_the_sqlstate_and_the_error_type(
        int sqlCode, string? sent, string expected, string errorType)
    {
        var ex = new IfxLoadException(1, null, null, new IfxException("boom", sqlCode, sqlState: sent));

        Assert.Equal(expected, ex.SqlState);
        Assert.Equal(errorType, IfxActivitySource.ErrorType(ex));
    }
}
