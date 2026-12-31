using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using TLogin.Protocol;
using TLogin.Protocol.Crypto;
using TLogin.Server.Net;
using Xunit;

namespace TLogin.Server.Tests;

/// <summary>A connection that never sends a valid packet is closed; one that does is left alone.</summary>
public class SilentConnectionTests
{
    [Fact]
    public async Task SilentPeer_IsClosed_ActivePeer_Stays()
    {
        int port;
        using (var l = new TcpListener(IPAddress.Loopback, 0)) { l.Start(); port = ((IPEndPoint)l.LocalEndpoint).Port; }
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var server = new PacketServer(NullLogger<PacketServer>.Instance) { FirstPacketTimeout = TimeSpan.FromSeconds(1) };
        var listen = server.ListenAsync(port, (_, _) => ValueTask.CompletedTask, null, cts.Token);

        using var silent = await ConnectAsync(port, cts.Token);
        using var active = await ConnectAsync(port, cts.Token);
        await active.GetStream().WriteAsync(Encrypted(new PacketWriter(Msg.CS_TESTVERSION_REQ)), cts.Token);

        Assert.Equal(0, await silent.GetStream().ReadAsync(new byte[16], cts.Token));   // closed by the server
        await Task.Delay(1000, cts.Token);
        Assert.Equal(1, server.ConnectionCount);
        Assert.False(active.Client.Poll(0, SelectMode.SelectRead));                      // neither data nor a close

        cts.Cancel();
        try { await listen; } catch (OperationCanceledException) { }
    }

    // The first packet of a real client: XOR body and header, then RC4, wSize in clear.
    private static byte[] Encrypted(PacketWriter w)
    {
        byte[] buf = w.ToArray();
        int size = PacketHeader.ReadSize(buf);
        long key = ProtocolKeys.XorKeys[1 % ProtocolKeys.KeyCount];
        PacketHeader.WriteNumber(buf, 1);
        PacketCrypto.EncryptBody(buf, size, key);
        PacketCrypto.EncryptHeader(buf, key);
        Rc4.Apply(ProtocolKeys.Rc4Key, buf, size);
        PacketHeader.WriteSize(buf, (ushort)size);
        return buf;
    }

    private static async Task<TcpClient> ConnectAsync(int port, CancellationToken ct)
    {
        for (; ; await Task.Delay(50, ct))
        {
            var c = new TcpClient();
            try { await c.ConnectAsync(IPAddress.Loopback, port, ct); return c; }
            catch (SocketException) { c.Dispose(); }
        }
    }
}
