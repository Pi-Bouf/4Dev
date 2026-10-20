using TLogin.Protocol;

namespace TBot;

/// <summary>
/// <c>--Bot:Scenario=sms</c>: SMS letters on the live proc (<c>TSaveSMS</c> → <c>TGLOBAL_GSP.TSMSTABLE</c>). A is given two
/// "Written Request" letters (item 8301). A sends B a message: it is queued for B's account and a letter is used. A sends one to
/// a name nobody has: refused (SMS_NOTARGET) and the letter comes back. After: the letters and the queued rows are removed.
/// </summary>
public static partial class Scenarios
{
    private const ushort CS_SMSSEND_REQ = M + 0x0153, CS_SMSSEND_ACK = M + 0x0154;
    private const ushort SmsLetter = 8301;
    private const long SmsLetterDlId = 7_700_000_002;
    private const byte SmsLetterSlot = 46;

    private static async Task<int> RunSmsAsync(BotConfig cfg)
    {
        var db = new GameDb(cfg.GameConnectionString);
        uint idA = await FirstChar(db, cfg.Account);
        var start = (DateTime)(await db.RowAsync("SELECT DATEADD(minute, -1, GETDATE())"))![0];          // the database's clock
        string nameA = (string)(await db.RowAsync("SELECT szNAME FROM TCHARTABLE WHERE dwCharID=@p0", (int)idA))![0];
        try
        {
            await db.ExecAsync("DELETE FROM TITEMTABLE WHERE dlID=@p0 OR (bOwnerType=0 AND dwOwnerID=@p1 AND bStorageType=0 AND dwStorageID=255 AND bItemID=@p2)",
                SmsLetterDlId, (int)idA, (int)SmsLetterSlot);
            await db.ExecAsync(@"INSERT INTO TITEMTABLE (dlID, bStorageType, dwStorageID, bOwnerType, dwOwnerID, bItemID, wItemID, bLevel,
                bCount, bGLevel, dwDuraMax, dwDuraCur, bRefineCur, dEndTime, bGradeEffect, bMagic1, bMagic2, bMagic3, bMagic4, bMagic5,
                bMagic6, wValue1, wValue2, wValue3, wValue4, wValue5, wValue6, dwTime1, dwTime2, dwTime3, dwTime4, dwTime5, dwTime6,
                bGem, wMoggItemID)
                VALUES (@p0, 0, 255, 0, @p1, @p2, @p3, 0, 2, 0, 0, 0, 0, '1900-01-01', 0, 0,0,0,0,0,0, 0,0,0,0,0,0, 0,0,0,0,0,0, 0, 0)",
                SmsLetterDlId, (int)idA, (int)SmsLetterSlot, (int)SmsLetter);
            await Sms(cfg, db, nameA, start);
        }
        finally
        {
            await Task.Delay(2500);
            await db.ExecAsync("DELETE FROM TITEMTABLE WHERE bOwnerType=0 AND dwOwnerID=@p0 AND wItemID=@p1", (int)idA, (int)SmsLetter);
            await db.ExecAsync("DELETE FROM TGLOBAL_GSP.dbo.TSMSTABLE WHERE szSender=@p0 AND dateSend >= @p1", nameA, start);
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] the letters and the queued messages removed");
        }
        return PrintResults();
    }

    private static async Task Sms(BotConfig cfg, GameDb db, string nameA, DateTime start)
    {
        using var a = new Bot(Clone(cfg, cfg.Account, "[A]"));
        using var b = new Bot(Clone(cfg, cfg.Account2, "[B]"));
        a.Enter(); b.Enter();
        Thread.Sleep(1500);
        string nameB = b.Spawn.Name;
        PacketWriter Send(string to) => Req(CS_SMSSEND_REQ, w =>
        {
            w.WriteByte(InvenBackpack); w.WriteByte(SmsLetterSlot); w.WriteByte(1); w.WriteString(to); w.WriteString("TBot hello");
        });

        a.Send(Send(nameB));
        var ok = a.TryWait(CS_SMSSEND_ACK);
        var used = a.TryWait(CS_UPDATEITEM_ACK, timeoutMs: 1000);
        await Task.Delay(500);
        var row = await db.RowAsync("SELECT szCharName, szMessage FROM TGLOBAL_GSP.dbo.TSMSTABLE WHERE szSender=@p0 AND dateSend >= @p1", nameA, start);
        Check("sms: a letter to B is queued for B (SMS_SUCCESS) and the item used", ok is not null
            && Read(ok, r => (r.ReadByte(), r.ReadByte(), r.ReadString())) == (0, 1, nameB) && used is not null
            && row is not null && (string)row[0] == nameB && (string)row[1] == "TBot hello", Describe(ok));

        a.Send(Send("Nobodyhere"));
        var refused = a.TryWait(CS_SMSSEND_ACK);
        var back = a.TryWait(CS_ADDITEM_ACK, timeoutMs: 2000);
        Check("sms: a letter to no one is refused (SMS_NOTARGET) and the item comes back", refused is not null
            && Read(refused, r => (r.ReadByte(), r.ReadByte(), r.ReadString())).Item1 == 4 && back is not null, Describe(refused));

        foreach (var bot in new[] { a, b })
            Check($"byte check: every packet to {bot.Tag} decodes with a valid checksum", bot.BadPackets == 0, $"{bot.BadPackets} of {bot.Received.Count} corrupt");
    }
}
