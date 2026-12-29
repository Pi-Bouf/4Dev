-- Set the Lapiris game-DB credential (used by the C++ servers' TGAME_GSP ODBC DSN) to the dev SA login.
-- The password comes from .env via the sqlcmd variable $(SA_PASSWORD): it is NOT hardcoded here (the runner
-- passes -v SA_PASSWORD=...). The address given to the players (TIPADDR) comes from SERVER_IP in .env:
-- see Database/run-migrations.sh.
-- Plain UPDATE, so re-running is harmless.
USE [TGlobal_gsp];
GO

UPDATE dbo.TGROUP
   SET szUserID = 'sa',
       szPasswd = '$(SA_PASSWORD)'
 WHERE bGroupID = 1;   -- Lapiris
GO
