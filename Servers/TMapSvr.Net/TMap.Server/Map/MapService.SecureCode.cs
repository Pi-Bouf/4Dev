using TMap.Data;
using TMap.Protocol;

namespace TMap.Server.Map;

/// <summary>C++ <c>TSECURE</c> — an account's security code.</summary>
public sealed class SecureCode
{
    public string Code = "";
    public byte Tries;
    public bool Disabled;
    /// <summary>C++ <c>m_dwTick</c> (a tick count there): the unix time the lock after too many wrong tries ends, 0 when none.</summary>
    public long LockUntil;
}

/// <summary>
/// The security code, batch S7d (C++ CSHandler.cpp:17831–18503, CSSender.cpp:140–190 and 6261–6385, SSHandler.cpp:3450 and 4600).
/// <list type="bullet">
/// <item><b>The code</b> belongs to the account (<c>TGLOBAL_GSP.TSECURECODE</c>), read when the character enters and shown in
/// <c>CS_CHARINFO_ACK</c> (made, unlocked, switched off). The player makes it (<c>CS_SC_CREATECODE_REQ</c>, unlocked at once),
/// changes it, switches it off with the code and on again, unlocks the session with it, checks it, and asks how long a lock has
/// left.</item>
/// <item><b>The lock</b>: while a code is on and the session is not unlocked, the item, money, mail, guild, friend, store, auction
/// and cash requests the C++ guards (<see cref="SecureLocked"/>) are refused with <c>CS_SC_UNLOCK_ACK</c>, so the client asks for
/// the code (a held item is also put back, <c>MI_SAMEPOS</c>).</item>
/// <item><b>Wrong tries</b>: ten lock the code for 24 hours; meanwhile every answer is "too many wrong attempts".</item>
/// </list>
/// <para><b>Deviations:</b> each change is saved at once (the C++ saves the code with the character, at logout); the lock's end is
/// kept as a unix time (the C++ stored a <c>GetTickCount</c> deadline, meaningless after a restart).</para>
/// <para><b>C++ bugs fixed:</b> unlocking an already-unlocked session with the right code counted as a wrong try; the 24-hour lock
/// was lifted only when the client asked for its time left (now also on any code request after it ends); a new code was taken
/// unchecked (now 1–50 characters, the column's size, else <c>TSC_ACK_CODECREATEFAIL</c>).</para>
/// </summary>
public sealed partial class MapService
{
    // TSC_ACK_TYPE (NetCode.h:2694)
    private const byte TscNone = 0, TscCodeExist = 1, TscCreateSuccess = 2, TscCreateFail = 3, TscEnabled = 4, TscCodeChanged = 5,
        TscCodeDisabled = 6, TscWrongCode = 7, TscCodeUnlocked = 8, TscCorrectCode = 9, TscTooManyWrong = 10;
    private const byte MaxSecurityTries = 10;                                                    // TMapType.h:138
    private const long SecureLockSeconds = 24 * 3600;
    private const int MaxSecureCodeLength = 50;

    public ISecureStore? SecureStore { get; set; }

