-- Turns the original RageZone databases into the clean baselines of this folder (TGLOBAL.bak / TGAME.bak).
-- See README.md. NEVER run this on a server you play on: it deletes every account, log and character row.
SET NOCOUNT ON;
SET XACT_ABORT ON;

IF DB_ID('TGlobal_gsp') IS NULL OR DB_ID('TGame_gsp') IS NULL OR OBJECT_ID('TGlobal_gsp.dbo._SchemaMigrations') IS NOT NULL
BEGIN
    RAISERROR('Run this only on a fresh restore of the original backups, before any migration.', 16, 1);
    SET NOEXEC ON;
END
GO

---------------------------------------------------------------- accounts, logs, secrets
USE [TGlobal_gsp];
GO
DECLARE @sql NVARCHAR(MAX) = N'';
SELECT @sql = @sql + N'TRUNCATE TABLE ' + QUOTENAME(SCHEMA_NAME(schema_id)) + N'.' + QUOTENAME(name) + N';'
FROM sys.tables
WHERE name IN ('TACCOUNT', 'TACCOUNT_PW', 'TALLCHARTABLE', 'TALLCHARTABLE_TRIGGER', 'TCASHTESTTABLE', 'TCURRENTUSER',
               'TUSERINFOTABLE', 'TUSERPROTECTED', 'TRESERVEDNAME', 'TCASHITEMBUYTABLE',
               'TPCBANGPLAYTABLE', 'USERIPLOG', 'IPBLACKLIST_game', 'TLOG',
               'TMANAGER');     -- its only operator was login 1 / password 1
EXEC (@sql);

-- Forbidden names: keep the game's own words, drop the ones that are real people's names (listed by hash, not in clear).
DELETE FROM dbo.TKEEPINGNAME WHERE HASHBYTES('SHA2_256', CAST(szName AS NVARCHAR(50))) IN (
    0xEBBDDDDCDED3AA1C6986BF6D0026DCBA5BA6082890A5C0A0F7D3E51730DDC4BB,
    0x2F185FD5FB6E4209154D10C9BA85B3AE041BC07EB4ACF734F6508D19C33C8CC7,
    0x2AC78D3173975710BF4340A9D0A3488470E2C4079ADAB398AB0EE84A0DF1F06B,
    0xED27997D697D2AB8F0DF24EE42FEE3D448AC9CE90AC6217B97ACD3677F80AC1E);
IF @@ROWCOUNT <> 4 RAISERROR('Expected to remove 4 names.', 16, 1);

-- Set again at the first start: the password by migration 002, the address by SERVER_IP (run-migrations.sh).
UPDATE dbo.TGROUP SET szPasswd = '';
UPDATE dbo.TIPADDR SET szIPAddr = '127.0.0.1', szPriAddr = '127.0.0.1';

-- Scratch tables that nothing uses, and the diagram / source-control leftovers of SQL Server 2000 (they held an old sa password).
DROP TABLE dbo.dtproperties, dbo.ttempuser, dbo.ttemplevel, dbo.TEVENTGIVEERROR, dbo.TEVENTHORSE, dbo.TCASHITEMCABINETTABLE_temp,
    dbo.TEMPUSERID, dbo.TTEMPCASHITEM, dbo.TEVENT042501TL, dbo.TLogTest, dbo.TUSERPROTECTED_old, dbo.TempEvent, dbo.TTESTLOGINUSER,
    dbo.TUNIFYCASHITEM, dbo.TUNIFYPOSTITEMTABLE;
GO
DECLARE @sql NVARCHAR(MAX) = N'';
SELECT @sql = @sql + N'DROP PROCEDURE ' + QUOTENAME(SCHEMA_NAME(schema_id)) + N'.' + QUOTENAME(name) + N';' FROM sys.procedures WHERE name LIKE 'dt[_]%';
EXEC (@sql);
GO

