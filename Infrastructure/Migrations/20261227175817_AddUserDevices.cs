using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddUserDevices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Members_ApplicationUserId' AND object_id = OBJECT_ID('[Members]'))
    DROP INDEX [IX_Members_ApplicationUserId] ON [Members];

IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Members_RoomId' AND object_id = OBJECT_ID('[Members]'))
    DROP INDEX [IX_Members_RoomId] ON [Members];

IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Expenses_MemberId' AND object_id = OBJECT_ID('[Expenses]'))
    DROP INDEX [IX_Expenses_MemberId] ON [Expenses];

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Settlements_RoomId_SettlementForDate' AND object_id = OBJECT_ID('[Settlements]'))
    CREATE INDEX [IX_Settlements_RoomId_SettlementForDate] ON [Settlements] ([RoomId], [SettlementForDate]);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Members_ApplicationUserId_IsDeleted' AND object_id = OBJECT_ID('[Members]'))
    CREATE INDEX [IX_Members_ApplicationUserId_IsDeleted] ON [Members] ([ApplicationUserId], [IsDeleted]);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Members_RoomId_IsDeleted' AND object_id = OBJECT_ID('[Members]'))
    CREATE INDEX [IX_Members_RoomId_IsDeleted] ON [Members] ([RoomId], [IsDeleted]);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Expenses_MemberId_Date' AND object_id = OBJECT_ID('[Expenses]'))
    CREATE INDEX [IX_Expenses_MemberId_Date] ON [Expenses] ([MemberId], [Date]);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Expenses_RoomId_IsDeleted_Date' AND object_id = OBJECT_ID('[Expenses]'))
    CREATE INDEX [IX_Expenses_RoomId_IsDeleted_Date] ON [Expenses] ([RoomId], [IsDeleted], [Date]);

IF OBJECT_ID('[RefreshTokens]', 'U') IS NULL
BEGIN
    CREATE TABLE [RefreshTokens] (
        [Id] INT IDENTITY(1,1) NOT NULL CONSTRAINT [PK_RefreshTokens] PRIMARY KEY CLUSTERED,
        [UserId] NVARCHAR(450) NOT NULL,
        [TokenHash] NVARCHAR(128) NOT NULL,
        [DeviceFingerprintHash] NVARCHAR(128) NULL,
        [CreatedAt] DATETIME2 NOT NULL,
        [ExpiresAt] DATETIME2 NOT NULL,
        [RevokedAt] DATETIME2 NULL,
        CONSTRAINT [FK_RefreshTokens_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [AspNetUsers]([Id]) ON DELETE CASCADE
    );
    CREATE UNIQUE INDEX [IX_RefreshTokens_TokenHash] ON [RefreshTokens] ([TokenHash]);
    CREATE INDEX [IX_RefreshTokens_UserId_RevokedAt] ON [RefreshTokens] ([UserId], [RevokedAt]);
END

IF OBJECT_ID('[UserDevices]', 'U') IS NULL
BEGIN
    CREATE TABLE [UserDevices] (
        [Id] INT IDENTITY(1,1) NOT NULL CONSTRAINT [PK_UserDevices] PRIMARY KEY CLUSTERED,
        [UserId] NVARCHAR(450) NOT NULL,
        [DeviceToken] NVARCHAR(512) NOT NULL,
        [Platform] NVARCHAR(32) NOT NULL,
        [CreatedAt] DATETIME2 NOT NULL,
        [LastSeenAt] DATETIME2 NOT NULL,
        CONSTRAINT [FK_UserDevices_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [AspNetUsers]([Id]) ON DELETE CASCADE
    );
    CREATE UNIQUE INDEX [IX_UserDevices_DeviceToken] ON [UserDevices] ([DeviceToken]);
    CREATE INDEX [IX_UserDevices_UserId] ON [UserDevices] ([UserId]);
END
");

            migrationBuilder.Sql(@"
-- Backfill existing single DeviceToken values from AspNetUsers safely (deduplicated per token)
;WITH DeduplicatedTokens AS (
    SELECT
        LTRIM(RTRIM([DeviceToken])) AS [Token],
        MAX([Id]) AS [UserId],
        COALESCE(MAX([UpdatedDate]), DATEADD(MINUTE, 330, GETUTCDATE())) AS [SeenAt]
    FROM [AspNetUsers]
    WHERE [DeviceToken] IS NOT NULL
      AND LTRIM(RTRIM([DeviceToken])) <> ''
      AND ([LockoutEnd] IS NULL OR [LockoutEnd] < GETUTCDATE())
    GROUP BY LTRIM(RTRIM([DeviceToken]))
)
INSERT INTO [UserDevices] ([UserId], [DeviceToken], [Platform], [CreatedAt], [LastSeenAt])
SELECT dt.[UserId], dt.[Token], 'unknown', dt.[SeenAt], dt.[SeenAt]
FROM DeduplicatedTokens dt
WHERE NOT EXISTS (
    SELECT 1 FROM [UserDevices] ud WHERE ud.[DeviceToken] = dt.[Token]
);
");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
IF OBJECT_ID('[UserDevices]', 'U') IS NOT NULL
    DROP TABLE [UserDevices];
");
        }
    }
}
