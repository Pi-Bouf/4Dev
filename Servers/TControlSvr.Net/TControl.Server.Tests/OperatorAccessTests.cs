using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TControl.Protocol;
using TControl.Server.Control;
using TControl.Server.Ops;
using Xunit;

namespace TControl.Server.Tests;

/// <summary>"op" / "pw" has every right, "gm" / "pw" is a level 3 GM.</summary>
internal sealed class FakeOperators : IOperatorAuthenticator
{
    public Task<int> AuthenticateAsync(string id, string password, CancellationToken ct)
        => Task.FromResult(password != "pw" ? 0 : id == "gm" ? (int)ManagerClass.GmLevel3 : (int)ManagerClass.All);
}

/// <summary>Who may use the control server: nobody before a login, nobody without a database, each one at their level.</summary>
public class OperatorAccessTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public Task BeforeLogin_EveryMessageIsRefused() => RunAsync(new FakeOperators(), c =>
    {
        foreach (ushort id in new[] { Msg.CT_SERVICESTAT_REQ, Msg.CT_CHATBANLIST_REQ, Msg.CT_ITEMSTATE_REQ, Msg.CT_MONACTION_REQ,
                     Msg.CT_SERVICEAUTOSTART_REQ, Msg.CT_UPDATEPATCH_REQ, Msg.CT_CMGIFT_REQ })
        {
            c.Send(new PacketWriter(id));
            Assert.Equal(Msg.CT_AUTHORITY_ACK, PacketHeader.ReadId(c.ReceiveUntil(Msg.CT_AUTHORITY_ACK, Timeout)));
        }
    });

    [Fact]
    public Task WithoutDatabase_NobodyLogsIn() => RunAsync(null, c => Assert.Equal(1, Login(c, "op", "pw")));

    [Fact]
    public Task LowAuthority_CannotUseTheMessagesTheCppLeftOpen() => RunAsync(new FakeOperators(), c =>
    {
        Assert.Equal(0, Login(c, "gm", "pw"));
        c.Send(new PacketWriter(Msg.CT_RPSGAMECHANGE_REQ));
        c.ReceiveUntil(Msg.CT_AUTHORITY_ACK, Timeout);
        c.Send(new PacketWriter(Msg.CT_SERVICESTAT_REQ));
        c.ReceiveUntil(Msg.CT_SERVICESTAT_ACK, Timeout);
    });

    [Fact]
    public Task TenWrongPasswords_LockTheOperator() => RunAsync(new FakeOperators(), c =>
    {
        for (int i = 0; i < LoginThrottle.MaxFailures; i++) Assert.Equal(1, Login(c, "op", "guess" + i));
        Assert.Equal(1, Login(c, "op", "pw"));     // the right one, too late
        Assert.Equal(0, Login(c, "gm", "pw"));     // another name is not concerned
    });

    private static byte Login(WireTestClient c, string id, string pw)
    {
        c.Send(new PacketWriter(Msg.CT_OPLOGIN_REQ).WriteString(id).WriteString(pw));
        var r = new PacketReader(c.ReceiveUntil(Msg.CT_OPLOGIN_ACK, Timeout));
        return r.ReadByte();
    }

    private static async Task RunAsync(IOperatorAuthenticator? operators, Action<WireTestClient> test)
    {
        int port;
        using (var l = new TcpListener(IPAddress.Loopback, 0)) { l.Start(); port = ((IPEndPoint)l.LocalEndpoint).Port; }
        var worker = new ControlWorker(Options.Create(new ControlServerOptions { Port = port }), NullLoggerFactory.Instance,
            new NoOpServiceController(NullLogger<NoOpServiceController>.Instance), new NoOpPlatformMonitor(),
            new NoOpFileDeploy(NullLogger<NoOpFileDeploy>.Instance), operators);
        await worker.StartAsync(CancellationToken.None);
        try
        {
            WireTestClient? c = null;
            for (int i = 0; c is null; i++)
            {
                try { c = new WireTestClient("127.0.0.1", port); }
                catch (SocketException) when (i < 50) { await Task.Delay(100); }
            }
            using (c) test(c);
        }
        finally { await worker.StopAsync(CancellationToken.None); }
    }
}
