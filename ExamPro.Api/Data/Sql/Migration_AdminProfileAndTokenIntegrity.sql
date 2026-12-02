BEGIN TRANSACTION;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261201183420_AdminProfileAndTokenIntegrity'
)
BEGIN

    IF COL_LENGTH(N'dbo.Admins', N'Email') IS NULL
        ALTER TABLE [Admins] ADD [Email] nvarchar(200) NOT NULL CONSTRAINT [DF_Admins_Email] DEFAULT N'';
    IF COL_LENGTH(N'dbo.Admins', N'FullName') IS NULL
        ALTER TABLE [Admins] ADD [FullName] nvarchar(200) NOT NULL CONSTRAINT [DF_Admins_FullName] DEFAULT N'';
    IF COL_LENGTH(N'dbo.Admins', N'PasswordSalt') IS NULL
        ALTER TABLE [Admins] ADD [PasswordSalt] nvarchar(256) NULL;
    IF COL_LENGTH(N'dbo.Admins', N'Role') IS NULL
        ALTER TABLE [Admins] ADD [Role] nvarchar(50) NOT NULL CONSTRAINT [DF_Admins_Role] DEFAULT N'Administrator';
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261201183420_AdminProfileAndTokenIntegrity'
)
BEGIN
    UPDATE [Admins] SET [FullName] = [Username] WHERE [FullName] = N'';
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261201183420_AdminProfileAndTokenIntegrity'
)
BEGIN

    DELETE t FROM [AdminTokens] t WHERE NOT EXISTS (SELECT 1 FROM [Admins] a WHERE a.[Id] = t.[AdminId]);
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AdminTokens_AdminId' AND object_id = OBJECT_ID(N'dbo.AdminTokens'))
        CREATE INDEX [IX_AdminTokens_AdminId] ON [AdminTokens] ([AdminId]);
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AdminTokens_ExpiresAtUtc' AND object_id = OBJECT_ID(N'dbo.AdminTokens'))
        CREATE INDEX [IX_AdminTokens_ExpiresAtUtc] ON [AdminTokens] ([ExpiresAtUtc]);
    IF OBJECT_ID(N'dbo.FK_AdminTokens_Admins_AdminId', N'F') IS NULL
        ALTER TABLE [AdminTokens] ADD CONSTRAINT [FK_AdminTokens_Admins_AdminId]
            FOREIGN KEY ([AdminId]) REFERENCES [Admins] ([Id]) ON DELETE CASCADE;
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261201183420_AdminProfileAndTokenIntegrity'
)
BEGIN

    DECLARE @maxRef int = (SELECT MAX(id) FROM (
        SELECT MAX([ExamSessionId]) AS id FROM [ExamSessionQuestions]
        UNION ALL SELECT MAX([ExamSessionId]) FROM [StudentAnswers]
        UNION ALL SELECT MAX([Id]) FROM [ExamSessions]) x);
    -- After a TRUNCATE the next id is the reseed value itself, otherwise reseed + 1, so reseed to
    -- @maxRef + 1: both cases then stay clear of the referenced ids.
    DECLARE @next int = @maxRef + 1;
    IF @maxRef IS NOT NULL AND (IDENT_CURRENT(N'dbo.ExamSessions') < @maxRef
        OR NOT EXISTS (SELECT 1 FROM [ExamSessions]))
        DBCC CHECKIDENT (N'dbo.ExamSessions', RESEED, @next);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261201183420_AdminProfileAndTokenIntegrity'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261201183420_AdminProfileAndTokenIntegrity', N'8.0.11');
END;
GO

COMMIT;
GO

