using Fruvi.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Infrastructure.Persistence;

public partial class FruviDbContext
{
    public DbSet<OrderFinancialSnapshot> OrderFinancialSnapshots => Set<OrderFinancialSnapshot>();
    public DbSet<OrderCostEntry> OrderCostEntries => Set<OrderCostEntry>();
    public DbSet<PaymentFinancialRecord> PaymentFinancialRecords => Set<PaymentFinancialRecord>();
    public DbSet<PaymentFeeComponent> PaymentFeeComponents => Set<PaymentFeeComponent>();
    public DbSet<ReturnDetail> ReturnDetails => Set<ReturnDetail>();
    public DbSet<Expense> Expenses => Set<Expense>();
    public DbSet<ExpenseRevision> ExpenseRevisions => Set<ExpenseRevision>();
    public DbSet<FinancialEvent> FinancialEvents => Set<FinancialEvent>();

    private static void FinanceModel(ModelBuilder model)
    {
        model.Entity<OrderFinancialSnapshot>(e =>
        {
            e.HasKey(x => x.OrderId);
            e.Property(x => x.Version).IsConcurrencyToken();
            foreach (var name in new[] { nameof(OrderFinancialSnapshot.PixFeePct), nameof(OrderFinancialSnapshot.CardFeePct), nameof(OrderFinancialSnapshot.CashFeePct), nameof(OrderFinancialSnapshot.InstallmentFeePct), nameof(OrderFinancialSnapshot.TaxPct) })
                e.Property(name).HasPrecision(7, 2);
            foreach (var name in new[] { nameof(OrderFinancialSnapshot.PackagingEstimate), nameof(OrderFinancialSnapshot.LogisticsEstimate), nameof(OrderFinancialSnapshot.OtherCostPerUnit), nameof(OrderFinancialSnapshot.TaxConfirmed), nameof(OrderFinancialSnapshot.PackagingConfirmed), nameof(OrderFinancialSnapshot.LogisticsConfirmed), nameof(OrderFinancialSnapshot.OtherConfirmed) })
                e.Property(name).HasPrecision(12, 4);
        });
        model.Entity<OrderCostEntry>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.OrderLineItemId).IsUnique();
            e.HasIndex(x => x.OrderId);
            e.HasIndex(x => x.ProductId);
            e.Property(x => x.Version).IsConcurrencyToken();
            foreach (var name in new[] { nameof(OrderCostEntry.CostQuantity), nameof(OrderCostEntry.WeightKg), nameof(OrderCostEntry.ExpectedUnitCost), nameof(OrderCostEntry.ConfirmedUnitCost), nameof(OrderCostEntry.SupplierListPrice) })
                e.Property(name).HasPrecision(12, 4);
            foreach (var name in new[] { nameof(OrderCostEntry.ListPrice), nameof(OrderCostEntry.DiscountAmount), nameof(OrderCostEntry.NetRevenue) })
                e.Property(name).HasPrecision(12, 2);
        });
        model.Entity<PaymentFinancialRecord>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.Provider, x.ProviderPaymentId }).IsUnique();
            e.HasIndex(x => x.OrderId);
            e.HasIndex(x => x.Status);
            e.Property(x => x.Version).IsConcurrencyToken();
            foreach (var name in new[] { nameof(PaymentFinancialRecord.GrossAmount), nameof(PaymentFinancialRecord.FeeAmount), nameof(PaymentFinancialRecord.NetAmount), nameof(PaymentFinancialRecord.RefundedAmount) })
                e.Property(name).HasPrecision(12, 2);
            e.HasMany(x => x.Components).WithOne().HasForeignKey(x => x.RecordId);
        });
        model.Entity<PaymentFeeComponent>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Amount).HasPrecision(12, 2);
        });
        model.Entity<ReturnDetail>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.OrderId);
            e.Property(x => x.Version).IsConcurrencyToken();
            foreach (var name in new[] { nameof(ReturnDetail.Amount), nameof(ReturnDetail.FeeRecovered), nameof(ReturnDetail.RecoveredValue), nameof(ReturnDetail.LossValue) })
                e.Property(name).HasPrecision(12, 2);
        });
        model.Entity<Expense>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.SeriesId, x.Competence }).IsUnique();
            e.HasIndex(x => x.Competence);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.Property(x => x.Amount).HasPrecision(12, 2);
        });
        model.Entity<ExpenseRevision>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.ExpenseId);
        });
        model.Entity<FinancialEvent>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.OrderId);
            e.HasIndex(x => x.Key).IsUnique();
            e.Property(x => x.Amount).HasPrecision(12, 2);
        });
        // as colunas novas da política comercial
        model.Entity<CommercialPolicy>(e =>
        {
            foreach (var name in new[] { nameof(CommercialPolicy.PixFeePct), nameof(CommercialPolicy.CardFeePct), nameof(CommercialPolicy.CashFeePct), nameof(CommercialPolicy.InstallmentFeePct), nameof(CommercialPolicy.TaxPct), nameof(CommercialPolicy.MinContributionMarginPct), nameof(CommercialPolicy.MaxDiscountPct), nameof(CommercialPolicy.CostIncreaseLimitPct) })
                e.Property(name).HasPrecision(7, 2);
            e.Property(x => x.PackagingPerOrder).HasPrecision(12, 4);
            e.Property(x => x.LogisticsPerOrder).HasPrecision(12, 4);
        });
    }
}