---------------------------------------------------------------- what deleted characters and guilds left behind
USE [TGame_gsp];
GO
DECLARE @sql NVARCHAR(MAX) = N'';
SELECT @sql = @sql + N'TRUNCATE TABLE ' + QUOTENAME(SCHEMA_NAME(schema_id)) + N'.' + QUOTENAME(name) + N';'
FROM sys.tables
WHERE name IN ('TTITLETABLE', 'TMEDALS', 'TRANKING', 'TCOMPANIONITEMTABLE', 'TLASTCOMPANIONTABLE', 'TLASTMONTHPOINTTABLE',
               'TLASTTOTALPOINTTABLE', 'TGUILDSTATSTABLE');
EXEC (@sql);
TRUNCATE TABLE dbo.TCUSTOMCLOAKTABLE;
GO

---------------------------------------------------------------- a new world: no guild owns a territory yet, the taxes start empty
-- The kingdoms keep their forts and castles. Guild 0 is what the game itself writes when a kingdom holds a fort without a guild.
UPDATE dbo.TLOCALTABLE SET dwGuild = 0, szHero = '', dateHero = 0;
UPDATE dbo.TCASTLETABLE SET dwGuildID = 0, szHero = '', dateHero = 0;
UPDATE dbo.TLOCALOCCUPYTABLE SET dwGuildID = 0;
UPDATE dbo.TTAXTABLE SET dwMoney = 0;

-- Old copies and scratch tables that no procedure and no server uses.
DROP TABLE dbo.TITEMCHART_bak, dbo.TGUILDTABLE_copy, dbo.STATISTICACCOUNT, dbo.STATISTICTEMP, dbo.TCHANGEDITEM, dbo.TERASEITEM, dbo.TEST,
    dbo.TSAVEDCUSTOMCLOAKTABLE, dbo.TCOMPANIONBONUSCHART_EMPTY, dbo.dtproperties;
GO
DECLARE @sql NVARCHAR(MAX) = N'';
SELECT @sql = @sql + N'DROP PROCEDURE ' + QUOTENAME(SCHEMA_NAME(schema_id)) + N'.' + QUOTENAME(name) + N';' FROM sys.procedures WHERE name LIKE 'dt[_]%';
EXEC (@sql);
GO

---------------------------------------------------------------- backdoor: TSaveChar mailed the database password to one player name
-- (same fix as migration 023, which is for the databases made before it)
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
GO
DECLARE @d NVARCHAR(MAX) = OBJECT_DEFINITION(OBJECT_ID('dbo.TSaveChar'));
DECLARE @a INT = CHARINDEX('DECLARE @szName VARCHAR(255)', @d);
DECLARE @pw INT = CHARINDEX('SELECT szPasswd FROM TGLOBAL_GSP.DBO.TGROUP', @d);
DECLARE @b INT = CHARINDEX('COMMIT TRAN TSAVECHAR', @d, CHARINDEX('EXEC TEventItemGive', @d, @pw));
DECLARE @c INT = CHARINDEX('CREATE PROCEDURE', @d);
IF @pw = 0 OR @a = 0 OR @a > @pw OR @b <= @pw OR @c = 0 OR @c > @a
    RAISERROR('TSaveChar: backdoor block not found.', 16, 1);
ELSE
BEGIN
    SET @d = STUFF(STUFF(@d, @a, @b - @a, ''), @c, 6, 'ALTER');
    EXEC (@d);
END
GO
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
GO

