-- 024_sso_tokens
--
-- Login tokens: TClient.exe <ip> <port> <token> logs in by itself, and enters the map when the token names a character.
-- Only the SHA-256 of a token is kept. Made and revoked by the login server's "sso" command (just sso-token / sso-revoke).
--
-- Idempotent.
USE [TGlobal_gsp];
GO

IF OBJECT_ID('dbo.TSSOTOKEN') IS NULL
BEGIN
    CREATE TABLE dbo.TSSOTOKEN
    (
        dwTokenID   INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_TSSOTOKEN PRIMARY KEY,
        binHash     BINARY(32) NOT NULL CONSTRAINT UQ_TSSOTOKEN_HASH UNIQUE,
        dwUserID    INT NOT NULL,
        bGroupID    TINYINT NULL,           -- world, channel and character to enter; all NULL: login only
        bChannel    TINYINT NULL,
        dwCharID    INT NULL,
        dCreated    DATETIME2(0) NOT NULL CONSTRAINT DF_TSSOTOKEN_CREATED DEFAULT SYSUTCDATETIME(),
        dExpires    DATETIME2(0) NOT NULL,  -- UTC, like the other dates
        dLastUsed   DATETIME2(0) NULL,
        dRevoked    DATETIME2(0) NULL
    );
    CREATE INDEX IX_TSSOTOKEN_USER ON dbo.TSSOTOKEN (dwUserID);
    PRINT 'Created TSSOTOKEN.';
END
GO
