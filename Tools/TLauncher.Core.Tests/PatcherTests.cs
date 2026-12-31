using System.Net;
using System.Net.Sockets;
using System.Text;
using Xunit;

namespace TLauncher.Tests;

/// <summary>A patch server cannot make the launcher write outside the game folder.</summary>
public class PatcherTests
{
    private static readonly string GameDir = Path.Combine(Path.GetTempPath(), "game");

    [Theory]
    [InlineData("..\\..\\x.exe")]
    [InlineData("../x.exe")]
    [InlineData("Data/../../x.exe")]
    [InlineData("Data\\..\\..\\x.exe")]
    [InlineData("C:\\Windows\\x.exe")]
    [InlineData("C:x.exe")]
    [InlineData("TClient.exe:stream")]
    [InlineData("\\Windows\\x.exe")]
    [InlineData("\\\\host\\share\\x.exe")]
    [InlineData("/etc/x")]
    [InlineData("../game2/x.exe")]
    [InlineData(".. /x.exe")]
    [InlineData(".")]
    [InlineData("")]
    public void NameOutsideTheGameFolder_IsRefused(string name) => Assert.Null(Patcher.SafeDestination(GameDir, name));

    [Theory]
    [InlineData("TClient.exe")]
    [InlineData("Data/Action/MON113.TAC")]
    [InlineData("Tcd/a..b.tcd")]
    public void NormalName_StaysInside(string name)
    {
        Assert.Equal(Path.GetFullPath(Path.Combine(GameDir, name)), Patcher.SafeDestination(GameDir, name));
        Assert.Equal(Path.GetFullPath(Path.Combine(GameDir, name)), Patcher.SafeDestination(GameDir + Path.DirectorySeparatorChar, name));
    }

    [Fact]
    public async Task Download_SkipsTheBadFile_WithoutAskingForIt_AndKeepsTheRest()
    {
        string root = Directory.CreateTempSubdirectory("tlauncher").FullName;
        using var web = new TcpListener(IPAddress.Loopback, 0);
        web.Start();
        var asked = new List<string>();
        var serve = Task.Run(async () =>
        {
            using var c = await web.AcceptTcpClientAsync();
            using var reader = new StreamReader(c.GetStream(), leaveOpen: true);
            asked.Add((await reader.ReadLineAsync())!);
            while (await reader.ReadLineAsync() is { Length: > 0 }) { }
            await c.GetStream().WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok"));
        });
        try
        {
            string game = Path.Combine(root, "game");
            var m = new PatchManifest($"http://127.0.0.1:{((IPEndPoint)web.LocalEndpoint).Port}", "127.0.0.1", 4816, 0,
                [new(1, "", "../evil.exe", 2, 0), new(1, "", "Data/good.dat", 2, 0)]);
            await Patcher.DownloadAsync(m, game, null, null, CancellationToken.None);
            await serve.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.False(File.Exists(Path.Combine(root, "evil.exe")));
            Assert.Equal("ok", File.ReadAllText(Path.Combine(game, "Data", "good.dat")));
            Assert.Equal("GET /Data/good.dat HTTP/1.1", Assert.Single(asked));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
