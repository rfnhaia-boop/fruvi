using Fruvi.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Infrastructure.Persistence;

public partial class FruviDbContext(DbContextOptions options) : DbContext(options)
{
    public DbSet<Product> Products => Set<Product>();
    public DbSet<Coupon> Coupons => Set<Coupon>();
    public DbSet<Campaign> Campaigns => Set<Campaign>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderLineItem> OrderLineItems => Set<OrderLineItem>();
    public DbSet<OrderReview> OrderReviews => Set<OrderReview>();
    public DbSet<UserProfile> UserProfiles => Set<UserProfile>();
    public DbSet<PaymentLog> PaymentLogs => Set<PaymentLog>();
    public DbSet<EmailLog> EmailLogs => Set<EmailLog>();
    public DbSet<PushDevice> PushDevices => Set<PushDevice>();
    public DbSet<PushLog> PushLogs => Set<PushLog>();
    public DbSet<PushKey> PushKeys => Set<PushKey>();
    public DbSet<TeamRequest> TeamRequests => Set<TeamRequest>();
    public DbSet<PasswordResetToken> PasswordResetTokens => Set<PasswordResetToken>();
    public DbSet<UserAddress> UserAddresses => Set<UserAddress>();
    public DbSet<UserPaymentMethod> UserPaymentMethods => Set<UserPaymentMethod>();
    public DbSet<UserFavorite> UserFavorites => Set<UserFavorite>();
    public DbSet<Conversation> Conversations => Set<Conversation>();
    public DbSet<ChatMessage> ChatMessages => Set<ChatMessage>();
    public DbSet<AppConfigSetting> AppConfigSettings => Set<AppConfigSetting>();
    public DbSet<MediaAsset> MediaAssets => Set<MediaAsset>();
    public DbSet<UserInteractionEvent> InteractionEvents => Set<UserInteractionEvent>();
    public DbSet<ShopEvent> ShopEvents => Set<ShopEvent>();
    public DbSet<BridgeSyncState> BridgeSyncStates => Set<BridgeSyncState>();
    public DbSet<AgentProposal> AgentProposals => Set<AgentProposal>();
    public DbSet<BridgeAuditEntry> BridgeAudit => Set<BridgeAuditEntry>();
    public DbSet<BridgeControl> BridgeControls => Set<BridgeControl>();
    public DbSet<AlgorithmWeightConfig> AlgorithmWeights => Set<AlgorithmWeightConfig>();
    public DbSet<DeliveryZone> DeliveryZones => Set<DeliveryZone>();
    public DbSet<DeliverySlot> DeliverySlots => Set<DeliverySlot>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Product>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Cost).HasPrecision(12, 4); // custo líquido guarda 4 casas
            e.Property(x => x.MarkupPct).HasPrecision(6, 2);
            e.Property(x => x.BoxCost).HasPrecision(10, 2);
            e.Property(x => x.Price).HasPrecision(10, 2);
            e.HasIndex(x => x.Category);
        });

        modelBuilder.Entity<Coupon>(e =>
        {
            e.HasKey(x => x.Code);
            e.Property(x => x.Value).HasPrecision(10, 4);
            e.Property(x => x.MinOrder).HasPrecision(10, 2);
        });

        modelBuilder.Entity<Campaign>(e => e.HasKey(x => x.Id));
        modelBuilder.Entity<PushDevice>(e => { e.HasKey(x => x.Id); e.HasIndex(x => x.UserId); });
        modelBuilder.Entity<PushLog>(e => { e.HasKey(x => x.Id); e.HasIndex(x => x.UserId); });
        modelBuilder.Entity<PushKey>(e => e.Property(x => x.Id).ValueGeneratedNever());

        modelBuilder.Entity<Order>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Subtotal).HasPrecision(10, 2);
            e.Property(x => x.Discount).HasPrecision(10, 2);
            e.Property(x => x.CouponDiscount).HasPrecision(10, 2);
            e.Property(x => x.DeliveryFee).HasPrecision(10, 2);
            e.Property(x => x.Total).HasPrecision(10, 2);
            e.HasMany(x => x.LineItems).WithOne().HasForeignKey(i => i.OrderId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Review).WithOne().HasForeignKey<OrderReview>(r => r.OrderId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.CreatedAtUtc);
            e.HasIndex(x => x.UserId);
            e.HasIndex(x => new { x.DeliveryDate, x.DeliverySlotId });
            e.HasIndex(x => new { x.UserId, x.RequestKey }).IsUnique().HasFilter("\"RequestKey\" <> ''");
        });

        modelBuilder.Entity<OrderHistory>(e => { e.HasKey(x => x.Id); e.HasIndex(x => x.OrderId); });
        modelBuilder.Entity<FinancialIssue>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Amount).HasPrecision(10, 2);
            e.HasIndex(x => new { x.OrderId, x.Kind, x.ProviderPaymentId }).IsUnique();
        });

        modelBuilder.Entity<StaffMember>(e => e.HasKey(x => x.UserId));
        modelBuilder.Entity<AuditEntry>(e => { e.HasKey(x => x.Id); e.HasIndex(x => x.AtUtc); e.HasIndex(x => new { x.Entity, x.EntityId }); });
        modelBuilder.Entity<FinancialAdjustment>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Amount).HasPrecision(10, 2);
            e.HasIndex(x => x.OrderId);
            e.HasIndex(x => new { x.OrderId, x.RequestKey }).IsUnique().HasFilter("\"RequestKey\" <> ''");
            e.HasOne<Order>().WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Restrict);
            e.ToTable(t => t.HasCheckConstraint("CK_FinancialAdjustments_Amount", "CAST(\"Amount\" AS NUMERIC) > 0"));
        });

        modelBuilder.Entity<OrderLineItem>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.UnitPrice).HasPrecision(10, 2);
            e.HasIndex(x => x.OrderId);
        });

        modelBuilder.Entity<OrderReview>(e => e.HasKey(x => x.Id));

        modelBuilder.Entity<UserProfile>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Email);
        });
        modelBuilder.Entity<PaymentLog>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.OrderId);
        });
        modelBuilder.Entity<PasswordResetToken>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => x.UserId);
        });
        modelBuilder.Entity<UserAddress>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.UserId);
        });
        modelBuilder.Entity<UserPaymentMethod>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.UserId);
        });

        modelBuilder.Entity<UserFavorite>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.UserId, x.ProductId }).IsUnique();
        });

        modelBuilder.Entity<Conversation>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasMany(x => x.Messages).WithOne().HasForeignKey(m => m.ConversationId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ChatMessage>(e => e.HasKey(x => x.Id));
        modelBuilder.Entity<AppConfigSetting>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.MinOrderForFreeShipping).HasPrecision(10, 2);
            e.Property(x => x.MinOrderValue).HasPrecision(10, 2);
            e.Property(x => x.StandardDeliveryFee).HasPrecision(10, 2);
            e.Property(x => x.AutoDiscountPct).HasPrecision(6, 2);
            e.Property(x => x.GlobalMarkupPct).HasPrecision(6, 2);
        });

        modelBuilder.Entity<MediaAsset>(e => e.HasKey(x => x.Key));

        modelBuilder.Entity<UserInteractionEvent>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.NumericWeight).HasPrecision(8, 3);
            e.HasIndex(x => new { x.UserId, x.OccurredAtUtc });
        });

        modelBuilder.Entity<ShopEvent>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Value).HasPrecision(10, 2);
            e.HasIndex(x => x.OccurredAtUtc);
            e.HasIndex(x => new { x.EventType, x.OccurredAtUtc });
            e.HasIndex(x => x.SessionId);
        });

        modelBuilder.Entity<BridgeSyncState>(e => e.HasKey(x => x.ProductId));
        modelBuilder.Entity<AgentProposal>(e => { e.HasKey(x => x.Id); e.HasIndex(x => x.CreatedAtUtc); });
        modelBuilder.Entity<BridgeAuditEntry>(e => { e.HasKey(x => x.Id); e.HasIndex(x => x.AtUtc); });
        modelBuilder.Entity<BridgeControl>(e => e.HasKey(x => x.Id));

        modelBuilder.Entity<AlgorithmWeightConfig>(e => e.HasKey(x => x.Id));

        modelBuilder.Entity<DeliveryZone>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.DistanceKm).HasPrecision(6, 2);
        });
        modelBuilder.Entity<DeliverySlot>(e => e.HasKey(x => x.Id));
        PurchasingModel(modelBuilder);
        FinanceModel(modelBuilder);
        CouponModel(modelBuilder);
        StoreModel(modelBuilder);
        SupplyModel(modelBuilder);
        PricingModel(modelBuilder);
        IntelligenceModel(modelBuilder);
        CatalogModel(modelBuilder);
        SupplierPortalModel(modelBuilder);
        ResearchModel(modelBuilder);
        SafeReading(modelBuilder); // por último: precisa ver todas as tabelas e chaves
    }
}
