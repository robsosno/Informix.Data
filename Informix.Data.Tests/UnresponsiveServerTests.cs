using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Informix.Data;
using Xunit;

namespace Informix.Data.Tests;

/// <summary>A server that accepts the socket but stops answering must not hang Open() or Close().</summary>
public class UnresponsiveServerTests
{
    private static readonly TimeSpan Hang = TimeSpan.FromSeconds(20);

    private static string ConnectionString(TcpListener listener) =>
        $"Host=127.0.0.1;Service={((IPEndPoint)listener.LocalEndpoint).Port};Server=ol_test;Database=db;User ID=usr;Password=pwd;" +
        "Pooling=false;Login Timeout=3;DB Locale Discovery=false";

    private static TcpListener Listen()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return listener;
    }

    [Fact]
    public async Task Login_timeout_covers_a_server_that_never_answers()
    {
        using var listener = Listen();
        using var cn = new IfxConnection(ConnectionString(listener));

        var ex = await Assert.ThrowsAsync<IfxException>(() => Task.Run(cn.Open).WaitAsync(Hang));

        Assert.Equal(-908, ex.IfxSqlCode);
        Assert.Contains("did not answer in time", ex.Message);
    }

    [Fact]
    public async Task Login_timeout_covers_the_session_bring_up()
    {
        using var listener = Listen();
        var server = ServeAsync(listener, AsfTestKit.BuildResponse(AsfProtocolMirror.Accept));
        using var cn = new IfxConnection(ConnectionString(listener));

        var ex = await Assert.ThrowsAsync<IfxException>(() => Task.Run(cn.Open).WaitAsync(Hang));

        Assert.Contains("did not answer in time", ex.Message);
        (await server).Dispose();
    }

    [Fact]
    public async Task Close_gives_up_waiting_for_the_exit_reply()
    {
        using var listener = Listen();
        var server = ServeAsync(listener, AsfTestKit.BuildResponse(AsfProtocolMirror.Accept),
            SqliTestKit.BringUpReply("9.59.FC5"));
        using var cn = new IfxConnection(ConnectionString(listener));
        await Task.Run(cn.Open).WaitAsync(Hang);

        var watch = Stopwatch.StartNew();
        await Task.Run(cn.Close).WaitAsync(Hang);

        // Longer than the login timeout, which no longer applies to an open connection.
        Assert.InRange(watch.Elapsed.TotalSeconds, 4, 15);
        (await server).Dispose();
    }

    // Accepts one client, answers its successive requests with the replies, then stays silent.
    private static async Task<TcpClient> ServeAsync(TcpListener listener, params byte[][] replies)
    {
        var client = await listener.AcceptTcpClientAsync();
        var stream = client.GetStream();
        var buffer = new byte[65536];
        foreach (byte[] reply in replies)
        {
            _ = await stream.ReadAsync(buffer);
            await stream.WriteAsync(reply);
        }
        return client;
    }
}
