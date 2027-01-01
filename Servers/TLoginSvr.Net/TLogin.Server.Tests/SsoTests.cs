using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using TLogin.Data;
using TLogin.Protocol;
using TLogin.Server.Login;
using TLogin.Server.Net;
using TLogin.Server.Security;
using Xunit;

namespace TLogin.Server.Tests;

/// <summary>
/// Login tokens. The tests marked "live" need <c>TLOGIN_TEST_GLOBAL</c> and <c>TLOGIN_TEST_GAME</c> (connection strings of a
/// database with migration 024) and an account with a character; without them they do nothing. They add and remove their own accounts.
/// </summary>
public class SsoTests
{
    private static readonly string? Global = Environment.GetEnvironmentVariable("TLOGIN_TEST_GLOBAL");
    private static readonly string? Game = Environment.GetEnvironmentVariable("TLOGIN_TEST_GAME");
    private static bool Live => !string.IsNullOrWhiteSpace(Global) && !string.IsNullOrWhiteSpace(Game);

    [Fact]
    public void NewTokens_AreWellFormed_AndDifferent()
    {
        string a = SsoTokens.NewToken(), b = SsoTokens.NewToken();
        Assert.True(SsoTokens.IsWellFormed(a));
        Assert.NotEqual(a, b);
        Assert.False(SsoTokens.IsWellFormed(a[..^1]));
        Assert.False(SsoTokens.IsWellFormed(a.ToUpperInvariant()));
        Assert.False(SsoTokens.IsWellFormed(""));
    }

    [Fact]
    public void Command_ParsesItsArguments()
    {
        Assert.Equal(new SsoCommand.Args("create", "test", null, 90, 1), SsoCommand.Parse(["create", "test"]));
        Assert.Equal(new SsoCommand.Args("create", "test", "Bob", 7, 2), SsoCommand.Parse(["create", "test", "Bob", "--days", "7", "--channel", "2"]));
        Assert.Equal("revoke", SsoCommand.Parse(["revoke", "test"])?.Action);
        foreach (string[] bad in new[] { [], ["create"], ["revoke"], ["create", "a", "b", "c"], ["create", "a", "--days", "0"], ["create", "a", "--days"], new[] { "create", "a", "--nope" } })
            Assert.Null(SsoCommand.Parse(bad));
    }

    [Fact]
    public async Task TooManyWrongTokens_AreLocked_BeforeTheDatabase()
    {
        var throttle = new LoginThrottle();
        for (int i = 0; i < LoginThrottle.MaxFailures; i++) throttle.TryBegin("127.0.0.1", "\tsso", out _);
        var answer = await LoginAsync(EndToEndLoginTests.BuildService(throttle), SsoTokens.NewToken());
        Assert.Equal(new Answer(Msg.CS_SSOLOGIN_ACK, 0, LoginResult.IpBlock, 0), answer);
    }

    [Fact]
    public async Task Live_AccountToken_LogsIn_UntilRevokedOrExpired()
    {
        if (!Live) return;
        await using var account = await TempAccount.CreateAsync();
        var tokens = new SsoTokens(Global!);

        string token = await tokens.CreateAsync(account.Id, TimeSpan.FromMinutes(5));
        for (int i = 0; i < 2; i++)     // a token works more than once
            Assert.Equal(new Answer(Msg.CS_SSOLOGIN_ACK, 0, LoginResult.Success, account.Id), await LoginAsync(LiveService(), token));

        string expired = await tokens.CreateAsync(account.Id, TimeSpan.FromMinutes(-1));
        Assert.Equal(LoginResult.NoUser, (await LoginAsync(LiveService(), expired)).Result);
        Assert.Equal(LoginResult.NoUser, (await LoginAsync(LiveService(), SsoTokens.NewToken())).Result);

        Assert.Equal(1, await tokens.RevokeAsync(account.Id));
        Assert.Equal(LoginResult.NoUser, (await LoginAsync(LiveService(), token)).Result);
    }

    [Fact]
    public async Task Live_Password_StillLogsIn()
    {
        if (!Live) return;
        await using var account = await TempAccount.CreateAsync();
        Assert.Equal(new Answer(Msg.CS_LOGIN_ACK, 0, LoginResult.Success, account.Id), await LoginAsync(LiveService(), null, account.Name, TempAccount.Password));
        Assert.Equal(LoginResult.InvalidPasswd, (await LoginAsync(LiveService(), null, account.Name, "wrong")).Result);
    }

