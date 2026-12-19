using Fruvi.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Fruvi.Infrastructure.Persistence;

public partial class FruviDbContext
{
    public DbSet<StaffMember> StaffMembers => Set<StaffMember>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();
    public DbSet<FinancialAdjustment> FinancialAdjustments => Set<FinancialAdjustment>();

    /// <summary>Id de quem da equipe está mexendo; vazio = cliente ou o próprio sistema (não vai para a auditoria).</summary>
    public string ActorId { get; set; } = string.Empty;

    // Só estes campos vão para a trilha: nada de senha, token, telefone, CPF ou endereço de cliente.
    private static readonly Dictionary<Type, string[]> Audited = new()
    {
        [typeof(Product)] = ["Name", "Price", "Cost", "MarkupPct", "BoxCost", "Stock", "StockMilli", "TrackStock", "Active", "Supplier"],
        [typeof(Coupon)] = ["Type", "Value", "MinOrder", "Active", "ExpiresAtUtc", "FirstOrderOnly"],
        [typeof(Campaign)] = ["Title", "Active", "DiscountPct", "ProductIdsCsv", "FirstOrderOnly"],
        [typeof(AppConfigSetting)] = ["MinOrderForFreeShipping", "StandardDeliveryFee", "AutoDiscountPct", "GlobalMarkupPct", "Greeting", "EtaRange", "CouponBannerText", "GeoRadiusKm", "MaxOpenCashOrders", "CashAcceptHours"],
        [typeof(DeliverySlot)] = ["Label", "Capacity", "CutoffMinutes", "Active", "StartHour"],
        [typeof(DeliveryZone)] = ["Name", "Active", "Tier"],
        [typeof(AlgorithmWeightConfig)] = [],
        [typeof(Order)] = ["Stage", "PaymentStatus", "PaymentMethod", "ReservationStatus", "ArchivedAtUtc", "Total"],
        [typeof(FinancialIssue)] = ["Kind", "Amount", "Status", "Resolution"],
        [typeof(FinancialAdjustment)] = ["Kind", "Amount", "Status"],
        [typeof(StaffMember)] = ["Role", "PermissionsCsv", "Active"],
        [typeof(PaymentLog)] = ["Event", "Amount"],
    };

    private void Audit()
    {
        if (ChangeTracker.Entries<AuditEntry>().Any(e => e.State is EntityState.Modified or EntityState.Deleted))
            throw new InvalidOperationException("A trilha de auditoria não pode ser alterada.");
        if (ActorId.Length == 0) return;

        foreach (var e in ChangeTracker.Entries().Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).ToList())
        {
            if (!Audited.TryGetValue(e.Metadata.ClrType, out var fields)) continue;
            var props = e.Properties.Where(p => fields.Length == 0 ? !p.Metadata.IsPrimaryKey() : fields.Contains(p.Metadata.Name))
                .Where(p => e.State != EntityState.Modified || !Equals(p.OriginalValue, p.CurrentValue)).ToList();
            if (props.Count == 0) continue;
            // cupom de recompensa criado sozinho para um cliente não é ação da equipe
            if (e.State == EntityState.Added && e.Entity is Coupon { UserId.Length: > 0 }) continue;
            AuditEntries.Add(new AuditEntry
            {
                ActorId = ActorId, ActorName = Actor, Reason = ChangeReason, AtUtc = DateTime.UtcNow,
                Operation = e.State switch { EntityState.Added => "criar", EntityState.Deleted => "remover", _ => "alterar" },
                Entity = e.Metadata.ClrType.Name,
                EntityId = KeyOf(e),
                Before = e.State == EntityState.Added ? "" : Join(props, p => p.OriginalValue),
                After = e.State == EntityState.Deleted ? "" : Join(props, p => p.CurrentValue)
            });
        }

        static string Join(List<PropertyEntry> props, Func<PropertyEntry, object?> value)
        {
            var text = string.Join("; ", props.Select(p => $"{p.Metadata.Name}={Convert.ToString(value(p), System.Globalization.CultureInfo.InvariantCulture)}"));
            return text.Length > 1000 ? text[..1000] : text;
        }
        static string KeyOf(EntityEntry e) => e.Entity switch
        {
            FinancialIssue i => i.OrderId,
            FinancialAdjustment a => a.OrderId,
            PaymentLog l => l.OrderId,
            _ => string.Join(",", e.Metadata.FindPrimaryKey()!.Properties.Select(k => Convert.ToString(e.Property(k.Name).CurrentValue)))
        };
    }
}
