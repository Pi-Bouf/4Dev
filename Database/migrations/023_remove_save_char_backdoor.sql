-- 023_remove_save_char_backdoor
--
-- The original RageZone database has a backdoor in TSaveChar: when a character with one hard-coded name was saved, the game mailed
-- that player the database login and password stored in TGROUP. This removes the block; the rest of the procedure is unchanged.
--
-- Idempotent: does nothing when the block is not there.
USE [TGame_gsp];
GO

SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
GO
DECLARE @d NVARCHAR(MAX) = OBJECT_DEFINITION(OBJECT_ID('dbo.TSaveChar'));
DECLARE @a INT = CHARINDEX('DECLARE @szName VARCHAR(255)', @d);
DECLARE @pw INT = CHARINDEX('SELECT szPasswd FROM TGLOBAL_GSP.DBO.TGROUP', @d);
DECLARE @b INT = CHARINDEX('COMMIT TRAN TSAVECHAR', @d, CHARINDEX('EXEC TEventItemGive', @d, @pw));
DECLARE @c INT = CHARINDEX('CREATE PROCEDURE', @d);

IF @pw = 0
    PRINT 'TSaveChar has no backdoor - skipping.';
ELSE IF @a = 0 OR @a > @pw OR @b <= @pw OR @c = 0 OR @c > @a
    RAISERROR('TSaveChar still reads the database password, but not in the expected form: check it by hand.', 16, 1);
ELSE
BEGIN
    SET @d = STUFF(STUFF(@d, @a, @b - @a, ''), @c, 6, 'ALTER');
    EXEC (@d);
    PRINT 'Backdoor removed from TSaveChar.';
END
GO
