BEGIN TRANSACTION;
CREATE INDEX [IX_Documents_Time_StreamId_Version] ON [Documents] ([Time], [StreamId], [Version]);

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261231080029_V7.3_ChronologicalIndex', N'10.0.11');

COMMIT;
GO

