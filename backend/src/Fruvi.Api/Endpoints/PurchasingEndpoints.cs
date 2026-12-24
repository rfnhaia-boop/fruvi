using System.Text.Json;
using Fruvi.Algorithms.Purchasing;
using Fruvi.Api.Hubs;
using Fruvi.Api.Purchasing;
using Fruvi.Api.Team;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Security;
using Fruvi.Infrastructure.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Endpoints;

/// <summary>Central de compras: fornecedores, tabelas, custos. Só a equipe; o cliente nunca vê nada daqui.</summary>
public static class PurchasingEndpoints
{
    public sealed record ImportRequest(int SupplierId, DateOnly? TableDate, DateOnly? ValidUntil, string? Scope, string? Note, string? Text, string? FileName, string? DataUrl, List<ManualLine>? Lines);
    public sealed record ManualLine(string? Name, string? Unit, decimal? Price, decimal? Content, string? ContentUnit, decimal? BoxPrice, decimal? BoxContent, string? ProductId);
    public sealed record ApproveRequest(int Version, List<int>? LineIds, string? Reason);
    public sealed record VersionRequest(int Version, string? Reason);
    public sealed record TermRequest(DateOnly ValidFrom, DateOnly? ValidTo, decimal DiscountPct, decimal? MinOrder, decimal? DeliveryCost, decimal? SeparationCost, string? PaymentTerms, string? Note);
    public sealed record BoxRequest(decimal Demand, decimal? LoosePrice, decimal BoxPrice, decimal BoxContent, decimal DiscountPct, decimal UseExcessPct);
    public sealed record PlanRequest(int SupplierId, string ProductId, decimal Demand, decimal UseExcessPct);
    public sealed record BoughtRequest(decimal Quantity, decimal Total);
    public sealed record NameChange(int Version, string? ProductId, bool? Disabled, string? Reason);

    private static IResult Bad(string error) => Results.BadRequest(new { error });

