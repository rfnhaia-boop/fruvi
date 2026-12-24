namespace Fruvi.Domain.Security;

/// <summary>
/// Permissões por operação. O servidor só confere permissão, nunca o nome do papel:
/// um papel novo é apenas outra lista, e cada pessoa pode ter a lista ajustada.
/// </summary>
public static class Permissions
{
    public const string
        OrdersView = "orders.view", OrdersOperate = "orders.operate", OrdersCancel = "orders.cancel",
        ProductsView = "products.view", ProductsEdit = "products.edit", CostsView = "costs.view", PricesEdit = "prices.edit",
        StockEdit = "stock.edit", CampaignsEdit = "campaigns.edit", CouponsEdit = "coupons.edit", MediaEdit = "media.edit",
        DeliveryEdit = "delivery.edit", FinanceView = "finance.view", FinanceManage = "finance.manage",
        CustomersView = "customers.view", ChatReply = "chat.reply", ConfigEdit = "config.edit",
        AgentsManage = "agents.manage", AuditView = "audit.view", TeamManage = "team.manage",
        SuppliersView = "suppliers.view", SuppliersEdit = "suppliers.edit", PriceListsImport = "pricelists.import",
        CostsApprove = "costs.approve", DocumentsView = "documents.view",
        PricingView = "pricing.view", PricingApprove = "pricing.approve", PricingRules = "pricing.rules", PricingExceptions = "pricing.exceptions",
        CatalogView = "catalog.view", CatalogPublish = "catalog.publish", CategoriesEdit = "categories.edit",
        ImagesApprove = "images.approve", ProductsArchive = "products.archive",
        ResearchView = "research.view", ResearchRequest = "research.request", ResearchImport = "research.import", ResearchApprove = "research.approve";

    public static readonly string[] All =
    [
        OrdersView, OrdersOperate, OrdersCancel, ProductsView, ProductsEdit, CostsView, PricesEdit, StockEdit,
        CampaignsEdit, CouponsEdit, MediaEdit, DeliveryEdit, FinanceView, FinanceManage, CustomersView, ChatReply,
        ConfigEdit, AgentsManage, AuditView, TeamManage,
        SuppliersView, SuppliersEdit, PriceListsImport, CostsApprove, DocumentsView,
        PricingView, PricingApprove, PricingRules, PricingExceptions,
        CatalogView, CatalogPublish, CategoriesEdit, ImagesApprove, ProductsArchive,
        ResearchView, ResearchRequest, ResearchImport, ResearchApprove
    ];

    public const string Owner = "owner", Administrator = "administrator", Commercial = "commercial",
        Operation = "operation", Finance = "finance", Support = "support";

    public static readonly IReadOnlyDictionary<string, string[]> Roles = new Dictionary<string, string[]>
    {
        [Owner] = All,
        [Administrator] = All.Where(p => p != TeamManage).ToArray(),
        [Commercial] = [ProductsView, ProductsEdit, CostsView, PricesEdit, CampaignsEdit, CouponsEdit, MediaEdit,
            SuppliersView, SuppliersEdit, PriceListsImport, CostsApprove, DocumentsView,
            PricingView, PricingApprove, PricingRules,
            CatalogView, CatalogPublish, CategoriesEdit, ImagesApprove, ProductsArchive,
            ResearchView, ResearchRequest, ResearchImport, ResearchApprove],
        [Operation] = [OrdersView, OrdersOperate, OrdersCancel, ProductsView, CatalogView, StockEdit, DeliveryEdit, CustomersView, ChatReply],
        [Finance] = [OrdersView, FinanceView, FinanceManage, CostsView, ProductsView, CatalogView, AuditView, SuppliersView, DocumentsView, PricingView, ResearchView],
        [Support] = [OrdersView, CustomersView, ChatReply]
    };

    public static string[] Parse(string? csv) =>
        (csv ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(All.Contains).Distinct().ToArray();
}