    /// <summary>The requests the C++ refuses while the code is locked (every <c>GetSecureCode()</c> guard in CSHandler.cpp).</summary>
    private static readonly HashSet<ushort> SecureLocked = new()
    {
        Msg.CS_MOVEITEM_REQ, Msg.CS_SKILLBUY_REQ, Msg.CS_GUILDLEAVE_REQ, Msg.CS_GUILDKICKOUT_REQ, Msg.CS_GUILDCABINETTAKEOUT_REQ,
        Msg.CS_GUILDCONTRIBUTION_REQ, Msg.CS_GUILDARTICLEADD_REQ, Msg.CS_GUILDARTICLEDEL_REQ, Msg.CS_GUILDARTICLEUPDATE_REQ,
        Msg.CS_GUILDTACTICSKICKOUT_REQ, Msg.CS_CABINETPUTIN_REQ, Msg.CS_CABINETTAKEOUT_REQ, Msg.CS_ITEMBUY_REQ, Msg.CS_MAGICITEMBUY_REQ,
        Msg.CS_ITEMSELL_REQ, Msg.CS_FRIENDERASE_REQ, Msg.CS_ITEMUPGRADE_REQ, Msg.CS_FRIENDGROUPDELETE_REQ, Msg.CS_POSTSEND_REQ,
        Msg.CS_POSTDEL_REQ, Msg.CS_POSTGETITEM_REQ, Msg.CS_POSTRETURN_REQ, Msg.CS_ITEMUSE_REQ, Msg.CS_INVENDEL_REQ, Msg.CS_INVENMOVE_REQ,
        Msg.CS_STOREOPEN_REQ, Msg.CS_STOREITEMBUY_REQ, Msg.CS_PETEFFECTCHANGE_REQ, Msg.CS_CASHITEMGET_REQ, Msg.CS_SOULMATEREG_REQ,
        Msg.CS_DURATIONREP_REQ, Msg.CS_REFINE_REQ, Msg.CS_CASHITEMPUTIN_REQ, Msg.CS_GUILDPOINTREWARD_REQ, Msg.CS_AUCTIONREG_REQ,
        Msg.CS_AUCTIONBID_REQ, Msg.CS_AUCTIONBUYDIRECT_REQ, Msg.CS_WARLORDSAY_REQ,
    };

    /// <summary>The C++ guard at the top of each locked request: a code that is on and not unlocked this session refuses it.</summary>
    private bool SecureRefuses(ClientSession s, ushort id)
    {
        if (!SecureLocked.Contains(id) || s.Char is not { Secure: { Disabled: false } } ch || ch.SecureUnlocked) return false;
        SendCS_SC_UNLOCK_ACK(s, ch, TscNone);
        if (id == Msg.CS_MOVEITEM_REQ) SendCS_MOVEITEM_ACK(s, MoveItemResult.SamePos);
        if (id == Msg.CS_CASHITEMPUTIN_REQ) s.Send(new PacketWriter(Msg.CS_CASHITEMPUTIN_ACK, capacity: 5).WriteByte(CashShopInternal).WriteUInt32(0));   // CSHandler.cpp:14566
        return true;
    }

    /// <summary>C++ <c>OnDM_LOADCHAR_REQ</c>'s <c>CTBLSecureCode</c>: read once, when the character first enters.</summary>
    private async Task LoadSecureCode(ClientSession s, Character ch)
    {
        if (ch.SecureLoaded || SecureStore is not { } db) return;
        var row = await Safe(() => db.LoadSecureCodeAsync(s.UserId), null);
        ch.Secure = row is null ? null : new SecureCode { Code = row.Code, Tries = row.Tries, Disabled = !row.Enabled, LockUntil = row.LockUntil };
        ch.SecureLoaded = true;
    }

    private void SaveSecureCode(ClientSession s, SecureCode sc)
    {
        if (SecureStore is not { } db) return;
        uint userId = s.UserId;
        var row = new SecureCodeRow(sc.Code, !sc.Disabled, sc.Tries, sc.LockUntil);
        _ = EnqueueDbWrite(() => db.SaveSecureCodeAsync(userId, row));
    }

    /// <summary>The lock after too many tries, lifted once its time is over (the C++ lifted it only in <c>OnCS_SC_GETLOCKTIME_REQ</c>).
    /// True while it holds.</summary>
    private bool SecureLockHolds(ClientSession s, SecureCode sc)
    {
        if (sc.Tries < MaxSecurityTries) return false;
        if (sc.LockUntil == 0) { sc.LockUntil = UnixNow() + SecureLockSeconds; SaveSecureCode(s, sc); }
        if (UnixNow() < sc.LockUntil) return true;
        sc.Tries = 0; sc.LockUntil = 0;
        SaveSecureCode(s, sc);
        return false;
    }

