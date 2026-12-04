using Microsoft.Extensions.Logging;
using TWorld.Protocol;

namespace TWorld.Server.World;

/// <summary>
/// Reserved mails (C++ OnTimer's per-minute <c>DM_RESERVEDPOSTSEND_REQ</c> → <c>OnDM_RESERVEDPOSTSEND_REQ</c> /
/// <c>OnDM_RESERVEDPOSTRECV_ACK</c>, SSHandler.cpp:6555): once a minute, up to 30 letters waiting in <c>TRESERVEDPOST</c> are sent
/// by <c>TGetReservedPost</c> (the proc writes the letter and its item and marks the row), and a receiver who is online is told
/// on its map (<c>MW_POSTRECV_REQ</c>).
/// </summary>
public sealed partial class WorldService
{
    private const int ReservedPostsPerMinute = 30;

    private async Task SendReservedPostsAsync()
    {
        if (_gameDb is null) return;
        for (int i = 0; i < ReservedPostsPerMinute; i++)
        {
            (int Ret, uint PostId, string Sender, string Recver, string Title) p;
            try { p = await _gameDb.GetReservedPostAsync(); }
            catch (Exception ex) { _log.LogWarning(ex, "TGetReservedPost failed."); return; }
            if (p.Ret != 0) return;                                                             // none left (1), or a receiver gone (2)

            if (!_state.CharactersByName.TryGetValue(p.Recver, out var ch)) continue;
            var w = new PacketWriter(Msg.MW_POSTRECV_REQ);
            w.WriteUInt32(p.PostId); w.WriteString(p.Sender); w.WriteString(p.Recver); w.WriteString(p.Title); w.WriteByte(1);
            _state.FindMapSvr(ch.MainId)?.Send(w.ToArray());
        }
    }
}
