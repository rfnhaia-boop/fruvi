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
        [typeof(Product)] = ["Name", "MinPortionG", "Price", "Cost", "MarkupPct", "BoxCost", "Stock", "StockMilli", "TrackStock", "Active", "Supplier", "SupplyMode", "Availability", "AvailableMilli", "AvailableUntilUtc", "AvailabilityNote"],
        [typeof(Coupon)] = ["Type", "Value", "MinOrder", "Active", "ExpiresAtUtc", "FirstOrderOnly", "StartsAtUtc", "MaxUses", "MaxPerCustomer", "MaxPerPeriod", "Period", "MaxDiscount",
            "CategoriesCsv", "ProductIdsCsv", "ExcludedIdsCsv", "ExcludePromo", "ExcludeBulk", "ReturnRule", "NoMinimumOk"],
        [typeof(Campaign)] = ["Title", "Active", "DiscountPct", "ProductIdsCsv", "FirstOrderOnly"],
        [typeof(AppConfigSetting)] = ["MinOrderForFreeShipping", "MinOrderValue", "StandardDeliveryFee", "AutoDiscountPct", "GlobalMarkupPct", "Greeting", "EtaRange", "CouponBannerText", "GeoRadiusKm", "MaxOpenCashOrders", "CashAcceptHours", "SupplyMode"],
        [typeof(DeliverySlot)] = ["Label", "Capacity", "CutoffMinutes", "Active", "StartHour"],
        [typeof(DeliveryCalendar)] = ["Weekdays", "DaysAhead", "MinLeadDays", "OrderUntilMinutes"],
        [typeof(DeliveryException)] = ["Date", "Kind", "Name", "Slots", "OrderUntil"],
        [typeof(Storefront)] = ["BestMode", "BestRank", "BestDays", "BestMinOrders", "BestLimit", "EditorialIdsCsv", "PremiumIdsCsv"],
        [typeof(DeliveryZone)] = ["Name", "Active", "Tier"],
        [typeof(AlgorithmWeightConfig)] = [],
        [typeof(Order)] = ["Stage", "PaymentStatus", "PaymentMethod", "ReservationStatus", "ArchivedAtUtc", "Total"],
        [typeof(FinancialIssue)] = ["Kind", "Amount", "Status", "Resolution"],
        [typeof(FinancialAdjustment)] = ["Kind", "Amount", "Status"],
        [typeof(StaffMember)] = ["Role", "PermissionsCsv", "Active"],
        [typeof(PaymentLog)] = ["Event", "Amount"],
        [typeof(Supplier)] = ["Name", "DefaultDiscountPct", "DeliveryCost", "SeparationCost", "MinOrder", "PaymentTerms", "SeparationBy", "DeliveryBy", "Active"],
        [typeof(SupplierTerm)] = [],
        [typeof(SupplierItem)] = ["ProductId", "Unit", "Content", "ContentUnit", "DiscountPct", "Factor", "BoxContent", "Disabled"],
        [typeof(PriceList)] = ["Status", "TableDate", "Scope", "FileName"],
        [typeof(PlannedPurchase)] = ["Status", "PaidTotal", "BoughtQty"],
        [typeof(CommercialPolicy)] = ["SurchargeOnListPct", "FloorMarkupPct", "PaymentFeePct", "OtherCostPerUnit", "PixFeePct", "CardFeePct", "CashFeePct",
            "InstallmentFeePct", "TaxPct", "PackagingPerOrder", "LogisticsPerOrder", "MinContributionMarginPct", "MaxDiscountPct", "CostIncreaseLimitPct", "OperatingDaysPerMonth",
            "HealthBands", "MarketValidityDays", "PriceRounding", "EnforceContributionFloor", "MarketBands", "MarketMinStores", "AbcCuts", "AnalyticsMinOrders"],
        [typeof(RadarDecision)] = ["Key", "Action", "Reason", "UntilUtc"],
        [typeof(PricingRule)] = ["Scope", "ScopeKey", "Strategy", "SurchargePct", "MinContributionMarginPct", "ValidFrom", "ValidTo", "Active"],
        [typeof(MarketReference)] = ["ProductId", "Establishment", "NormalPrice", "PromoPrice", "ValidUntil", "Active"],
        [typeof(PriceRecommendation)] = ["Status", "ProposedPrice", "AppliedPrice", "DecisionNote"],
        [typeof(ProductProfile)] = ["Sku", "Aliases", "Variety", "Presentation", "BaseKey", "MainSupplierId", "SecondaryImages", "State"],
        [typeof(CatalogImage)] = ["Status", "RejectReason", "AiGenerated"],
        [typeof(CatalogCategory)] = ["Name", "ImageKey", "Order", "Visible", "Featured", "ParentKey"],
        [typeof(OrderCostEntry)] = ["ExpectedUnitCost", "ConfirmedUnitCost", "CostSource"],
        [typeof(OrderFinancialSnapshot)] = ["TaxConfirmed", "PackagingConfirmed", "LogisticsConfirmed", "OtherConfirmed"],
        [typeof(PaymentFinancialRecord)] = ["FeeAmount", "NetAmount", "RefundedAmount", "Status", "ReleaseStatus"],
        [typeof(FinancialEvent)] = ["Kind", "Amount", "Note"],
        [typeof(ReturnDetail)] = ["State", "Amount", "FeeRecovered", "GoodsState", "RecoveredValue", "LossValue"],
        [typeof(SupplierUser)] = ["SupplierId", "Active"],
        [typeof(SupplierOrder)] = ["PaidAtUtc", "PaidAmount"],
        [typeof(SupplierTrip)] = ["Day", "Number"],
        [typeof(SupplierShortage)] = ["Reason", "Status", "Refund"],
        [typeof(ResearchRequest)] = ["Status", "Title", "Region", "City", "MinIndependent", "MaxAgeDays", "ExpiresAtUtc", "Responsible"],
        [typeof(ResearchImport)] = ["Status", "ResultId", "DeclaredOrigin", "Sha256"],
        [typeof(ResearchFinding)] = ["Status", "Establishment", "Unit", "Quantity", "Packaging", "Variety", "Region", "NormalPrice", "PromoPrice", "CollectedOn", "DecisionNote", "MarketReferenceId"],
        [typeof(ResearchTemplate)] = ["Name", "Model", "SetupJson", "Active"],
        [typeof(ResearchSettings)] = ["Paused", "PauseReason", "Region", "City", "Establishments", "WantedSources", "MinIndependent", "MaxAgeDays", "DueDays", "QuickLimit", "BatchSize", "LowRatio", "HighRatio", "MaxFileKb", "StrategicProducts"],
        [typeof(SupplyCheck)] = ["ProductId", "Kind", "Status", "Decision"],
        [typeof(SupplyRequest)] = ["Day", "Number", "Status"],
        [typeof(OrderChange)] = ["Kind", "Status", "Name", "Quantity", "Refund", "Absorbed", "Channel"],
        [typeof(Expense)] = ["Description", "Category", "Amount", "Competence", "Status", "Recurrence", "InOrders"],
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
            OrderCostEntry c => c.OrderId,
            OrderFinancialSnapshot s => s.OrderId,
            PaymentFinancialRecord r => r.OrderId,
            ReturnDetail d => d.OrderId,
            FinancialEvent f => f.OrderId,
            SupplierShortage x => x.OrderId,
            OrderChange x => x.OrderId,
            SupplyCheck x => x.ProductId,
            SupplyRequest x when e.State == EntityState.Added => $"{x.Day} nº {x.Number}",
            DeliveryException x => x.Date,
            SupplierTrip t when e.State == EntityState.Added => $"{t.Day} nº {t.Number}",
            Expense x when e.State == EntityState.Added => "nova: " + x.Description,
            ResearchImport r when e.State == EntityState.Added => r.RequestId,
            ResearchTemplate t when e.State == EntityState.Added => "novo: " + t.Name,
            Supplier s when e.State == EntityState.Added => "novo: " + s.Name,
            _ => string.Join(",", e.Metadata.FindPrimaryKey()!.Properties.Select(k => Convert.ToString(e.Property(k.Name).CurrentValue)))
        };
    }
}
