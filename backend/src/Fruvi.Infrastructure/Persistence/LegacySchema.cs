using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Fruvi.Infrastructure.Persistence;

/// <summary>
/// CONGELADO. Leva um banco criado antes das migrations até o esquema da migration "Baseline".
/// Roda uma única vez por banco. Mudança nova de esquema vira migration, nunca entra aqui.
/// </summary>
internal static class LegacySchema
{
    public static async Task UpgradeAsync(FruviDbContext db, bool isPg, ILogger? log, CancellationToken ct)
    {
        if (isPg)
        {
            await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS "EmailLogs" ("Id" text NOT NULL PRIMARY KEY, "Kind" text NOT NULL, "RefId" text NOT NULL, "Attempts" integer NOT NULL, "CreatedAtUtc" timestamp with time zone NOT NULL, "SentAtUtc" timestamp with time zone NULL);""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS "PushDevices" ("Id" text NOT NULL PRIMARY KEY, "UserId" text NOT NULL, "Endpoint" text NOT NULL, "P256dh" text NOT NULL, "Auth" text NOT NULL, "Team" boolean NOT NULL, "Promos" boolean NOT NULL, "CreatedAtUtc" timestamp with time zone NOT NULL);""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS "PushLogs" ("Id" text NOT NULL PRIMARY KEY, "Kind" text NOT NULL, "UserId" text NOT NULL, "CreatedAtUtc" timestamp with time zone NOT NULL);""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS "PushKeys" ("Id" integer NOT NULL PRIMARY KEY, "PrivateKey" text NOT NULL);""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS "TeamRequests" ("Id" text NOT NULL PRIMARY KEY, "TokenHash" text NOT NULL, "Status" text NOT NULL, "CreatedAtUtc" timestamp with time zone NOT NULL, "ExpiresAtUtc" timestamp with time zone NOT NULL, "SentAtUtc" timestamp with time zone NULL, "DecidedAtUtc" timestamp with time zone NULL);""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_PushDevices_UserId" ON "PushDevices" ("UserId");""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_PushLogs_UserId" ON "PushLogs" ("UserId");""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Products" ADD COLUMN IF NOT EXISTS "TrackStock" boolean NOT NULL DEFAULT false;""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Products" ADD COLUMN IF NOT EXISTS "StockMilli" integer NOT NULL DEFAULT 0;""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Products" ADD COLUMN IF NOT EXISTS "RefPrice" numeric(10,2) NULL;""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Coupons" ADD COLUMN IF NOT EXISTS "UserId" text NULL;""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Coupons" ADD COLUMN IF NOT EXISTS "ExpiresAtUtc" timestamp with time zone NULL;""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "OrderLineItems" ADD COLUMN IF NOT EXISTS "StockMilli" integer NOT NULL DEFAULT 0;""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "UserProfiles" ADD COLUMN IF NOT EXISTS "Avatar" text NOT NULL DEFAULT '';""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "UserAddresses" ADD COLUMN IF NOT EXISTS "PlaceType" text NOT NULL DEFAULT '';""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "UserAddresses" ADD COLUMN IF NOT EXISTS "DropOff" text NOT NULL DEFAULT '';""", ct);
            await db.Database.ExecuteSqlRawAsync("""UPDATE "UserAddresses" SET "DropOff" = 'maos' WHERE "DropOff" = 'portaria';""", ct); // entrega é sempre em mãos
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "UserProfiles" ADD COLUMN IF NOT EXISTS "Role" text NOT NULL DEFAULT 'customer';""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "UserProfiles" ADD COLUMN IF NOT EXISTS "PasswordHash" text NOT NULL DEFAULT '';""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "UserProfiles" ADD COLUMN IF NOT EXISTS "AuthProvider" text NOT NULL DEFAULT 'local';""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "UserProfiles" ADD COLUMN IF NOT EXISTS "GoogleSub" text NULL;""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "UserProfiles" ADD COLUMN IF NOT EXISTS "AvatarUrl" text NULL;""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "UserProfiles" ADD COLUMN IF NOT EXISTS "LastLoginAtUtc" timestamp with time zone NULL;""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "UserProfiles" ADD COLUMN IF NOT EXISTS "FailedLoginCount" integer NOT NULL DEFAULT 0;""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "UserProfiles" ADD COLUMN IF NOT EXISTS "LockedUntilUtc" timestamp with time zone NULL;""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "UserProfiles" ADD COLUMN IF NOT EXISTS "TokenVersion" integer NOT NULL DEFAULT 0;""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "AppConfigSettings" ADD COLUMN IF NOT EXISTS "GoogleClientId" text NULL;""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Campaigns" ADD COLUMN IF NOT EXISTS "DiscountPct" numeric NOT NULL DEFAULT 0;""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Campaigns" ADD COLUMN IF NOT EXISTS "ProductIdsCsv" text NOT NULL DEFAULT '';""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Campaigns" ADD COLUMN IF NOT EXISTS "FirstOrderOnly" boolean NOT NULL DEFAULT false;""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN IF NOT EXISTS "TimeConfirmed" boolean NOT NULL DEFAULT false;""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Coupons" ADD COLUMN IF NOT EXISTS "FirstOrderOnly" boolean NOT NULL DEFAULT false;""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Conversations" ADD COLUMN IF NOT EXISTS "UserId" text NOT NULL DEFAULT '';""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN IF NOT EXISTS "DeliveryDate" text NOT NULL DEFAULT '';""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN IF NOT EXISTS "DeliverySlotId" text NOT NULL DEFAULT '';""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN IF NOT EXISTS "DeliveryZoneId" text NOT NULL DEFAULT '';""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "AppConfigSettings" ADD COLUMN IF NOT EXISTS "HubLat" double precision NOT NULL DEFAULT -23.1857;""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "AppConfigSettings" ADD COLUMN IF NOT EXISTS "HubLng" double precision NOT NULL DEFAULT -46.8978;""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "AppConfigSettings" ADD COLUMN IF NOT EXISTS "EtaRange" text NOT NULL DEFAULT '25–35 min';""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "AppConfigSettings" ADD COLUMN IF NOT EXISTS "CouponBannerText" text NOT NULL DEFAULT '';""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "AppConfigSettings" ADD COLUMN IF NOT EXISTS "SectionsJson" text NOT NULL DEFAULT '';""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "AppConfigSettings" ADD COLUMN IF NOT EXISTS "QuizJson" text NOT NULL DEFAULT '';""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS "DeliveryZones" ("Id" text NOT NULL PRIMARY KEY, "Name" text NOT NULL, "DistanceKm" numeric(6,2) NOT NULL, "Tier" text NOT NULL, "Active" boolean NOT NULL, "SortOrder" integer NOT NULL);""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS "DeliverySlots" ("Id" text NOT NULL PRIMARY KEY, "Label" text NOT NULL, "Name" text NOT NULL, "StartHour" integer NOT NULL, "Capacity" integer NOT NULL, "CutoffMinutes" integer NOT NULL, "Active" boolean NOT NULL, "SortOrder" integer NOT NULL);""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_Orders_DeliveryDate_DeliverySlotId" ON "Orders" ("DeliveryDate", "DeliverySlotId");""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN IF NOT EXISTS "AllowEarlyDelivery" boolean NOT NULL DEFAULT false;""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN IF NOT EXISTS "NeighborOk" boolean NOT NULL DEFAULT false;""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN IF NOT EXISTS "ReceivedBy" text NOT NULL DEFAULT '';""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN IF NOT EXISTS "ReceivedWhere" text NOT NULL DEFAULT '';""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN IF NOT EXISTS "RequestKey" text NOT NULL DEFAULT '';""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE UNIQUE INDEX IF NOT EXISTS "IX_Orders_UserId_RequestKey" ON "Orders" ("UserId", "RequestKey") WHERE "RequestKey" <> '';""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN IF NOT EXISTS "ReservationStatus" text NOT NULL DEFAULT '';""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN IF NOT EXISTS "ReleasedAtUtc" timestamp with time zone NULL;""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN IF NOT EXISTS "ArchivedAtUtc" timestamp with time zone NULL;""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS "OrderHistories" ("Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, "OrderId" text NOT NULL, "AtUtc" timestamp with time zone NOT NULL, "Actor" text NOT NULL, "Action" text NOT NULL, "Detail" text NOT NULL, "Reason" text NOT NULL);""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS "FinancialIssues" ("Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, "OrderId" text NOT NULL, "Kind" text NOT NULL, "Amount" numeric(10,2) NOT NULL, "ProviderPaymentId" text NOT NULL, "Note" text NOT NULL, "Status" text NOT NULL, "CreatedAtUtc" timestamp with time zone NOT NULL, "CreatedBy" text NOT NULL, "ResolvedAtUtc" timestamp with time zone NULL, "ResolvedBy" text NOT NULL, "Resolution" text NOT NULL);""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_OrderHistories_OrderId" ON "OrderHistories" ("OrderId");""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE UNIQUE INDEX IF NOT EXISTS "IX_FinancialIssues_OrderId_Kind_ProviderPaymentId" ON "FinancialIssues" ("OrderId","Kind","ProviderPaymentId");""", ct);
            await db.Database.ExecuteSqlRawAsync("""UPDATE "Orders" SET "ReleasedAtUtc" = COALESCE("RejectedAtUtc", "CreatedAtUtc") WHERE "ReleasedAtUtc" IS NULL AND ("Stage" = -3 OR "PaymentStatus" = 'expired');""", ct);
            await db.Database.ExecuteSqlRawAsync("""UPDATE "Orders" SET "ReservationStatus" = CASE WHEN "PaymentStatus" = 'expired' THEN 'expired' WHEN "Stage" = -3 THEN 'cancelled' WHEN "PaymentStatus" = 'pending' THEN 'pending_payment' WHEN "PaymentStatus" = 'paid' OR "Stage" >= -1 THEN 'confirmed' ELSE 'reserved' END WHERE "ReservationStatus" = '';""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN IF NOT EXISTS "AcceptedAtUtc" timestamp with time zone NULL;""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN IF NOT EXISTS "RejectedAtUtc" timestamp with time zone NULL;""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN IF NOT EXISTS "RejectReason" text NOT NULL DEFAULT '';""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN IF NOT EXISTS "SeparatedAtUtc" timestamp with time zone NULL;""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN IF NOT EXISTS "OutForDeliveryAtUtc" timestamp with time zone NULL;""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN IF NOT EXISTS "EarlyDispatch" boolean NOT NULL DEFAULT false;""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN IF NOT EXISTS "DeliveryTiming" text NOT NULL DEFAULT '';""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN IF NOT EXISTS "DeliveryDiffDays" integer NOT NULL DEFAULT 0;""", ct);
            // High-speed B-Tree indexes (idempotent upgrade for existing PostgreSQL volumes)
            await db.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_UserProfiles_Email" ON "UserProfiles" ("Email");""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_UserProfiles_GoogleSub" ON "UserProfiles" ("GoogleSub");""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_Orders_CreatedAtUtc" ON "Orders" ("CreatedAtUtc");""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_Orders_UserId" ON "Orders" ("UserId");""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_UserAddresses_UserId" ON "UserAddresses" ("UserId");""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_UserPaymentMethods_UserId" ON "UserPaymentMethods" ("UserId");""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_ChatMessages_ConversationId" ON "ChatMessages" ("ConversationId");""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS "ShopEvents" ("Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, "SessionId" text NOT NULL, "UserId" text NOT NULL, "EventType" text NOT NULL, "ProductId" text NULL, "SourceProductId" text NULL, "Surface" text NULL, "Position" integer NULL, "AlgorithmId" text NULL, "AlgorithmVersion" text NULL, "Variant" text NULL, "Query" text NULL, "ResultCount" integer NULL, "Value" numeric(10,2) NULL, "Quantity" integer NULL, "OccurredAtUtc" timestamp with time zone NOT NULL, "ReceivedAtUtc" timestamp with time zone NOT NULL);""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_ShopEvents_OccurredAtUtc" ON "ShopEvents" ("OccurredAtUtc");""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_ShopEvents_EventType_OccurredAtUtc" ON "ShopEvents" ("EventType","OccurredAtUtc");""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_ShopEvents_SessionId" ON "ShopEvents" ("SessionId");""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS "BridgeSyncStates" ("ProductId" text NOT NULL PRIMARY KEY, "OfferVersion" bigint NOT NULL, "SalesVersion" bigint NOT NULL, "Status" text NOT NULL, "Detail" text NOT NULL, "LastAttemptUtc" timestamp with time zone NOT NULL, "LastOkUtc" timestamp with time zone NULL);""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS "AgentProposals" ("Id" text NOT NULL PRIMARY KEY, "ProductId" text NOT NULL, "Source" text NOT NULL, "CurrentPriceCents" bigint NOT NULL, "ProposedPriceCents" bigint NOT NULL, "CostCents" bigint NOT NULL, "Note" text NOT NULL, "Status" text NOT NULL, "Detail" text NOT NULL, "CreatedAtUtc" timestamp with time zone NOT NULL, "ExpiresAtUtc" timestamp with time zone NOT NULL, "CreatedBy" text NOT NULL, "DecidedBy" text NOT NULL, "DecidedAtUtc" timestamp with time zone NULL);""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_AgentProposals_CreatedAtUtc" ON "AgentProposals" ("CreatedAtUtc");""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS "BridgeAudit" ("Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, "AtUtc" timestamp with time zone NOT NULL, "Actor" text NOT NULL, "Event" text NOT NULL, "ProductId" text NOT NULL, "Detail" text NOT NULL);""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN IF NOT EXISTS "PaymentMethod" text NOT NULL DEFAULT 'none';""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN IF NOT EXISTS "PaymentStatus" text NOT NULL DEFAULT 'none';""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN IF NOT EXISTS "PaidAtUtc" timestamp with time zone NULL;""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN IF NOT EXISTS "PaymentExpiresAtUtc" timestamp with time zone NULL;""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN IF NOT EXISTS "PaymentProviderId" text NOT NULL DEFAULT '';""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN IF NOT EXISTS "PixCopyPaste" text NOT NULL DEFAULT '';""", ct);
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN IF NOT EXISTS "CheckoutUrl" text NOT NULL DEFAULT '';""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS "PaymentLogs" ("Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, "OrderId" text NOT NULL, "Provider" text NOT NULL, "ProviderPaymentId" text NOT NULL, "Event" text NOT NULL, "Amount" numeric NOT NULL, "Note" text NOT NULL, "AtUtc" timestamp with time zone NOT NULL);""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_PaymentLogs_OrderId" ON "PaymentLogs" ("OrderId");""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS "PasswordResetTokens" ("Id" text NOT NULL PRIMARY KEY, "UserId" text NOT NULL, "TokenHash" text NOT NULL, "CreatedAtUtc" timestamp with time zone NOT NULL, "ExpiresAtUtc" timestamp with time zone NOT NULL, "UsedAtUtc" timestamp with time zone NULL);""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE UNIQUE INDEX IF NOT EXISTS "IX_PasswordResetTokens_TokenHash" ON "PasswordResetTokens" ("TokenHash");""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_PasswordResetTokens_UserId" ON "PasswordResetTokens" ("UserId");""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_BridgeAudit_AtUtc" ON "BridgeAudit" ("AtUtc");""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS "BridgeControls" ("Id" integer NOT NULL PRIMARY KEY, "Paused" boolean NOT NULL, "Reason" text NOT NULL, "ChangedBy" text NOT NULL, "ChangedAtUtc" timestamp with time zone NOT NULL);""", ct);
        }
        else
        {
            await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS "EmailLogs" ("Id" TEXT NOT NULL PRIMARY KEY, "Kind" TEXT NOT NULL, "RefId" TEXT NOT NULL, "Attempts" INTEGER NOT NULL, "CreatedAtUtc" TEXT NOT NULL, "SentAtUtc" TEXT NULL);""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS "PushDevices" ("Id" TEXT NOT NULL PRIMARY KEY, "UserId" TEXT NOT NULL, "Endpoint" TEXT NOT NULL, "P256dh" TEXT NOT NULL, "Auth" TEXT NOT NULL, "Team" INTEGER NOT NULL, "Promos" INTEGER NOT NULL, "CreatedAtUtc" TEXT NOT NULL);""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS "PushLogs" ("Id" TEXT NOT NULL PRIMARY KEY, "Kind" TEXT NOT NULL, "UserId" TEXT NOT NULL, "CreatedAtUtc" TEXT NOT NULL);""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS "PushKeys" ("Id" INTEGER NOT NULL PRIMARY KEY, "PrivateKey" TEXT NOT NULL);""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS "TeamRequests" ("Id" TEXT NOT NULL PRIMARY KEY, "TokenHash" TEXT NOT NULL, "Status" TEXT NOT NULL, "CreatedAtUtc" TEXT NOT NULL, "ExpiresAtUtc" TEXT NOT NULL, "SentAtUtc" TEXT NULL, "DecidedAtUtc" TEXT NULL);""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_PushDevices_UserId" ON "PushDevices" ("UserId");""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_PushLogs_UserId" ON "PushLogs" ("UserId");""", ct);
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Products" ADD COLUMN "TrackStock" INTEGER NOT NULL DEFAULT 0;""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Products" ADD COLUMN "StockMilli" INTEGER NOT NULL DEFAULT 0;""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Products" ADD COLUMN "RefPrice" TEXT NULL;""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Coupons" ADD COLUMN "UserId" TEXT NULL;""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Coupons" ADD COLUMN "ExpiresAtUtc" TEXT NULL;""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "OrderLineItems" ADD COLUMN "StockMilli" INTEGER NOT NULL DEFAULT 0;""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "UserProfiles" ADD COLUMN "Avatar" TEXT NOT NULL DEFAULT '';""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "UserAddresses" ADD COLUMN "PlaceType" TEXT NOT NULL DEFAULT '';""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "UserAddresses" ADD COLUMN "DropOff" TEXT NOT NULL DEFAULT '';""", ct); } catch { /* already exists */ }
            await db.Database.ExecuteSqlRawAsync("""UPDATE "UserAddresses" SET "DropOff" = 'maos' WHERE "DropOff" = 'portaria';""", ct); // entrega é sempre em mãos
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "UserProfiles" ADD COLUMN "Role" TEXT NOT NULL DEFAULT 'customer';""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "UserProfiles" ADD COLUMN "PasswordHash" TEXT NOT NULL DEFAULT '';""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "UserProfiles" ADD COLUMN "AuthProvider" TEXT NOT NULL DEFAULT 'local';""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "UserProfiles" ADD COLUMN "GoogleSub" TEXT NULL;""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "UserProfiles" ADD COLUMN "AvatarUrl" TEXT NULL;""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "UserProfiles" ADD COLUMN "LastLoginAtUtc" TEXT NULL;""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "UserProfiles" ADD COLUMN "FailedLoginCount" INTEGER NOT NULL DEFAULT 0;""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "UserProfiles" ADD COLUMN "LockedUntilUtc" TEXT NULL;""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "UserProfiles" ADD COLUMN "TokenVersion" INTEGER NOT NULL DEFAULT 0;""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "AppConfigSettings" ADD COLUMN "GoogleClientId" TEXT NULL;""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Campaigns" ADD COLUMN "DiscountPct" REAL NOT NULL DEFAULT 0;""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Campaigns" ADD COLUMN "ProductIdsCsv" TEXT NOT NULL DEFAULT '';""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Campaigns" ADD COLUMN "FirstOrderOnly" INTEGER NOT NULL DEFAULT 0;""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN "TimeConfirmed" INTEGER NOT NULL DEFAULT 0;""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Coupons" ADD COLUMN "FirstOrderOnly" INTEGER NOT NULL DEFAULT 0;""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Conversations" ADD COLUMN "UserId" TEXT NOT NULL DEFAULT '';""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN "DeliveryDate" TEXT NOT NULL DEFAULT '';""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN "DeliverySlotId" TEXT NOT NULL DEFAULT '';""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN "DeliveryZoneId" TEXT NOT NULL DEFAULT '';""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "AppConfigSettings" ADD COLUMN "HubLat" REAL NOT NULL DEFAULT -23.1857;""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "AppConfigSettings" ADD COLUMN "HubLng" REAL NOT NULL DEFAULT -46.8978;""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "AppConfigSettings" ADD COLUMN "EtaRange" TEXT NOT NULL DEFAULT '25–35 min';""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "AppConfigSettings" ADD COLUMN "CouponBannerText" TEXT NOT NULL DEFAULT '';""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "AppConfigSettings" ADD COLUMN "SectionsJson" TEXT NOT NULL DEFAULT '';""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "AppConfigSettings" ADD COLUMN "QuizJson" TEXT NOT NULL DEFAULT '';""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN "AllowEarlyDelivery" INTEGER NOT NULL DEFAULT 0;""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN "NeighborOk" INTEGER NOT NULL DEFAULT 0;""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN "ReceivedBy" TEXT NOT NULL DEFAULT '';""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN "ReceivedWhere" TEXT NOT NULL DEFAULT '';""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN "RequestKey" TEXT NOT NULL DEFAULT '';""", ct); } catch { /* already exists */ }
            await db.Database.ExecuteSqlRawAsync("""CREATE UNIQUE INDEX IF NOT EXISTS "IX_Orders_UserId_RequestKey" ON "Orders" ("UserId", "RequestKey") WHERE "RequestKey" <> '';""", ct);
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN "ReservationStatus" TEXT NOT NULL DEFAULT '';""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN "ReleasedAtUtc" TEXT NULL;""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN "ArchivedAtUtc" TEXT NULL;""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS "OrderHistories" ("Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "OrderId" TEXT NOT NULL, "AtUtc" TEXT NOT NULL, "Actor" TEXT NOT NULL, "Action" TEXT NOT NULL, "Detail" TEXT NOT NULL, "Reason" TEXT NOT NULL);""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS "FinancialIssues" ("Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "OrderId" TEXT NOT NULL, "Kind" TEXT NOT NULL, "Amount" TEXT NOT NULL, "ProviderPaymentId" TEXT NOT NULL, "Note" TEXT NOT NULL, "Status" TEXT NOT NULL, "CreatedAtUtc" TEXT NOT NULL, "CreatedBy" TEXT NOT NULL, "ResolvedAtUtc" TEXT NULL, "ResolvedBy" TEXT NOT NULL, "Resolution" TEXT NOT NULL);""", ct); } catch { /* already exists */ }
            await db.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_OrderHistories_OrderId" ON "OrderHistories" ("OrderId");""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE UNIQUE INDEX IF NOT EXISTS "IX_FinancialIssues_OrderId_Kind_ProviderPaymentId" ON "FinancialIssues" ("OrderId","Kind","ProviderPaymentId");""", ct);
            await db.Database.ExecuteSqlRawAsync("""UPDATE "Orders" SET "ReleasedAtUtc" = COALESCE("RejectedAtUtc", "CreatedAtUtc") WHERE "ReleasedAtUtc" IS NULL AND ("Stage" = -3 OR "PaymentStatus" = 'expired');""", ct);
            await db.Database.ExecuteSqlRawAsync("""UPDATE "Orders" SET "ReservationStatus" = CASE WHEN "PaymentStatus" = 'expired' THEN 'expired' WHEN "Stage" = -3 THEN 'cancelled' WHEN "PaymentStatus" = 'pending' THEN 'pending_payment' WHEN "PaymentStatus" = 'paid' OR "Stage" >= -1 THEN 'confirmed' ELSE 'reserved' END WHERE "ReservationStatus" = '';""", ct);
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN "AcceptedAtUtc" TEXT NULL;""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN "RejectedAtUtc" TEXT NULL;""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN "RejectReason" TEXT NOT NULL DEFAULT '';""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN "SeparatedAtUtc" TEXT NULL;""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN "OutForDeliveryAtUtc" TEXT NULL;""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN "EarlyDispatch" INTEGER NOT NULL DEFAULT 0;""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN "DeliveryTiming" TEXT NOT NULL DEFAULT '';""", ct); } catch { /* already exists */ }
            try { await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Orders" ADD COLUMN "DeliveryDiffDays" INTEGER NOT NULL DEFAULT 0;""", ct); } catch { /* already exists */ }
            await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS "DeliveryZones" ("Id" TEXT NOT NULL PRIMARY KEY, "Name" TEXT NOT NULL, "DistanceKm" TEXT NOT NULL, "Tier" TEXT NOT NULL, "Active" INTEGER NOT NULL, "SortOrder" INTEGER NOT NULL);""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS "DeliverySlots" ("Id" TEXT NOT NULL PRIMARY KEY, "Label" TEXT NOT NULL, "Name" TEXT NOT NULL, "StartHour" INTEGER NOT NULL, "Capacity" INTEGER NOT NULL, "CutoffMinutes" INTEGER NOT NULL, "Active" INTEGER NOT NULL, "SortOrder" INTEGER NOT NULL);""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_Orders_DeliveryDate_DeliverySlotId" ON "Orders" ("DeliveryDate", "DeliverySlotId");""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS "ShopEvents" ("Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "SessionId" TEXT NOT NULL, "UserId" TEXT NOT NULL, "EventType" TEXT NOT NULL, "ProductId" TEXT NULL, "SourceProductId" TEXT NULL, "Surface" TEXT NULL, "Position" INTEGER NULL, "AlgorithmId" TEXT NULL, "AlgorithmVersion" TEXT NULL, "Variant" TEXT NULL, "Query" TEXT NULL, "ResultCount" INTEGER NULL, "Value" TEXT NULL, "Quantity" INTEGER NULL, "OccurredAtUtc" TEXT NOT NULL, "ReceivedAtUtc" TEXT NOT NULL);""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_ShopEvents_OccurredAtUtc" ON "ShopEvents" ("OccurredAtUtc");""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_ShopEvents_EventType_OccurredAtUtc" ON "ShopEvents" ("EventType","OccurredAtUtc");""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_ShopEvents_SessionId" ON "ShopEvents" ("SessionId");""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS "BridgeSyncStates" ("ProductId" TEXT NOT NULL PRIMARY KEY, "OfferVersion" INTEGER NOT NULL, "SalesVersion" INTEGER NOT NULL, "Status" TEXT NOT NULL, "Detail" TEXT NOT NULL, "LastAttemptUtc" TEXT NOT NULL, "LastOkUtc" TEXT NULL);""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS "AgentProposals" ("Id" TEXT NOT NULL PRIMARY KEY, "ProductId" TEXT NOT NULL, "Source" TEXT NOT NULL, "CurrentPriceCents" INTEGER NOT NULL, "ProposedPriceCents" INTEGER NOT NULL, "CostCents" INTEGER NOT NULL, "Note" TEXT NOT NULL, "Status" TEXT NOT NULL, "Detail" TEXT NOT NULL, "CreatedAtUtc" TEXT NOT NULL, "ExpiresAtUtc" TEXT NOT NULL, "CreatedBy" TEXT NOT NULL, "DecidedBy" TEXT NOT NULL, "DecidedAtUtc" TEXT NULL);""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_AgentProposals_CreatedAtUtc" ON "AgentProposals" ("CreatedAtUtc");""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS "BridgeAudit" ("Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "AtUtc" TEXT NOT NULL, "Actor" TEXT NOT NULL, "Event" TEXT NOT NULL, "ProductId" TEXT NOT NULL, "Detail" TEXT NOT NULL);""", ct);
            foreach (var col in new[] { "PaymentMethod TEXT NOT NULL DEFAULT 'none'", "PaymentStatus TEXT NOT NULL DEFAULT 'none'", "PaidAtUtc TEXT NULL", "PaymentExpiresAtUtc TEXT NULL", "PaymentProviderId TEXT NOT NULL DEFAULT ''", "PixCopyPaste TEXT NOT NULL DEFAULT ''", "CheckoutUrl TEXT NOT NULL DEFAULT ''" })
            {
                try { await db.Database.ExecuteSqlRawAsync($"ALTER TABLE Orders ADD COLUMN {col};", ct); } catch { /* already exists */ }
            }
            await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS "PaymentLogs" ("Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "OrderId" TEXT NOT NULL, "Provider" TEXT NOT NULL, "ProviderPaymentId" TEXT NOT NULL, "Event" TEXT NOT NULL, "Amount" TEXT NOT NULL, "Note" TEXT NOT NULL, "AtUtc" TEXT NOT NULL);""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_PaymentLogs_OrderId" ON "PaymentLogs" ("OrderId");""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS "PasswordResetTokens" ("Id" TEXT NOT NULL PRIMARY KEY, "UserId" TEXT NOT NULL, "TokenHash" TEXT NOT NULL, "CreatedAtUtc" TEXT NOT NULL, "ExpiresAtUtc" TEXT NOT NULL, "UsedAtUtc" TEXT NULL);""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE UNIQUE INDEX IF NOT EXISTS "IX_PasswordResetTokens_TokenHash" ON "PasswordResetTokens" ("TokenHash");""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_PasswordResetTokens_UserId" ON "PasswordResetTokens" ("UserId");""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_BridgeAudit_AtUtc" ON "BridgeAudit" ("AtUtc");""", ct);
            await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS "BridgeControls" ("Id" INTEGER NOT NULL PRIMARY KEY, "Paused" INTEGER NOT NULL, "Reason" TEXT NOT NULL, "ChangedBy" TEXT NOT NULL, "ChangedAtUtc" TEXT NOT NULL);""", ct);
        }

        // E-mail único (sem diferenciar maiúsculas). Se já houver duplicados no banco, só avisa.
        try
        {
            await db.Database.ExecuteSqlRawAsync("""CREATE UNIQUE INDEX IF NOT EXISTS "UX_UserProfiles_EmailLower" ON "UserProfiles" (lower("Email"));""", ct);
        }
        catch (Exception ex)
        {
            log?.LogWarning(ex, "Não foi possível criar índice único de e-mail (há contas duplicadas?).");
        }
    }
}