---------------------------------------------------------------- statistics keep samples of deleted rows (names, emails, IPs)
-- SQL Server creates them again by itself when it needs them.
USE [TGlobal_gsp];
GO
DECLARE @sql NVARCHAR(MAX) = N'';
SELECT @sql = @sql + N'DROP STATISTICS ' + QUOTENAME(SCHEMA_NAME(t.schema_id)) + N'.' + QUOTENAME(t.name) + N'.' + QUOTENAME(s.name) + N';'
FROM sys.stats s JOIN sys.tables t ON t.object_id = s.object_id
WHERE s.auto_created = 1;
EXEC (@sql);
GO
USE [TGame_gsp];
GO
DECLARE @sql NVARCHAR(MAX) = N'';
SELECT @sql = @sql + N'DROP STATISTICS ' + QUOTENAME(SCHEMA_NAME(t.schema_id)) + N'.' + QUOTENAME(t.name) + N'.' + QUOTENAME(s.name) + N';'
FROM sys.stats s JOIN sys.tables t ON t.object_id = s.object_id
WHERE s.auto_created = 1;
EXEC (@sql);
GO

---------------------------------------------------------------- lighter files: small tables share their pages (64 KB each otherwise)
ALTER DATABASE [TGlobal_gsp] SET MIXED_PAGE_ALLOCATION ON;
ALTER DATABASE [TGame_gsp] SET MIXED_PAGE_ALLOCATION ON;
ALTER DATABASE [TGame_gsp] SET AUTO_SHRINK OFF;
GO

---------------------------------------------------------------- deleted rows stay readable in the file until their pages are wiped
USE [TGlobal_gsp];
GO
DECLARE @sql NVARCHAR(MAX) = N'';
SELECT @sql = @sql + N'ALTER TABLE ' + QUOTENAME(SCHEMA_NAME(schema_id)) + N'.' + QUOTENAME(name) + N' REBUILD;'
                   + N'ALTER INDEX ALL ON ' + QUOTENAME(SCHEMA_NAME(schema_id)) + N'.' + QUOTENAME(name) + N' REBUILD;' FROM sys.tables;
EXEC (@sql);
CHECKPOINT;
WAITFOR DELAY '00:00:02';
DBCC SHRINKFILE (TGLOBAL_Data, 1) WITH NO_INFOMSGS;
CHECKPOINT;
DBCC SHRINKFILE (TGLOBAL_Log, 1) WITH NO_INFOMSGS;
CHECKPOINT;
DBCC SHRINKFILE (TGLOBAL_Log, 1) WITH NO_INFOMSGS;
CHECKPOINT;
GO
USE [TGame_gsp];
GO
DECLARE @sql NVARCHAR(MAX) = N'';
SELECT @sql = @sql + N'ALTER TABLE ' + QUOTENAME(SCHEMA_NAME(schema_id)) + N'.' + QUOTENAME(name) + N' REBUILD;'
                   + N'ALTER INDEX ALL ON ' + QUOTENAME(SCHEMA_NAME(schema_id)) + N'.' + QUOTENAME(name) + N' REBUILD;' FROM sys.tables;
EXEC (@sql);
CHECKPOINT;
WAITFOR DELAY '00:00:02';
DBCC SHRINKFILE (TGAME_Data, 1) WITH NO_INFOMSGS;
CHECKPOINT;
DBCC SHRINKFILE (TGAME_Log, 1) WITH NO_INFOMSGS;
CHECKPOINT;
DBCC SHRINKFILE (TGAME_Log, 1) WITH NO_INFOMSGS;
CHECKPOINT;
GO
-- SQL Server frees some pages in the background, a moment after the commands above: wait, wipe, then wipe again.
WAITFOR DELAY '00:00:05';
EXEC sp_clean_db_free_space @dbname = N'TGlobal_gsp';
EXEC sp_clean_db_free_space @dbname = N'TGame_gsp';
CHECKPOINT;
WAITFOR DELAY '00:00:05';
EXEC sp_clean_db_free_space @dbname = N'TGlobal_gsp';
EXEC sp_clean_db_free_space @dbname = N'TGame_gsp';
CHECKPOINT;
GO
DBCC CHECKDB ([TGlobal_gsp]) WITH NO_INFOMSGS;
DBCC CHECKDB ([TGame_gsp]) WITH NO_INFOMSGS;
GO
