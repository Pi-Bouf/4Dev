# Database baselines

The two databases every new install starts from. `Database/restore.sql` restores them on the first
`docker compose up`, then the migrations run on top.

| File | Database | What's inside |
|---|---|---|
| `TGLOBAL.bak` | `TGlobal_gsp` | Server list, cash shop, global settings |
| `TGAME.bak` | `TGame_gsp` | Items, monsters, quests, maps, skills… |

They are small: 5 MB to download, about 33 MB on disk.

They are the original RageZone databases **without the players' data**: no accounts, emails, IPs, login
logs, bans, or leftovers of deleted characters and guilds. No guild owns a fort or castle yet, and the taxes
start at zero. They are stored with Git LFS and need SQL Server 2022.

## Making them again

Only needed to start over from the original backups. Use a **throwaway** SQL Server 2022, never the one you play on:

1. Restore the originals as `TGlobal_gsp` and `TGame_gsp`.
2. Run `clean.sql` with `sqlcmd -I -b`.
3. Back up both databases with `WITH COMPRESSION, CHECKSUM`.
4. Make a second backup `WITH NO_COMPRESSION` and search it for emails, `PWD=`
   and `WSID=` (old connection strings). SQL Server keeps deleted data in odd
   places (free pages, column statistics), so check the file, not only the tables.

Never commit the original `.bak` files: they contain real people's data.
