
 USE VoltDB;
GO

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'Users.RefreshTokens', N'U') IS NULL
    THROW 51901, N'019: Users.RefreshTokens is missing (run the Users baseline first).', 1;
GO


SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF COL_LENGTH(N'Users.RefreshTokens', N'FamilyId') IS NULL
        ALTER TABLE Users.RefreshTokens ADD FamilyId UNIQUEIDENTIFIER NULL;

COMMIT TRANSACTION;
GO


SET XACT_ABORT ON;
BEGIN TRANSACTION;

    UPDATE Users.RefreshTokens
    SET    FamilyId = NEWID()
    WHERE  FamilyId IS NULL;

COMMIT TRANSACTION;
GO

SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF EXISTS (SELECT 1
               FROM   sys.columns
               WHERE  object_id = OBJECT_ID(N'Users.RefreshTokens')
                 AND  name = N'FamilyId'
                 AND  is_nullable = 1)
        ALTER TABLE Users.RefreshTokens ALTER COLUMN FamilyId UNIQUEIDENTIFIER NOT NULL;

    IF NOT EXISTS (SELECT 1
                   FROM   sys.default_constraints
                   WHERE  name = N'DF_RefreshTokens_FamilyId'
                     AND  parent_object_id = OBJECT_ID(N'Users.RefreshTokens'))
        ALTER TABLE Users.RefreshTokens
            ADD CONSTRAINT DF_RefreshTokens_FamilyId DEFAULT (newid()) FOR FamilyId;

COMMIT TRANSACTION;
GO


SET XACT_ABORT ON;
BEGIN TRANSACTION;

    IF NOT EXISTS (SELECT 1 FROM sys.indexes
                   WHERE name = N'IX_RefreshTokens_FamilyId'
                     AND object_id = OBJECT_ID(N'Users.RefreshTokens'))
        CREATE INDEX IX_RefreshTokens_FamilyId ON Users.RefreshTokens (FamilyId);

COMMIT TRANSACTION;
GO

PRINT N'019: refresh tokens carry a FamilyId, so a reused token can revoke its whole chain.';
GO