    public static IEndpointRouteBuilder MapPurchasingEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/purchasing").WithTags("Purchasing").RequireAuthorization("AdminOnly");
        group.AddEndpointFilter(async (context, next) =>
        {
            try { return await next(context); }
            catch (PriceListService.Conflict ex) { return Results.Conflict(new { error = ex.Message }); }
            catch (PriceListService.Invalid ex) { return Bad(ex.Message); }
            catch (FileIntake.Rejected ex) { return Bad(ex.Message); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { error = "Outra pessoa salvou antes. Recarregue e confira." }); }
        });

        // ---------- fornecedores ----------

        group.MapGet("/suppliers", async (FruviDbContext db, CancellationToken ct) =>
        {
            var terms = await db.SupplierTerms.AsNoTracking().OrderByDescending(t => t.ValidFrom).ToListAsync(ct);
            var suppliers = await db.Suppliers.AsNoTracking().OrderBy(s => s.Name).ToListAsync(ct);
            return Results.Ok(suppliers.Select(s => new { supplier = s, terms = terms.Where(t => t.SupplierId == s.Id) }));
        }).RequirePermission(Permissions.SuppliersView);

        group.MapPost("/suppliers", async (JsonElement body, FruviDbContext db, CancellationToken ct) =>
        {
            var supplier = new Supplier();
            if (SupplierPatch.Apply(supplier, body) is { } error) return Bad(error);
            if (supplier.Name.Length < 2) return Bad("Informe o nome do fornecedor.");
            if (await db.Suppliers.AnyAsync(s => s.Name.ToLower() == supplier.Name.ToLower() && s.BoxLocation == supplier.BoxLocation, ct))
                return Results.Conflict(new { error = "Já existe um fornecedor com esse nome e local." });
            db.Suppliers.Add(supplier);
            await db.SaveChangesAsync(ct);
            return Results.Ok(supplier);
        }).RequirePermission(Permissions.SuppliersEdit);

        // campo ausente fica como está; null limpa
        group.MapPatch("/suppliers/{id:int}", async (int id, JsonElement body, FruviDbContext db, CancellationToken ct) =>
        {
            var supplier = await db.Suppliers.FirstOrDefaultAsync(s => s.Id == id, ct);
            if (supplier is null) return Results.NotFound();
            if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("version", out var v) || !v.TryGetInt32(out var version)) return Bad("Falta a versão do cadastro.");
            if (version != supplier.Version) return Results.Conflict(new { error = "O cadastro mudou enquanto você editava. Recarregue." });
            if (SupplierPatch.Apply(supplier, body) is { } error) return Bad(error);
            if (supplier.Name.Length < 2) return Bad("Informe o nome do fornecedor.");
            supplier.Version++;
            supplier.UpdatedAtUtc = DateTime.UtcNow;
            db.ChangeReason = body.TryGetProperty("reason", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString()! : "";
            await db.SaveChangesAsync(ct);
            return Results.Ok(supplier);
        }).RequirePermission(Permissions.SuppliersEdit);

        group.MapPost("/suppliers/{id:int}/terms", async (int id, TermRequest req, FruviDbContext db, CancellationToken ct) =>
        {
            if (!await db.Suppliers.AnyAsync(s => s.Id == id, ct)) return Results.NotFound();
            if (req.DiscountPct is < 0 or > 100 || req.MinOrder < 0 || req.DeliveryCost < 0 || req.SeparationCost < 0) return Bad("Confira os valores.");
            if (req.ValidFrom.Year < 2000 || req.ValidTo < req.ValidFrom) return Bad("Confira o período.");
            var term = new SupplierTerm
            {
                SupplierId = id, ValidFrom = req.ValidFrom, ValidTo = req.ValidTo, DiscountPct = req.DiscountPct, MinOrder = req.MinOrder,
                DeliveryCost = req.DeliveryCost, SeparationCost = req.SeparationCost, PaymentTerms = req.PaymentTerms?.Trim() ?? "", Note = req.Note?.Trim() ?? ""
            };
            db.SupplierTerms.Add(term);
            await db.SaveChangesAsync(ct);
            return Results.Ok(term);
        }).RequirePermission(Permissions.SuppliersEdit);

        group.MapGet("/suppliers/{id:int}/changes", async (int id, FruviDbContext db, CancellationToken ct) =>
        {
            var name = await db.Suppliers.Where(s => s.Id == id).Select(s => s.Name).FirstOrDefaultAsync(ct);
            var keys = new[] { id.ToString(), "novo: " + name };
            return Results.Ok(await db.AuditEntries.AsNoTracking().Where(a => a.Entity == "Supplier" && keys.Contains(a.EntityId)).OrderByDescending(a => a.Id).Take(100).ToListAsync(ct));
        }).RequirePermission(Permissions.SuppliersView);

        // ---------- tabelas ----------

        group.MapGet("/lists", async (FruviDbContext db, CancellationToken ct) =>
        {
            var lists = await db.PriceLists.AsNoTracking().OrderByDescending(l => l.Id).Take(100).ToListAsync(ct);
            var ids = lists.Select(l => l.Id).ToList();
            var counts = await db.PriceListLines.Where(l => ids.Contains(l.PriceListId)).GroupBy(l => new { l.PriceListId, l.Status })
                .Select(g => new { g.Key.PriceListId, g.Key.Status, Count = g.Count() }).ToListAsync(ct);
            var names = await db.Suppliers.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
            return Results.Ok(lists.Select(l => new
            {
                list = l, supplier = names.GetValueOrDefault(l.SupplierId, ""),
                lines = counts.Where(c => c.PriceListId == l.Id).Sum(c => c.Count),
                approved = counts.Where(c => c.PriceListId == l.Id && c.Status == "approved").Sum(c => c.Count)
            }));
        }).RequirePermission(Permissions.CostsView);

        group.MapPost("/lists", async (ImportRequest req, FruviDbContext db, IConfiguration config, CancellationToken ct) =>
        {
            var header = new PriceListService.Header(req.SupplierId, req.TableDate, req.ValidUntil, req.Scope, req.Note);
            PriceList list;
            if (!string.IsNullOrEmpty(req.DataUrl))
            {
                var comma = req.DataUrl.IndexOf(',');
                var base64 = comma >= 0 ? req.DataUrl[(comma + 1)..] : req.DataUrl;
                if (base64.Length > FileIntake.MaxBytes * 4L / 3 + 8) return Bad("Arquivo acima de 7 MB.");
                byte[] bytes;
                try { bytes = Convert.FromBase64String(base64); }
                catch (FormatException) { return Bad("Arquivo inválido."); }
                var fileName = Path.GetFileName(req.FileName ?? "");
                var read = await FileIntake.ReadAsync(fileName, bytes, config, ct);
                list = await PriceListService.CreateAsync(db, header, read.Source, fileName, bytes, read.ContentType, read.Lines, read.ReadNote, ct);
            }
            else if (req.Lines is { Count: > 0 })
            {
                var lines = req.Lines.Where(l => !string.IsNullOrWhiteSpace(l.Name) && (l.Price > 0 || l.BoxPrice > 0))
                    .Select(l => new ReadLine($"{l.Name};{l.Unit};{l.Price}", l.Name!.Trim(), TableText.Unit(l.Unit), l.Price, l.Content, TableText.Unit(l.ContentUnit), l.BoxPrice, l.BoxContent)).ToList();
                if (lines.Count == 0) return Bad("Preencha ao menos um produto com preço.");
                var content = System.Text.Encoding.UTF8.GetBytes(string.Join('\n', lines.Select(l => $"{l.Name};{l.Unit};{l.Price};{l.BoxPrice};{l.BoxContent}")));
                list = await PriceListService.CreateAsync(db, header, "manual", "", content, "text/plain", lines, "Digitada à mão.", ct);
            }
            else
            {
                if (string.IsNullOrWhiteSpace(req.Text)) return Bad("Cole o texto, escolha um arquivo ou digite os itens.");
                if (req.Text.Length > 300_000) return Bad("Texto grande demais.");
                var lines = TableText.FromText(req.Text);
                if (lines.Count == 0) return Bad("Não achei nenhum produto com preço nesse texto.");
                list = await PriceListService.CreateAsync(db, header, "text", "", System.Text.Encoding.UTF8.GetBytes(req.Text), "text/plain", lines, "Texto colado.", ct);
            }
            return Results.Ok(new { list.Id, list.Version, list.ReadNote });
        }).RequirePermission(Permissions.PriceListsImport).RequirePermission(Permissions.CostsView);

        group.MapGet("/lists/{id:int}", async (int id, FruviDbContext db, CancellationToken ct) =>
        {
            var list = await db.PriceLists.AsNoTracking().FirstOrDefaultAsync(l => l.Id == id, ct);
            if (list is null) return Results.NotFound();
            var rows = await PriceListService.EvaluateAsync(db, list, ct);
            var catalog = await db.Products.AsNoTracking().OrderBy(p => p.Name).ToListAsync(ct);
            var links = await db.SupplierItems.AsNoTracking().Where(i => i.SupplierId == list.SupplierId && !i.Disabled).ToListAsync(ct);
            var impact = await Impact.ForAsync(db, list, rows, ct);
            return Results.Ok(new
            {
                list,
                supplier = await db.Suppliers.AsNoTracking().FirstAsync(s => s.Id == list.SupplierId, ct),
                hasFile = list.FileName.Length > 0,
                rows = rows.Select(r => new
                {
                    r.Line, r.DiscountPct, r.ListPrice, r.NetCost, r.BoxNet, r.BoxContent, r.PreviousList, r.PreviousCost, r.VariationPct, r.Direction,
                    r.CurrentPrice, r.SuggestedPrice, r.MarginPct, r.Flags, r.Approvable, r.AutoSelect, r.Reason,
                    product = r.Product is null ? null : new { r.Product.Id, r.Product.Name, r.Product.Unit, r.Product.ImgKey, r.Product.CustomImageUrl },
                    suggestions = r.Product is null ? PriceListService.Suggest(r.Line, catalog, links).Select(p => new { p.Id, p.Name, p.Unit }) : null
                }),
                reasons = PendingReason.Count(rows),
                missing = await PriceListService.MissingAsync(db, list, ct),
                impact,
                products = catalog.Select(p => new { p.Id, p.Name, p.Unit })
            });
        }).RequirePermission(Permissions.CostsView);

        group.MapPatch("/lists/{id:int}/lines/{lineId:int}", async (int id, int lineId, PriceListService.LineChange req, FruviDbContext db, CancellationToken ct) =>
            Results.Ok(new { version = await PriceListService.ChangeLineAsync(db, id, lineId, req, ct) }))
            .RequirePermission(Permissions.PriceListsImport);

        group.MapPost("/lists/{id:int}/lines", async (int id, int version, ManualLine req, FruviDbContext db, CancellationToken ct) =>
        {
            var list = await db.PriceLists.FirstOrDefaultAsync(l => l.Id == id, ct);
            if (list is null) return Results.NotFound();
            if (list.Status == "cancelled") return Bad("Essa tabela foi cancelada.");
            if (list.Version != version) return Results.Conflict(new { error = "Essa tabela mudou. Recarregue." });
            if (string.IsNullOrWhiteSpace(req.Name) || req.Price is not > 0) return Bad("Informe produto e preço.");
            var number = (await db.PriceListLines.Where(l => l.PriceListId == id).MaxAsync(l => (int?)l.Number, ct) ?? 0) + 1;
            var line = PriceListService.ToLine(new ReadLine(req.Name, req.Name.Trim(), TableText.Unit(req.Unit), req.Price, req.Content, TableText.Unit(req.ContentUnit), req.BoxPrice, req.BoxContent), id, number);
            var links = await db.SupplierItems.AsNoTracking().Where(i => i.SupplierId == list.SupplierId).ToListAsync(ct);
            PriceListService.Associate(line, await db.Products.AsNoTracking().ToListAsync(ct), links);
            db.PriceListLines.Add(line);
            list.Version++;
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { line.Id, list.Version });
        }).RequirePermission(Permissions.PriceListsImport);

        group.MapPost("/lists/{id:int}/skip-box", async (int id, VersionRequest req, FruviDbContext db, CancellationToken ct) =>
            Results.Ok(new { version = await PriceListService.SkipBoxAsync(db, id, req.Version, ct) })).RequirePermission(Permissions.PriceListsImport);

        group.MapPost("/lists/{id:int}/approve", async (int id, ApproveRequest req, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            var result = await PriceListService.ApproveAsync(db, id, req.Version, req.LineIds, Reason(req.Reason, "Tabela do fornecedor aprovada"), ct);
            if (result.Applied > 0) await hub.PublicChangedAsync(new { area = "catalog" }, ct);
            return Results.Ok(result);
        }).RequirePermission(Permissions.CostsApprove);

        group.MapPost("/lists/{id:int}/cancel", async (int id, VersionRequest req, FruviDbContext db, CancellationToken ct) =>
        {
            await PriceListService.CancelAsync(db, id, req.Version, ct);
            return Results.Ok();
        }).RequirePermission(Permissions.PriceListsImport);

        group.MapPost("/lists/{id:int}/revert", async (int id, VersionRequest req, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            if ((req.Reason?.Trim().Length ?? 0) < 3) return Bad("Diga por que está desfazendo.");
            var (reverted, skipped, version) = await PriceListService.RevertAsync(db, id, req.Version, req.Reason!.Trim(), ct);
            if (reverted > 0) await hub.PublicChangedAsync(new { area = "catalog" }, ct);
            return Results.Ok(new { reverted, skipped, version });
        }).RequirePermission(Permissions.CostsApprove);

        group.MapGet("/lists/{id:int}/file", async (int id, HttpContext http, FruviDbContext db, CancellationToken ct) =>
        {
            var file = await db.PriceListFiles.AsNoTracking().FirstOrDefaultAsync(f => f.PriceListId == id, ct);
            if (file is null) return Results.NotFound();
            var name = await db.PriceLists.Where(l => l.Id == id).Select(l => l.FileName).FirstAsync(ct);
            http.Response.Headers.CacheControl = "no-store";
            return Results.File(file.Content, file.ContentType, name.Length > 0 ? name : $"tabela-{id}.txt");
        }).RequirePermission(Permissions.DocumentsView);

        // o pedaço da foto onde está a linha: recorte feito na hora, o original não muda
        group.MapGet("/lists/{id:int}/lines/{lineId:int}/image", async (int id, int lineId, HttpContext http, FruviDbContext db, IConfiguration config, CancellationToken ct) =>
        {
            var box = await db.PriceListLines.AsNoTracking().Where(l => l.Id == lineId && l.PriceListId == id).Select(l => l.Box).FirstOrDefaultAsync(ct);
            if (string.IsNullOrEmpty(box) || !int.TryParse(box.Split(';')[0], out var page)) return Results.NotFound();
            var file = await db.PriceListFiles.AsNoTracking().FirstOrDefaultAsync(f => f.PriceListId == id, ct);
            if (file is null || await FileIntake.PageAsync(file.ContentType, file.Content, page, config, ct) is not { } image || PhotoTable.Crop(image, box) is not { } cut) return Results.NotFound();
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.File(cut, "image/png");
        }).RequirePermission(Permissions.DocumentsView);

        // ---------- nomes aprendidos ----------

        group.MapGet("/suppliers/{id:int}/names", async (int id, FruviDbContext db, CancellationToken ct) =>
        {
            var products = await db.Products.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p, ct);
            return Results.Ok((await db.SupplierItems.AsNoTracking().Where(i => i.SupplierId == id).ToListAsync(ct)).OrderBy(i => i.Label).Select(i => new
            {
                item = i, product = products.GetValueOrDefault(i.ProductId) is { } p ? new { p.Id, p.Name, p.Unit, p.Active } : null
            }));
        }).RequirePermission(Permissions.SuppliersView);

        group.MapPatch("/names/{id:int}", async (int id, NameChange req, FruviDbContext db, CancellationToken ct) =>
            await Orders.OrderTransaction.RunAsync(db, "purchasing", async () =>
            {
                var item = await db.SupplierItems.FirstOrDefaultAsync(i => i.Id == id, ct);
                if (item is null) return Results.NotFound();
                await db.Entry(item).ReloadAsync(ct);
                if (item.Version != req.Version) return Results.Conflict(new { error = "Esse nome mudou enquanto você olhava. Recarregue." });
                if (req.ProductId is { Length: > 0 } product && product != item.ProductId)
                {
                    if (await db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == product, ct) is not { } chosen) return Bad("Produto não encontrado.");
                    item.ProductId = product;
                    item.Factor = PriceListService.Factor(new PriceListLine { Unit = item.Unit, Content = item.Content, ContentUnit = item.ContentUnit }, chosen);
                }
                if (req.Disabled is { } off) item.Disabled = off;
                db.ChangeReason = Reason(req.Reason, "Nome do fornecedor revisado");
                (item.ConfirmedBy, item.ConfirmedAtUtc) = (db.Actor, DateTime.UtcNow);
                item.Version++;
                await db.SaveChangesAsync(ct);
                return Results.Ok(item);
            }, ct)).RequirePermission(Permissions.PriceListsImport);

        // ---------- histórico, comparação e análise ----------

        group.MapGet("/products/{id}/history", async (string id, FruviDbContext db, CancellationToken ct) =>
            Results.Ok(await Insights.HistoryAsync(db, id, ct))).RequirePermission(Permissions.CostsView);

        group.MapGet("/compare", async (string? productId, FruviDbContext db, CancellationToken ct) =>
            Results.Ok(await Insights.CompareAsync(db, productId, ct))).RequirePermission(Permissions.CostsView);

        group.MapGet("/pending", async (FruviDbContext db, CancellationToken ct) =>
            Results.Ok(await Insights.PendingAsync(db, ct))).RequirePermission(Permissions.CostsView);

        group.MapGet("/insights", async (FruviDbContext db, CancellationToken ct) =>
            Results.Ok(await Insights.AnswersAsync(db, ct))).RequirePermission(Permissions.CostsView);

        group.MapPost("/box", (BoxRequest req) =>
        {
            if (req.Demand <= 0 || req.BoxPrice <= 0 || req.BoxContent <= 0 || req.LoosePrice <= 0 || req.DiscountPct is < 0 or > 100) return Bad("Informe demanda, preço da caixa e quanto vem nela.");
            if (req.Demand / req.BoxContent > 100_000) return Bad("Demanda grande demais.");
            return Results.Ok(PurchasingMath.Box(req.Demand, req.LoosePrice is { } p ? PurchasingMath.Net(p, req.DiscountPct) : null,
                PurchasingMath.Net(req.BoxPrice, req.DiscountPct), req.BoxContent, req.UseExcessPct));
        }).RequirePermission(Permissions.CostsView);

        group.MapGet("/policy", async (FruviDbContext db, CancellationToken ct) => Results.Ok(await PriceListService.PolicyAsync(db, ct)))
            .RequirePermission(Permissions.CostsView);

        group.MapPatch("/policy", async (JsonElement body, FruviDbContext db, CancellationToken ct) =>
        {
            if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("version", out var v) || !v.TryGetInt32(out var version)) return Bad("Falta a versão da política.");
            var policy = await db.CommercialPolicies.FirstOrDefaultAsync(ct);
            if (policy is null) db.CommercialPolicies.Add(policy = new CommercialPolicy());
            if (version != policy.Version) return Results.Conflict(new { error = "A política mudou enquanto você editava. Recarregue." });
            if (PurchasingMath.Patch(policy, body) is { } error) return Bad(error);
            policy.Version++;
            policy.UpdatedBy = db.Actor;
            policy.UpdatedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            return Results.Ok(policy);
        }).RequirePermission(Permissions.PricesEdit);

        // ---------- compras planejadas ----------

        group.MapGet("/plans", async (FruviDbContext db, CancellationToken ct) =>
        {
            var plans = await db.PlannedPurchases.AsNoTracking().OrderByDescending(p => p.Id).Take(200).ToListAsync(ct);
            var names = await db.Products.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.Name, ct);
            var suppliers = await db.Suppliers.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
            return Results.Ok(plans.Select(p => new { plan = p, product = names.GetValueOrDefault(p.ProductId, p.ProductId), supplier = suppliers.GetValueOrDefault(p.SupplierId, "") }));
        }).RequirePermission(Permissions.CostsView);

        group.MapPost("/plans", async (PlanRequest req, FruviDbContext db, CancellationToken ct) =>
        {
            if (req.Demand is <= 0 or > 100_000) return Bad("Informe quanto precisa.");
            var quote = (await Insights.QuotesAsync(db, req.ProductId, ct)).FirstOrDefault(q => q.SupplierId == req.SupplierId);
            if (quote is null) return Bad("Esse fornecedor ainda não cotou esse produto.");
            var plan = new PlannedPurchase { SupplierId = req.SupplierId, ProductId = req.ProductId, Demand = req.Demand, CreatedBy = db.Actor };
            object? advice = null;
            if (quote.BoxNet is { } box && quote.BoxContent is { } content)
            {
                var a = PurchasingMath.Box(req.Demand, quote.HasLoose ? quote.NetCost : null, box, content, req.UseExcessPct);
                (plan.Boxes, plan.BoxContent, plan.LooseQty, plan.Estimated, advice) = (a.Boxes, content, a.LooseQty, a.Total, a);
            }
            else (plan.LooseQty, plan.Estimated) = (req.Demand, PurchasingMath.R4(req.Demand * quote.NetCost));
            db.PlannedPurchases.Add(plan);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { plan, advice });
        }).RequirePermission(Permissions.CostsApprove);

        // registra o que foi pago de fato; não mexe no custo aprovado, no estoque nem nos pedidos
        group.MapPost("/plans/{id:int}/bought", async (int id, BoughtRequest req, FruviDbContext db, CancellationToken ct) =>
        {
            if (req.Quantity is <= 0 or > 100_000 || req.Total is <= 0 or > 10_000_000) return Bad("Informe quantidade e total pagos.");
            return await Orders.OrderTransaction.RunAsync(db, "purchasing", async () =>
            {
                var plan = await db.PlannedPurchases.FirstOrDefaultAsync(p => p.Id == id, ct);
                if (plan is null) return Results.NotFound();
                await db.Entry(plan).ReloadAsync(ct);
                if (plan.Status != "planned") return Results.Conflict(new { error = "Essa compra já foi encerrada." });
                (plan.Status, plan.BoughtQty, plan.PaidTotal, plan.DoneAtUtc) = ("bought", req.Quantity, req.Total, DateTime.UtcNow);
                db.ProductCostHistory.Add(new ProductCostHistory
                {
                    ProductId = plan.ProductId, SupplierId = plan.SupplierId, Kind = "purchase", Cost = PurchasingMath.R4(req.Total / req.Quantity),
                    Date = PriceListService.Today, By = db.Actor, Reason = "Compra registrada"
                });
                await db.SaveChangesAsync(ct);
                return Results.Ok(plan);
            }, ct);
        }).RequirePermission(Permissions.CostsApprove);

        group.MapPost("/plans/{id:int}/cancel", async (int id, FruviDbContext db, CancellationToken ct) =>
        {
            var plan = await db.PlannedPurchases.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (plan is null) return Results.NotFound();
            if (plan.Status != "planned") return Results.Conflict(new { error = "Essa compra já foi encerrada." });
            (plan.Status, plan.DoneAtUtc) = ("cancelled", DateTime.UtcNow);
            await db.SaveChangesAsync(ct);
            return Results.Ok(plan);
        }).RequirePermission(Permissions.CostsApprove);

        return app;
    }

    private static string Reason(string? given, string fallback) => string.IsNullOrWhiteSpace(given) ? fallback : given.Trim();
}
