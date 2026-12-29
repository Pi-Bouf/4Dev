using TLogin.Protocol;

namespace TBot;

/// <summary>
/// <c>--Bot:Scenario=securecode</c>: the security code and the custom cloak list. A (no code) makes one — it is saved for the account;
/// after a relog the character info says made and locked, and moving an item is refused (the client is asked the code); a wrong
/// code counts a try, the right one unlocks and the item moves again; the code is checked, switched off and on. A's account is
/// given a custom cloak look, which A's list shows. After: A's code and the look are removed. No server restart.
/// </summary>
public static partial class Scenarios
{
    private const ushort CS_SC_CREATECODE_REQ = M + 0x0300, CS_SC_CREATECODE_ACK = M + 0x0301, CS_SC_DISABLECODE_REQ = M + 0x0304,
        CS_SC_DISABLECODE_ACK = M + 0x0305, CS_SC_ENABLECODE_REQ = M + 0x0306, CS_SC_ENABLECODE_ACK = M + 0x0307,
        CS_SC_UNLOCK_REQ = M + 0x0308, CS_SC_UNLOCK_ACK = M + 0x0309, CS_SC_CHECKCODE_REQ = M + 0x0310, CS_SC_CHECKCODE_ACK = M + 0x0311,
        CS_CUSTOMCLOAK_LIST_ACK = M + 0x0395, CS_CUSTOMCLOAK_LIST_REQ = M + 0x0397;
    private const string BotCode = "2468";
    private const short BotCloakLook = 69;

    private static async Task<int> RunSecureCodeAsync(BotConfig cfg)
    {
        var db = new GameDb(cfg.GameConnectionString);
        uint idA = await FirstChar(db, cfg.Account);
        int userA = Convert.ToInt32((await db.RowAsync("SELECT dwUserID FROM TCHARTABLE WHERE dwCharID=@p0", (int)idA))![0]);
        if (await db.RowAsync("SELECT 1 FROM TGLOBAL_GSP.dbo.TSECURECODE WHERE dwUserID=@p0", userA) is not null)
        { Report("securecode", "A's account already has a code; not touching it"); return 2; }
        bool ownLook = await db.RowAsync("SELECT 1 FROM TCUSTOMCLOAKTABLE WHERE dwUserID=@p0 AND wID=@p1", userA, BotCloakLook) is null;
        try
        {
            if (ownLook) await db.ExecAsync("INSERT INTO TCUSTOMCLOAKTABLE (wID, dDateCreate, dwUserID) VALUES (@p1, GETDATE(), @p0)", userA, BotCloakLook);
            var cfgA = Clone(cfg, cfg.Account, "[A]");
            using (var a = new Bot(cfgA))
            {
                a.Enter();
                Check("securecode: no code at first (CS_CHARINFO_ACK)", a.Spawn.SecureMade == 0, $"{a.Spawn}");
                a.Send(Req(CS_SC_CREATECODE_REQ, w => w.WriteString(BotCode)));
                var made = a.TryWait(CS_SC_CREATECODE_ACK);
                await Task.Delay(500);
                var row = await db.RowAsync("SELECT strSecurityCode, bEnabled FROM TGLOBAL_GSP.dbo.TSECURECODE WHERE dwUserID=@p0", userA);
                Check("securecode: the code is made (CODECREATESUCCESS) and saved for the account", made is not null && made.ReadByte() == 2
                    && row is not null && (string)row[0] == BotCode && Convert.ToInt32(row[1]) == 1, Describe(made));
            }
            await Task.Delay(4000);
            using (var a = new Bot(cfgA))
            {
                a.Enter();
                Check("securecode: after a relog the code is made and locked", a.Spawn is { SecureMade: 1, SecureUnlocked: 0, SecureOff: 0 }, $"{a.Spawn}");
                a.Send(MoveItem(InvenBackpack, 0, InvenBackpack, 1));
                var asked = a.TryWait(CS_SC_UNLOCK_ACK);
                var back = a.TryWait(CS_MOVEITEM_ACK, timeoutMs: 1000);
                Check("securecode: moving an item while locked asks the code (SC_UNLOCK_ACK none) and puts it back", asked is not null
                    && asked.ReadByte() == 0 && back is not null, Describe(asked));

                a.Send(Req(CS_SC_UNLOCK_REQ, w => w.WriteString("0000")));
                var wrong = a.TryWait(CS_SC_UNLOCK_ACK);
                Check("securecode: a wrong code counts a try (WRONGCODE, 1)", wrong is not null && (wrong.ReadByte(), wrong.ReadByte()) == (7, 1), Describe(wrong));
                a.Send(Req(CS_SC_UNLOCK_REQ, w => w.WriteString(BotCode)));
                var open = a.TryWait(CS_SC_UNLOCK_ACK);
                Check("securecode: the right code unlocks (CODEUNLOCKED, 0 tries)", open is not null && (open.ReadByte(), open.ReadByte()) == (8, 0), Describe(open));

                a.Send(MoveItem(InvenBackpack, 0, InvenBackpack, 1));
                var free = a.TryWait(CS_SC_UNLOCK_ACK, timeoutMs: 1500);
                Check("securecode: unlocked, moving an item is no longer held back", free is null, Describe(free));

                a.Send(Req(CS_SC_CHECKCODE_REQ, w => w.WriteString(BotCode)));
                var check = a.TryWait(CS_SC_CHECKCODE_ACK);
                Check("securecode: the code checks out (CORRECTCODE)", check is not null && check.ReadByte() == 9, Describe(check));
                a.Send(Req(CS_SC_DISABLECODE_REQ, w => w.WriteString(BotCode)));
                var off = a.TryWait(CS_SC_DISABLECODE_ACK);
                a.Send(Req(CS_SC_ENABLECODE_REQ, _ => { }));
                var on = a.TryWait(CS_SC_ENABLECODE_ACK);
                Check("securecode: switched off (CODEDISABLED) and on again (ENABLED)", off is not null && off.ReadByte() == 6
                    && on is not null && on.ReadByte() == 4, $"{Describe(off)}, {Describe(on)}");

                a.Send(Req(CS_CUSTOMCLOAK_LIST_REQ, _ => { }));
                var looks = a.TryWait(CS_CUSTOMCLOAK_LIST_ACK);
                bool hasLook = looks is not null && Read(looks, r =>
                {
                    int n = r.ReadUInt16();
                    bool found = false;
                    for (int i = 0; i < n; i++) { found |= r.ReadUInt16() == BotCloakLook; r.ReadInt64(); }
                    return found;
                });
                Check("cloak: the account's custom cloak looks are listed", hasLook, Describe(looks));
                Check("byte check: every packet to [A] decodes with a valid checksum", a.BadPackets == 0, $"{a.BadPackets} of {a.Received.Count} corrupt");
            }
        }
        finally
        {
            await Task.Delay(1500);
            await db.ExecAsync("DELETE FROM TGLOBAL_GSP.dbo.TSECURECODE WHERE dwUserID=@p0", userA);
            if (ownLook) await db.ExecAsync("DELETE FROM TCUSTOMCLOAKTABLE WHERE dwUserID=@p0 AND wID=@p1", userA, BotCloakLook);
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] A's code and cloak look removed");
        }
        return PrintResults();
    }
}
