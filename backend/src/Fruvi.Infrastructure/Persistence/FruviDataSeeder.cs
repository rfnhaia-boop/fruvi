using System.Data;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Fruvi.Infrastructure.Persistence;

/// <summary>
/// IsDevelopment: cria contas/dados de demonstração (Camila, cartões fictícios, senha fruvi123).
/// Em produção cria só o admin, com a senha de SEED_ADMIN_PASSWORD (ou uma aleatória, mostrada uma vez no log).
/// </summary>
public sealed record FruviSeedOptions(bool IsDevelopment, string? AdminEmail = null, string? AdminPassword = null);

public static class FruviDataSeeder
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private sealed class SeedProductDto
    {
        public string Id { get; set; } = string.Empty;
        public string Cat { get; set; } = "frutas";
        public string Name { get; set; } = string.Empty;
        public string ImgKey { get; set; } = string.Empty;
        public string Unit { get; set; } = "1 kg";
        public string Sale { get; set; } = "kg";
        public decimal Cost { get; set; }
        public decimal MarkupPct { get; set; } = 70m;
        public decimal? BoxCost { get; set; }
        public string Supplier { get; set; } = string.Empty;
        public decimal Price { get; set; }
        public string Badge { get; set; } = string.Empty;
        public string Note { get; set; } = string.Empty;
        public bool Active { get; set; } = true;
        public int Stock { get; set; }
        public string Description { get; set; } = string.Empty;
    }

    private static readonly HashSet<string> SeasonalPeakIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "morango-organico", "manga-palmer", "uva-thompson", "abacaxi-perola",
        "limao", "banana-prata", "tomate-cereja", "kiwi-verde", "melao-rei"
    };

    public const string DevDemoPassword = "fruvi123";

    public static async Task SeedAsync(FruviDbContext db, FruviSeedOptions opts, ILogger? log = null, CancellationToken ct = default)
    {
        await db.Database.EnsureCreatedAsync(ct);

        // Safe schema upgrade for existing PostgreSQL / SQLite volumes (adds Auth columns without wiping data)
        var isPg = db.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true;
        var hadFirstOrderOnly = await ColumnExistsAsync(db, "Coupons", "FirstOrderOnly", isPg, ct);
        var hadPromoFirstOnly = await ColumnExistsAsync(db, "Campaigns", "FirstOrderOnly", isPg, ct);
        var hadAllowEarly = await ColumnExistsAsync(db, "Orders", "AllowEarlyDelivery", isPg, ct);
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

        // Upgrade: coluna nova => o cupom de boas-vindas passa a valer só na 1ª compra.
        if (!hadFirstOrderOnly && await db.Coupons.AnyAsync(ct))
        {
            var welcome = await db.Coupons.FirstOrDefaultAsync(c => c.Code == "BEMVINDO15", ct);
            if (welcome is not null) welcome.FirstOrderOnly = true;
        }

        // Upgrade: coluna nova => a promocao "PRIMEIRA COMPRA" passa a valer so na 1a compra.
        if (!hadPromoFirstOnly)
        {
            var firstBuy = await db.Campaigns.FirstOrDefaultAsync(c => c.Id == "camp-1", ct);
            if (firstBuy is not null) firstBuy.FirstOrderOnly = true;
        }

        if (!await db.AppConfigSettings.AnyAsync(ct))
        {
            db.AppConfigSettings.Add(new AppConfigSetting
            {
                Id = 1,
                MinOrderForFreeShipping = 150m,
                StandardDeliveryFee = 15m,
                AutoDiscountPct = 0m,
                GlobalMarkupPct = 70m,
                Greeting = "Bom dia",
                ActiveAddress = "R. Lauro Nalini, 76",
                GeoHubName = "Hub Fruvi · Jundiaí",
                GeoRadiusKm = 12
            });
        }

        // Áreas e janelas de entrega: só semeia quando a tabela está vazia (depois o Desk manda).
        if (!await db.DeliveryZones.AnyAsync(ct))
        {
            db.DeliveryZones.AddRange(
                new DeliveryZone { Id = "c1", Name = "R. Lauro Nalini, 76 · Casa", DistanceKm = 2.4m, Tier = "Raio Verde", SortOrder = 1 },
                new DeliveryZone { Id = "c2", Name = "Cond. Reserva do Parque", DistanceKm = 3.8m, Tier = "Portaria Express", SortOrder = 2 },
                new DeliveryZone { Id = "c3", Name = "Cond. Grand Park Residence", DistanceKm = 5.1m, Tier = "Portaria Express", SortOrder = 3 },
                new DeliveryZone { Id = "c4", Name = "Jardim Samambaia · Casas", DistanceKm = 7.4m, Tier = "Entrega Gelada", SortOrder = 4 },
                new DeliveryZone { Id = "c5", Name = "Malota · Condomínios", DistanceKm = 9.2m, Tier = "Entrega Gelada", SortOrder = 5 });
        }
        if (!await db.DeliverySlots.AnyAsync(ct))
        {
            db.DeliverySlots.AddRange(
                new DeliverySlot { Id = "manha", Label = "07h–09h", Name = "Manhã", StartHour = 7, Capacity = 12, CutoffMinutes = 120, SortOrder = 1 },
                new DeliverySlot { Id = "almoco", Label = "11h–13h", Name = "Almoço", StartHour = 11, Capacity = 12, CutoffMinutes = 120, SortOrder = 2 },
                new DeliverySlot { Id = "tarde", Label = "17h–19h", Name = "Fim de tarde", StartHour = 17, Capacity = 12, CutoffMinutes = 120, SortOrder = 3, Active = false });
        }

        // Upgrade único (coluna nova): a janela do fim de tarde deixa de ser oferecida; o Desk liga de volta quando quiser.
        if (!hadAllowEarly)
        {
            var late = await db.DeliverySlots.FirstOrDefaultAsync(sl => sl.Id == "tarde" && sl.Active, ct);
            if (late is not null) late.Active = false;
        }

        if (!await db.AlgorithmWeights.AnyAsync(ct))
        {
            db.AlgorithmWeights.Add(new AlgorithmWeightConfig { Id = 1 });
        }

        if (!await db.Products.AnyAsync(ct))
        {
            var products = LoadProductsFromEmbeddedResource();
            db.Products.AddRange(products);
        }

        // Brócolis e couve-flor são verduras (categoria "folhas"), não legumes: corrige bancos já populados.
        foreach (var verdura in await db.Products.Where(p => (p.Id == "brocolis-ninja" || p.Id == "couve-flor") && p.Category == "legumes").ToListAsync(ct))
            verdura.Category = "folhas";

        if (!await db.Coupons.AnyAsync(ct))
        {
            db.Coupons.AddRange(
                new Coupon
                {
                    Code = "FRUVI10",
                    Label = "R$ 10 OFF",
                    Type = "fixed",
                    Value = 10m,
                    MinOrder = 60m,
                    Description = "Desconto direto no pedido",
                    Conditions = "Pedidos acima de R$ 60 · Frutas, legumes e folhas",
                    Expires = "Até domingo",
                    Active = true
                },
                new Coupon
                {
                    Code = "BEMVINDO15",
                    Label = "15% OFF",
                    Type = "pct",
                    Value = 0.15m,
                    MinOrder = 50m,
                    Description = "Boas-vindas Fruvi",
                    Conditions = "Primeira compra no app acima de R$ 50",
                    Expires = "1º pedido",
                    Active = true,
                    FirstOrderOnly = true
                },
                new Coupon
                {
                    Code = "FRETEZERO",
                    Label = "Frete Grátis",
                    Type = "shipping",
                    Value = 0m,
                    MinOrder = 0m,
                    Description = "Entrega refrigerada grátis",
                    Conditions = "Válido para entrega matinal das 08h às 13h",
                    Expires = "Sem mínimo",
                    Active = true
                }
            );
        }

        if (!await db.Campaigns.AnyAsync(ct))
        {
            db.Campaigns.AddRange(
                new Campaign { Id = "camp-1", FirstOrderOnly = true, Active = true, Eyebrow = "PRIMEIRA COMPRA", Title = "Sua primeira compra com desconto", Subtitle = "15% OFF exclusivo no app Fruvi", Cta = "Ver seleção", Tone = "dark", ImgKey = "campPrimeira", ActionScript = "ddOpenCampaignPromo('camp-1')", DiscountPct = 15m, ProductIdsCsv = "morango-organico,uva-thompson,manga-palmer,banana-prata,abacaxi-perola,maca-gala,laranja-pera,kiwi-verde", SortOrder = 1 },
                new Campaign { Id = "camp-2", Active = true, Eyebrow = "CAFÉ DA MANHÃ", Title = "Café da manhã com fruta de verdade", Subtitle = "Mamão, melão, laranja e maçã para o café da semana", Cta = "Montar meu café", Tone = "dark", ImgKey = "campCafe", ActionScript = "ddOpenMoment('cafe')", DiscountPct = 0m, ProductIdsCsv = "", SortOrder = 2 },
                new Campaign { Id = "camp-3", Active = true, Eyebrow = "FEIRA DA SEMANA", Title = "A feira da semana sem sair de casa", Subtitle = "Frutas, folhas e legumes escolhidos um a um", Cta = "Montar minha feira", Tone = "dark", ImgKey = "campFeira", ActionScript = "ddOpenList('all', null, 'Tudo da feira')", DiscountPct = 0m, ProductIdsCsv = "", SortOrder = 3 },
                new Campaign { Id = "camp-4", Active = true, Eyebrow = "FRETE GRÁTIS", Title = "Frete grátis acima de R$ 150", Subtitle = "Entrega refrigerada na sua porta", Cta = "Montar minha sacola", Tone = "dark", ImgKey = "campFrete", ActionScript = "ddOpenList('all', null, 'Tudo da feira')", DiscountPct = 0m, ProductIdsCsv = "", SortOrder = 4 }
            );
        }
        else
        {
            // One-time upgrade for existing DB volume: enable 15% app promo on camp-1 if untouched
            var c1 = await db.Campaigns.FirstOrDefaultAsync(c => c.Id == "camp-1", ct);
            if (c1 is not null && c1.DiscountPct == 0m && string.IsNullOrWhiteSpace(c1.ProductIdsCsv))
            {
                c1.DiscountPct = 15m;
                c1.ProductIdsCsv = "morango-organico,uva-thompson,manga-palmer,banana-prata,abacaxi-perola,maca-gala,laranja-pera,kiwi-verde";
                c1.ActionScript = "ddOpenCampaignPromo('camp-1')";
            }
        }

        await SeedUsersAsync(db, opts, log, ct);

        // Operational tables (Orders & Conversations) intentionally start at ZERO — real sales only!
        await db.SaveChangesAsync(ct);
    }

    private static async Task SeedUsersAsync(FruviDbContext db, FruviSeedOptions opts, ILogger? log, CancellationToken ct)
    {
        var adminEmail = string.IsNullOrWhiteSpace(opts.AdminEmail) ? "rafael@fruvi.com.br" : opts.AdminEmail.Trim().ToLowerInvariant();

        if (!await db.UserProfiles.AnyAsync(ct))
        {
            var password = opts.AdminPassword;
            if (string.IsNullOrWhiteSpace(password))
            {
                if (opts.IsDevelopment)
                {
                    password = DevDemoPassword;
                }
                else
                {
                    password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(12)).Replace('/', 'x').Replace('+', 'y') + "9a";
                    log?.LogWarning("Admin criado: {Email} / senha temporária: {Password} — troque já em POST /api/auth/change-password.", adminEmail, password);
                }
            }

            db.UserProfiles.Add(new UserProfile
            {
                Id = "user-rafael",
                Name = "Rafael",
                Email = adminEmail,
                Phone = opts.IsDevelopment ? "(11) 98421-3310" : string.Empty,
                Cpf = string.Empty,
                Role = "admin",
                PasswordHash = PasswordHasher.Hash(password),
                QuizEstilo = "tropicais",
                QuizPonto = "hoje",
                QuizMomento = "noite"
            });

            db.UserAddresses.Add(new UserAddress { Id = "addr-1", UserId = "user-rafael", Label = "Casa", Street = "R. Lauro Nalini, 76", Complement = "Portaria · Condomínio", Neighborhood = "Jundiaí · SP", IsDefault = true });
            db.UserPaymentMethods.Add(new UserPaymentMethod { Id = "pay-1", UserId = "user-rafael", Kind = "pix", Label = "Pix instantâneo", Subtitle = "Aprovação imediata", IsDefault = true });

            if (opts.IsDevelopment)
            {
                db.UserAddresses.Add(new UserAddress { Id = "addr-2", UserId = "user-rafael", Label = "Escritório", Street = "Av. 9 de Julho, 1450", Complement = "Sala 804 · Recepção", Neighborhood = "Anhangabaú · Jundiaí", IsDefault = false });
                db.UserPaymentMethods.Add(new UserPaymentMethod { Id = "pay-2", UserId = "user-rafael", Kind = "card", Label = "Mastercard •••• 4912", Subtitle = "Crédito · demo", IsDefault = false });
                db.UserFavorites.AddRange(
                    new UserFavorite { UserId = "user-rafael", ProductId = "limao" },
                    new UserFavorite { UserId = "user-rafael", ProductId = "uva-thompson" },
                    new UserFavorite { UserId = "user-rafael", ProductId = "manga-tommy" }
                );
            }
        }
        else
        {
            var admin = await db.UserProfiles.FirstOrDefaultAsync(u => u.Id == "user-rafael", ct);
            if (admin is not null && string.IsNullOrWhiteSpace(admin.PasswordHash))
            {
                admin.Role = "admin";
                admin.PasswordHash = PasswordHasher.Hash(string.IsNullOrWhiteSpace(opts.AdminPassword) ? DevDemoPassword : opts.AdminPassword);
            }
            if (!opts.IsDevelopment && admin is not null && PasswordHasher.Verify(DevDemoPassword, admin.PasswordHash))
            {
                if (!string.IsNullOrWhiteSpace(opts.AdminPassword))
                {
                    admin.PasswordHash = PasswordHasher.Hash(opts.AdminPassword);
                    log?.LogWarning("Senha padrão do admin substituída pela de SEED_ADMIN_PASSWORD.");
                }
                else
                {
                    log?.LogWarning("ATENÇÃO: o admin ainda usa a senha de demonstração. Defina SEED_ADMIN_PASSWORD ou troque em /api/auth/change-password.");
                }
            }
        }

        // Cliente de demonstração só em Development (nunca em produção).
        if (opts.IsDevelopment && !await db.UserProfiles.AnyAsync(u => u.Id == "user-camila", ct))
        {
            db.UserProfiles.Add(new UserProfile
            {
                Id = "user-camila",
                Name = "Camila Duarte",
                Email = "cliente@fruvi.com.br",
                Phone = "(11) 97110-4420",
                Role = "customer",
                PasswordHash = PasswordHasher.Hash(DevDemoPassword),
                QuizEstilo = "doces",
                QuizPonto = "ideal",
                QuizMomento = "manha"
            });
            db.UserAddresses.Add(new UserAddress { Id = "addr-camila", UserId = "user-camila", Label = "Casa", Street = "Cond. Reserva do Parque · Bloco B", Complement = "Portaria", Neighborhood = "Jundiaí · SP", IsDefault = true });
            db.UserPaymentMethods.Add(new UserPaymentMethod { Id = "pay-camila", UserId = "user-camila", Kind = "pix", Label = "Pix instantâneo", Subtitle = "Aprovação imediata", IsDefault = true });
            db.UserFavorites.AddRange(
                new UserFavorite { UserId = "user-camila", ProductId = "morango-organico" },
                new UserFavorite { UserId = "user-camila", ProductId = "abacaxi-perola" }
            );
        }
    }

    private static async Task<bool> ColumnExistsAsync(FruviDbContext db, string table, string column, bool isPg, CancellationToken ct)
    {
        var conn = db.Database.GetDbConnection();
        var mustClose = conn.State != ConnectionState.Open;
        if (mustClose) await conn.OpenAsync(ct);
        try
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = isPg
                ? "SELECT COUNT(*) FROM information_schema.columns WHERE table_name = @t AND column_name = @c"
                : $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = @c";
            var pc = cmd.CreateParameter(); pc.ParameterName = "@c"; pc.Value = column; cmd.Parameters.Add(pc);
            if (isPg) { var pt = cmd.CreateParameter(); pt.ParameterName = "@t"; pt.Value = table; cmd.Parameters.Add(pt); }
            var result = await cmd.ExecuteScalarAsync(ct);
            return Convert.ToInt64(result) > 0;
        }
        finally
        {
            if (mustClose) await conn.CloseAsync();
        }
    }

    private static List<Product> LoadProductsFromEmbeddedResource()
    {
        var asm = Assembly.GetExecutingAssembly();
        var resName = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith("products.json", StringComparison.OrdinalIgnoreCase));
        if (resName is null) return [];

        using var stream = asm.GetManifestResourceStream(resName);
        if (stream is null) return [];

        var dtos = JsonSerializer.Deserialize<List<SeedProductDto>>(stream, JsonOpts) ?? [];
        return dtos.Select(d => new Product
        {
            Id = d.Id,
            Category = d.Cat,
            Name = d.Name,
            ImgKey = d.ImgKey,
            Unit = d.Unit,
            SaleMode = string.IsNullOrWhiteSpace(d.Sale) ? "un" : d.Sale,
            Cost = d.Cost,
            MarkupPct = d.MarkupPct,
            BoxCost = d.BoxCost,
            Supplier = d.Supplier,
            Price = d.Price,
            Badge = d.Badge,
            Note = d.Note,
            Active = d.Active,
            Stock = d.Stock > 0 ? d.Stock : 24,
            Description = d.Description,
            IsSeasonalPeak = SeasonalPeakIds.Contains(d.Id)
        }).ToList();
    }
}