    /// <summary>A wrong code: one more try, the 24-hour lock from the tenth.</summary>
    private void SecureWrongTry(ClientSession s, SecureCode sc)
    {
        if (sc.Tries < byte.MaxValue) sc.Tries++;
        if (sc.Tries >= MaxSecurityTries && sc.LockUntil == 0) sc.LockUntil = UnixNow() + SecureLockSeconds;
        SaveSecureCode(s, sc);
    }

    private static bool ValidSecureCode(string code) => code.Length is > 0 and <= MaxSecureCodeLength;

    /// <summary>C++ <c>OnCS_SC_CREATECODE_REQ</c>.</summary>
    private void OnCS_SC_CREATECODE_REQ(ClientSession s, PacketReader r)
    {
        string code = r.ReadString();
        if (s.State != EnterState.InGame || !s.IsMain || s.Char is not { } ch) return;
        if (ch.Secure is not null) { SendSc(s, Msg.CS_SC_CREATECODE_ACK, TscCodeExist); return; }
        if (!ValidSecureCode(code)) { SendSc(s, Msg.CS_SC_CREATECODE_ACK, TscCreateFail); return; }
        ch.Secure = new SecureCode { Code = code };
        ch.SecureUnlocked = true;
        SaveSecureCode(s, ch.Secure);
        SendSc(s, Msg.CS_SC_CREATECODE_ACK, TscCreateSuccess);
    }

    /// <summary>C++ <c>OnCS_SC_CHANGECODE_REQ</c>.</summary>
    private void OnCS_SC_CHANGECODE_REQ(ClientSession s, PacketReader r)
    {
        string oldCode = r.ReadString(), newCode = r.ReadString();
        if (s.State != EnterState.InGame || !s.IsMain || s.Char is not { Secure: { } sc } ch) return;
        if (SecureLockHolds(s, sc)) { SendCS_SC_UNLOCK_ACK(s, ch, TscNone); return; }
        if (sc.Code != oldCode) { SecureWrongTry(s, sc); SendSc(s, Msg.CS_SC_CHANGECODE_ACK, TscWrongCode, sc.Tries); return; }
        if (!ValidSecureCode(newCode)) { SendSc(s, Msg.CS_SC_CHANGECODE_ACK, TscCreateFail, sc.Tries); return; }
        sc.Code = newCode; sc.Tries = 0; sc.LockUntil = 0;
        ch.SecureUnlocked = true;
        SaveSecureCode(s, sc);
        SendSc(s, Msg.CS_SC_CHANGECODE_ACK, TscCodeChanged, sc.Tries);
    }

    /// <summary>C++ <c>OnCS_SC_DISABLECODE_REQ</c>.</summary>
    private void OnCS_SC_DISABLECODE_REQ(ClientSession s, PacketReader r)
    {
        string code = r.ReadString();
        if (s.State != EnterState.InGame || !s.IsMain || s.Char is not { Secure: { } sc } ch) return;
        if (SecureLockHolds(s, sc)) { SendCS_SC_UNLOCK_ACK(s, ch, TscNone); return; }
        if (sc.Code != code) { SecureWrongTry(s, sc); SendSc(s, Msg.CS_SC_DISABLECODE_ACK, TscWrongCode, sc.Tries); return; }
        sc.Disabled = true; sc.Tries = 0;
        ch.SecureUnlocked = true;
        SaveSecureCode(s, sc);
        SendSc(s, Msg.CS_SC_DISABLECODE_ACK, TscCodeDisabled, sc.Tries);
    }

    /// <summary>C++ <c>OnCS_SC_ENABLECODE_REQ</c>: no code asked — switching it back on only protects more.</summary>
    private void OnCS_SC_ENABLECODE_REQ(ClientSession s)
    {
        if (s.State != EnterState.InGame || !s.IsMain || s.Char is not { Secure: { } sc }) return;
        sc.Disabled = false;
        SaveSecureCode(s, sc);
        SendSc(s, Msg.CS_SC_ENABLECODE_ACK, TscEnabled);
    }