    [Fact]
    public async Task Live_CharacterOfAnotherAccount_IsNotStarted()
    {
        if (!Live) return;
        await using var account = await TempAccount.CreateAsync();
        uint other;
        await using (var c = new SqlConnection(Game))
        {
            await c.OpenAsync();
            await using var cmd = new SqlCommand("SELECT TOP 1 dwCharID FROM TCHARTABLE WHERE bDelete = 0", c);
            if (await cmd.ExecuteScalarAsync() is not int id) return;
            other = (uint)id;
        }
        string token = await new SsoTokens(Global!).CreateAsync(account.Id, TimeSpan.FromMinutes(5), 1, 1, other);
        Assert.Equal(new Answer(Msg.CS_SSOLOGIN_ACK, 0, LoginResult.Success, account.Id), await LoginAsync(LiveService(), token));     // logged in, but no character
    }

    private static LoginService LiveService() => new(
        new GlobalDatabase(Global!),
        new Dictionary<byte, (GroupConfig, GameDatabase)> { [1] = (new GroupConfig(1, 0, "", "", "", ""), new GameDatabase(Game!)) },
        Nation.Us, Array.Empty<VeteranRow>(), new Dictionary<byte, uint>(),
        new AutoPassHwidValidator(), new AutoPassTwoFactorValidator(), new NoOpEmailSender(),
        validateChecksum: true, NullLogger<LoginService>.Instance, sso: new SsoTokens(Global!));

    private sealed record Answer(ushort Id, uint StartCharId, LoginResult Result, uint UserId);

    /// <summary>Logs in with a token (CS_SSOLOGIN_REQ), or with a name and a password when it is null (CS_LOGIN_REQ).</summary>
    private static async Task<Answer> LoginAsync(LoginService svc, string? token, string user = "", string password = "")
    {
        int port = EndToEndLoginTests.FreeTcpPort();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var listen = new PacketServer(NullLogger<PacketServer>.Instance).ListenAsync(port, svc.DispatchAsync, svc.OnConnectedAsync, cts.Token);
        using var client = await EndToEndLoginTests.ConnectWithRetryAsync("127.0.0.1", port, cts.Token);

        var w = new PacketWriter(token is null ? Msg.CS_LOGIN_REQ : Msg.CS_SSOLOGIN_REQ);
        w.WriteUInt16(Proto.ClientVersion);
        if (token is not null) w.WriteString(token);
        else { w.WriteString(""); w.WriteString(password); w.WriteString(""); w.WriteString(""); w.WriteString(user); }
        w.WriteInt64(0); w.WriteInt64(Proto.ComputeLoginChecksum(Proto.ClientVersion));
        client.Send(w);

        var r = client.Receive(TimeSpan.FromSeconds(10));
        uint startCharId = 0;
        if (r.Id == Msg.CS_SSOLOGIN_ACK) { r.ReadByte(); r.ReadByte(); startCharId = r.ReadUInt32(); }
        var answer = new Answer(r.Id, startCharId, (LoginResult)r.ReadByte(), r.ReadUInt32());
        cts.Cancel();
        try { await listen; } catch (OperationCanceledException) { }
        return answer;
    }

    private sealed class TempAccount : IAsyncDisposable
    {
        public const string Password = "pw";
        public string Name { get; } = "ssotest_" + Guid.NewGuid().ToString("N")[..12];
        public uint Id { get; private set; }

        public static async Task<TempAccount> CreateAsync()
        {
            var a = new TempAccount();
            await a.RunAsync("INSERT INTO TACCOUNT_PW (szUserID, szPasswd) VALUES (@name, @pw)");
            a.Id = (await new SsoTokens(Global!).FindAccountAsync(a.Name))!.Value;
            await new GlobalDatabase(Global!).AgreementAsync(a.Id);      // a new account is asked to accept the terms first
            return a;
        }

        public async ValueTask DisposeAsync() => await RunAsync(
            "DELETE TSSOTOKEN WHERE dwUserID = @id; DELETE TCURRENTUSER WHERE dwUserID = @id; DELETE TLOG WHERE dwUserID = @id; " +
            "DELETE TUSERINFOTABLE WHERE dwUserID = @id; DELETE TCASHITEMCABINETTABLE WHERE dwUserID = @id; DELETE USERIPLOG WHERE USERNAME = @name; DELETE TACCOUNT_PW WHERE dwUserID = @id");

        private async Task RunAsync(string sql)
        {
            await using var c = new SqlConnection(Global);
            await c.OpenAsync();
            await using var cmd = new SqlCommand(sql, c);
            cmd.Parameters.AddWithValue("@id", (int)Id);
            cmd.Parameters.AddWithValue("@name", Name);
            cmd.Parameters.AddWithValue("@pw", Password);
            await cmd.ExecuteNonQueryAsync();
        }
    }
}