    /// <summary>C++ <c>OnCS_SC_UNLOCK_REQ</c>.</summary>
    private void OnCS_SC_UNLOCK_REQ(ClientSession s, PacketReader r)
    {
        string code = r.ReadString();
        if (s.State != EnterState.InGame || !s.IsMain || s.Char is not { Secure: { } sc } ch) return;
        if (SecureLockHolds(s, sc)) { SendCS_SC_UNLOCK_ACK(s, ch, TscNone); return; }
        if (sc.Code != code) { SecureWrongTry(s, sc); SendCS_SC_UNLOCK_ACK(s, ch, TscWrongCode); return; }
        ch.SecureUnlocked = true;
        if (sc.Tries != 0) { sc.Tries = 0; SaveSecureCode(s, sc); }
        SendCS_SC_UNLOCK_ACK(s, ch, TscCodeUnlocked);
    }

    /// <summary>C++ <c>OnCS_SC_CHECKCODE_REQ</c>: the code checked, the session left as it is.</summary>
    private void OnCS_SC_CHECKCODE_REQ(ClientSession s, PacketReader r)
    {
        string code = r.ReadString();
        if (s.State != EnterState.InGame || !s.IsMain || s.Char is not { Secure: { } sc } ch) return;
        if (SecureLockHolds(s, sc)) { SendCS_SC_UNLOCK_ACK(s, ch, TscNone); return; }
        if (sc.Code != code) { SecureWrongTry(s, sc); SendCS_SC_CHECKCODE_ACK(s, ch, TscWrongCode); return; }
        if (sc.Tries != 0) { sc.Tries = 0; SaveSecureCode(s, sc); }
        SendCS_SC_CHECKCODE_ACK(s, ch, TscCorrectCode);
    }

    /// <summary>C++ <c>OnCS_SC_GETLOCKTIME_REQ</c>: the lock's time left, or — over — lifted.</summary>
    private void OnCS_SC_GETLOCKTIME_REQ(ClientSession s)
    {
        if (s.State != EnterState.InGame || !s.IsMain || s.Char is not { Secure: { LockUntil: not 0 } sc } ch || sc.Tries < MaxSecurityTries) return;
        if (!SecureLockHolds(s, sc)) { SendCS_SC_UNLOCK_ACK(s, ch, TscNone); return; }
        var left = TimeSpan.FromSeconds(sc.LockUntil - UnixNow());
        var w = new PacketWriter(Msg.CS_SC_GETLOCKTIME_ACK, capacity: 2);
        w.WriteByte((byte)left.Hours); w.WriteByte((byte)left.Minutes);                        // CTimeSpan GetHours / GetMinutes
        s.Send(w);
    }

    private static void SendSc(ClientSession s, ushort id, byte result)
    {
        var w = new PacketWriter(id, capacity: 1);
        w.WriteByte(result);
        s.Send(w);
    }

    private static void SendSc(ClientSession s, ushort id, byte result, byte tries)
    {
        var w = new PacketWriter(id, capacity: 2);
        w.WriteByte(result); w.WriteByte(tries);
        s.Send(w);
    }

    /// <summary>C++ <c>SendCS_SC_UNLOCK_ACK</c>: while locked out by wrong tries it says so instead (<c>CS_SC_CHECKCODE_ACK</c>).</summary>
    private static void SendCS_SC_UNLOCK_ACK(ClientSession s, Character ch, byte result)
    {
        byte tries = ch.Secure?.Tries ?? 0;
        if (tries >= MaxSecurityTries) { SendCS_SC_CHECKCODE_ACK(s, ch, TscTooManyWrong); return; }
        SendSc(s, Msg.CS_SC_UNLOCK_ACK, result, tries);
    }

    /// <summary>C++ <c>SendCS_SC_CHECKCODE_ACK</c>.</summary>
    private static void SendCS_SC_CHECKCODE_ACK(ClientSession s, Character ch, byte result)
    {
        byte tries = ch.Secure?.Tries ?? 0;
        SendSc(s, Msg.CS_SC_CHECKCODE_ACK, tries >= MaxSecurityTries ? TscTooManyWrong : result, tries);
    }
}
