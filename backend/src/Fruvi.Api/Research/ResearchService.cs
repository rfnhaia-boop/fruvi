using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Fruvi.Algorithms.Pricing;
using Fruvi.Api.Endpoints;
using Fruvi.Api.Orders;
using Fruvi.Api.Purchasing;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Research;

public sealed record ResearchOutcome(bool Ok, string Code, string Message, object? Data = null);

/// <summary>
/// Pesquisa de mercado por arquivo. O servidor não chama IA, não abre link e não muda preço:
/// aceitar um achado só cria a referência de mercado que o motor de preço já sabia ler.
/// </summary>
public static class ResearchService
{
    public const string MarketLock = "market-references";
    public const int MaxAttempts = 3;
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(2);
    private static readonly string[] Receives = ["exported", "received", "processing", "review", "partial", "failed"];
    public static readonly string[] Closed = ["done", "rejected", "expired", "cancelled"];
    public static string Lock(string id) => "research:" + id;
    private static DateOnly Today => PriceListService.Today;
    private static ResearchOutcome No(string code, string message) => new(false, code, message);
    public static string NewId(string prefix) => prefix + Convert.ToHexString(RandomNumberGenerator.GetBytes(10)).ToLowerInvariant();
    private static DateOnly LocalDay(DateTime utc) => DateOnly.FromDateTime(utc.AddHours(-3));

    public static async Task<ResearchSettings> SettingsAsync(FruviDbContext db, CancellationToken ct) =>
        await db.ResearchSettings.AsNoTracking().FirstOrDefaultAsync(ct) ?? new ResearchSettings();

    // ---------- criar ----------

    public static async Task<ResearchOutcome> CreateAsync(FruviDbContext db, ResearchSetup s, bool canCosts, CancellationToken ct, string parentId = "")
    {
        var settings = await SettingsAsync(db, ct);
        var model = ResearchSelection.Models.Any(m => m.Key == s.Model) ? s.Model! : "custom";
        var criteria = s.Criteria ?? new ResearchCriteria();
        if (model == "quick" && criteria is { All: false, ProductIds: null or { Count: 0 }, Categories: null or { Count: 0 }, Tags: null or { Count: 0 } }) criteria = new(Tags: ["strategic"]);
        if (model == "opportunity") criteria = criteria with { Tags = [.. ResearchSelection.CostTags] };
        if (model == "full") criteria = new(All: true);
        if (criteria.Tags?.FirstOrDefault(t => !ResearchSelection.Tags.Contains(t)) is { } odd) return No("bad_tag", $"Situação desconhecida: {ResearchContract.Clean(odd, 30)}.");
        if (!canCosts && criteria.Tags?.Any(ResearchSelection.CostTags.Contains) == true) return No("no_costs", "Escolher por custo ou margem exige acesso a custos.");

        int wanted = s.WantedSources ?? settings.WantedSources, min = s.MinIndependent ?? settings.MinIndependent, age = s.MaxAgeDays ?? settings.MaxAgeDays,
            due = s.DueDays ?? settings.DueDays, size = s.BatchSize ?? settings.BatchSize;
        if (Limits(wanted, min, age, due, size) is { } wrong) return No("bad_value", wrong);
        var priority = s.Priority ?? "normal";
        if (priority is not ("low" or "normal" or "high")) return No("bad_value", "Prioridade desconhecida.");
        var region = ResearchContract.Clean(s.Region ?? settings.Region, 80);
        var city = ResearchContract.Clean(s.City ?? settings.City, 60);
        if (region.Length == 0 || city.Length == 0) return No("bad_value", "Informe a região e o município.");
        var stores = string.Join(';', ResearchSelection.Split((s.Establishments ?? settings.Establishments).Replace('\n', ';').Replace(',', ';'), ';')
            .Select(x => ResearchContract.Clean(x, 80)).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(20));

        var chosen = ResearchSelection.Pick(await ResearchSelection.ProductsAsync(db, settings, canCosts, ct), criteria);
        if (chosen.Count == 0)
            return No("empty", model == "quick" ? "Nenhum produto estratégico definido. Marque os estratégicos na lista ou escolha os produtos." : "Nenhum produto ativo nesta escolha.");
        if (model == "quick" && chosen.Count > settings.QuickLimit) return No("too_many", $"A pesquisa rápida vai até {settings.QuickLimit} produtos; você escolheu {chosen.Count}.");

        var ids = chosen.Select(c => c.Id).ToList();
        var products = await db.Products.AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var profiles = await ResearchSelection.ProfilesAsync(db, ct);
        var batches = chosen.OrderBy(c => c.Category).ThenBy(c => c.Name).Chunk(size).ToList();
        var group = batches.Count > 1 ? NewId("rg_") : "";
        var title = ResearchContract.Clean(s.Title, 80) is { Length: > 0 } t ? t : ResearchSelection.Models.First(m => m.Key == model).Label;
        var now = DateTime.UtcNow;
        var made = new List<string>();
        for (var b = 0; b < batches.Count; b++)
        {
            var request = new ResearchRequest
            {
                Id = NewId("rq_"), Title = title, Model = model, Region = region, City = city, Establishments = stores, WantedSources = wanted, MinIndependent = min,
                MaxAgeDays = age, Priority = priority, Responsible = ResearchContract.Clean(s.Responsible, 80) is { Length: > 0 } r ? r : db.Actor.Replace("equipe: ", ""),
                GroupId = group, BatchNo = b + 1, BatchOf = batches.Count, ParentId = parentId, CreatedBy = db.Actor, CreatedAtUtc = now, ExpiresAtUtc = now.AddDays(due)
            };
            db.ResearchRequests.Add(request);
            db.ResearchItems.AddRange(batches[b].Select((p, i) => ResearchSelection.Item(request.Id, i + 1, products[p.Id], profiles.GetValueOrDefault(p.Id))));
            made.Add(request.Id);
        }
        await db.SaveChangesAsync(ct);
        return new(true, "created", made.Count > 1 ? $"{made.Count} lotes criados." : "Pesquisa criada.", new { ids = made, products = chosen.Count });
    }

    public static string? Limits(int wanted, int min, int age, int due, int size) =>
        wanted is < 1 or > 10 ? "Fontes desejadas: de 1 a 10."
        : min < 1 || min > wanted ? "O mínimo de lojas vai de 1 até a quantidade de fontes."
        : age is < 1 or > 60 ? "Validade das referências: de 1 a 60 dias."
        : due is < 1 or > 60 ? "Prazo: de 1 a 60 dias."
        : size is < 1 or > 100 ? "Lote: de 1 a 100 produtos." : null;

    // ---------- arquivo de ida ----------

    public static Task<ResearchOutcome> ExportAsync(FruviDbContext db, string id, CancellationToken ct) => OrderTransaction.RunAsync(db, Lock(id), async () =>
    {
        var r = await FreshAsync(db, id, ct);
        if (r is null) return No("not_found", "Pesquisa não encontrada.");
        if (Closed.Contains(r.Status) || r.ExpiresAtUtc < DateTime.UtcNow) return No("closed", "Essa pesquisa já terminou ou venceu. Crie uma nova.");
        var items = await db.ResearchItems.AsNoTracking().Where(i => i.RequestId == id).OrderBy(i => i.Id).ToListAsync(ct);
        var open = items.Where(i => i.Status == "pending").ToList();
        if (r.Status == "ready") { r.Status = "exported"; r.Version++; }
        r.ExportedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        // depois da primeira volta, o arquivo leva só o que ficou sem resposta
        return new ResearchOutcome(true, "exported", "", ResearchContract.Build(r, open.Count > 0 ? open : items));
    }, ct);

    private static async Task<ResearchRequest?> FreshAsync(FruviDbContext db, string id, CancellationToken ct)
    {
        var r = await db.ResearchRequests.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is not null) await db.Entry(r).ReloadAsync(ct);
        return r;
    }

    // ---------- arquivo de volta ----------

    public static async Task<ResearchOutcome> ReceiveAsync(FruviDbContext db, string id, byte[] file, string userId, CancellationToken ct)
    {
        if (userId.Length == 0) return No("no_user", "Entre com a sua conta para enviar o resultado.");
        var settings = await SettingsAsync(db, ct);
        if (file.Length == 0) return No("empty", "O arquivo está vazio.");
        if (file.Length > settings.MaxFileKb * 1024) return No("too_big", $"O arquivo passa de {settings.MaxFileKb} KB.");
        JsonDocument doc;
        try { doc = JsonDocument.Parse(file.AsMemory(file.AsSpan().StartsWith((byte[])[0xEF, 0xBB, 0xBF]) ? 3 : 0), new JsonDocumentOptions { MaxDepth = 16 }); }
        catch (JsonException) { return No("bad_json", "O arquivo não é um JSON válido. Copie só o bloco JSON da resposta."); }
        using var _ = doc;
        ResultHeader? header;
        string error, hash, payload;
        try { (header, error) = ResearchContract.Header(doc.RootElement); hash = ResearchContract.Hash(doc.RootElement); payload = JsonSerializer.Serialize(doc.RootElement, ResearchContract.Web); }
        catch (Exception e) when (e is InvalidOperationException or JsonException or ArgumentException) { return No("bad_json", "O arquivo tem texto que não dá para ler."); }
        if (header is null) return No("bad_contract", error);
        if (header.RequestId != id) return No("other_request", "Este resultado é de outra pesquisa.");

        return await OrderTransaction.RunAsync(db, Lock(id), async () =>
        {
            var r = await FreshAsync(db, id, ct);
            if (r is null) return No("not_found", "Pesquisa não encontrada.");
            var known = await db.ResearchImports.AsNoTracking().FirstOrDefaultAsync(i => i.RequestId == id && (i.Sha256 == hash || i.ResultId == header.ResultId), ct);
            if (known?.Sha256 == hash) return new ResearchOutcome(true, "duplicate", "Esse resultado já tinha sido enviado. Nada foi repetido.", new { importId = known.Id, known.Status });
            if (known is not null) return No("result_conflict", "Já existe um resultado com esse código e conteúdo diferente. Peça um resultId novo.");
            if (r.Status == "ready") return No("not_exported", "Baixe o pedido ou copie o prompt antes de enviar o resultado.");
            if (!Receives.Contains(r.Status)) return No("closed", "Essa pesquisa já terminou. Crie uma nova.");
            if (r.ExpiresAtUtc < DateTime.UtcNow) return No("expired", "O prazo dessa pesquisa passou. Peça uma nova.");
            if (header.CompletedAt > DateTime.UtcNow.AddHours(24)) return No("bad_date", "A data de conclusão está no futuro.");
            if (LocalDay(header.CompletedAt) < LocalDay(r.CreatedAtUtc).AddDays(-1)) return No("bad_date", "O resultado é mais antigo que o pedido.");
            var import = new ResearchImport
            {
                RequestId = id, ResultId = header.ResultId, Sha256 = hash, DeclaredOrigin = header.Origin, CompletedAtUtc = header.CompletedAt,
                SentBy = db.Actor, SentById = userId, Payload = payload
            };
            db.ResearchImports.Add(import);
            r.Status = "received";
            r.Version++;
            await db.SaveChangesAsync(ct);
            return new ResearchOutcome(true, "received", "Arquivo recebido. A conferência começa agora.", new { importId = import.Id, import.Status });
        }, ct);
    }

    // ---------- conferência (tarefa em segundo plano) ----------

    /// <summary>Pega o próximo arquivo. A tentativa é contada antes de começar; quem pega segura por um tempo curto.</summary>
    public static async Task<(int Id, int Attempt)?> ClaimAsync(FruviDbContext db, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var waiting = await db.ResearchImports.AsNoTracking().Where(i => i.Status == "received" || i.Status == "processing" && (i.LeaseUntilUtc == null || i.LeaseUntilUtc < now))
            .OrderBy(i => i.Id).Select(i => new { i.Id, i.RequestId }).Take(5).ToListAsync(ct);
        foreach (var w in waiting)
        {
            var attempt = await OrderTransaction.RunAsync(db, Lock(w.RequestId), async () =>
            {
                var import = await db.ResearchImports.FirstAsync(i => i.Id == w.Id, ct);
                await db.Entry(import).ReloadAsync(ct);
                if (import.Status != "received" && !(import.Status == "processing" && (import.LeaseUntilUtc is null || import.LeaseUntilUtc < DateTime.UtcNow))) return 0;
                var r = (await FreshAsync(db, w.RequestId, ct))!;
                if (Closed.Contains(r.Status)) { import.Status = "failed"; import.Error = "A pesquisa foi encerrada antes da conferência."; await db.SaveChangesAsync(ct); return 0; }
                if (import.Attempts >= MaxAttempts)
                {
                    (import.Status, import.Error, import.LeaseUntilUtc) = ("failed", import.Error.Length > 0 ? import.Error : "A conferência parou três vezes.", null);
                    await db.SaveChangesAsync(ct);
                    await SettleAsync(db, r, ct);
                    return 0;
                }
                import.Attempts++;
                import.Status = "processing";
                import.LeaseUntilUtc = DateTime.UtcNow + Lease;
                if (r.Status != "processing") { r.Status = "processing"; r.Version++; }
                await db.SaveChangesAsync(ct);
                return import.Attempts;
            }, ct);
            db.ChangeTracker.Clear();
            if (attempt > 0) return (w.Id, attempt);
        }
        return null;
    }

    /// <summary>
    /// Confere o arquivo em lotes, cada um na sua transação. Se cair no meio, a próxima tentativa continua:
    /// o que já entrou é reconhecido pela impressão digital. stopAfter só existe para os testes simularem a queda.
    /// </summary>
    public static async Task<bool> ProcessAsync(FruviDbContext db, int importId, int attempt, CancellationToken ct, int batch = 25, int? stopAfter = null)
    {
        var head = await db.ResearchImports.AsNoTracking().FirstAsync(i => i.Id == importId, ct);
        using var doc = JsonDocument.Parse(head.Payload, new JsonDocumentOptions { MaxDepth = 16 });
        var entries = doc.RootElement.GetProperty("items").EnumerateArray().ToList();
        var notes = new List<object>();
        var answered = new HashSet<string>();
        var done = 0;
        foreach (var chunk in entries.Chunk(batch))
        {
            if (stopAfter is { } s && done++ >= s) return false;
            var (nextNotes, nextAnswered) = (notes, answered);
            var mine = await OrderTransaction.RunAsync(db, Lock(head.RequestId), async () =>
            {
                var import = await db.ResearchImports.FirstAsync(i => i.Id == importId, ct);
                await db.Entry(import).ReloadAsync(ct);
                if (import.Status != "processing" || import.Attempts != attempt) return false; // outra instância assumiu
                var items = await db.ResearchItems.Where(i => i.RequestId == head.RequestId).ToDictionaryAsync(i => i.ItemId, ct);
                var seen = (await db.ResearchFindings.AsNoTracking().Where(f => f.RequestId == head.RequestId).Select(f => f.Fingerprint).ToListAsync(ct)).ToHashSet();
                // cópias: se o banco pedir para repetir a transação, a segunda volta começa do mesmo ponto
                (nextNotes, nextAnswered) = ([.. notes], [.. answered]);
                foreach (var entry in chunk) Reconcile(db, import, items, seen, nextAnswered, nextNotes, entry);
                import.LeaseUntilUtc = DateTime.UtcNow + Lease;
                await db.SaveChangesAsync(ct);
                return true;
            }, ct);
            db.ChangeTracker.Clear();
            if (!mine) return false;
            (notes, answered) = (nextNotes, nextAnswered);
        }
        if (stopAfter is { } limit && done >= limit) return false;

        return await OrderTransaction.RunAsync(db, Lock(head.RequestId), async () =>
        {
            var import = await db.ResearchImports.FirstAsync(i => i.Id == importId, ct);
            await db.Entry(import).ReloadAsync(ct);
            if (import.Status != "processing" || import.Attempts != attempt) return false;
            (import.Status, import.LeaseUntilUtc, import.ProcessedAtUtc, import.Error) = ("done", null, DateTime.UtcNow, "");
            import.NotesJson = JsonSerializer.Serialize(notes.Take(200), ResearchContract.Web);
            await db.SaveChangesAsync(ct);
            var r = (await FreshAsync(db, head.RequestId, ct))!;
            await EvaluateAsync(db, r, ct);
            await SettleAsync(db, r, ct);
            return true;
        }, ct);
    }

    private static void Reconcile(FruviDbContext db, ResearchImport import, Dictionary<string, ResearchItem> items, HashSet<string> seen, HashSet<string> answered, List<object> notes, JsonElement entry)
    {
        var code = ResearchContract.Str(entry, "itemId", 40);
        void Note(string text) => notes.Add(new { itemId = code, text });
        if (!items.TryGetValue(code, out var item)) { Note("Produto que não estava no pedido: recusado."); return; }
        if (!answered.Add(code)) { Note("Produto repetido no arquivo: valeu a primeira resposta."); return; }
        var status = ResearchContract.Str(entry, "status", 20).ToLowerInvariant();
        if (status is not ("found" or "not_found" or "blocked" or "ambiguous")) { Note("Situação desconhecida: o produto ficou sem resposta."); return; }
        var list = entry.TryGetProperty("findings", out var raw) && raw.ValueKind == JsonValueKind.Array ? raw.EnumerateArray().ToList() : [];
        if (status is "found" && list.Count == 0) { Note("Disse que achou, mas não trouxe preço: o produto ficou sem resposta."); return; }
        if (status is "not_found" or "blocked" && list.Count > 0) { Note("Disse que não achou, mas trouxe preço: marcado como duvidoso."); status = "ambiguous"; }
        if (list.Count > ResearchContract.MaxFindingsPerItem) { Note($"Mais de {ResearchContract.MaxFindingsPerItem} preços: os demais foram ignorados."); list = list[..ResearchContract.MaxFindingsPerItem]; }

        // resposta melhor vale; "não achei" num segundo arquivo não apaga o que já foi achado
        if (item.Status is "pending" or "not_found" or "blocked" || status == "found") item.Status = status;
        var reason = ResearchContract.Str(entry, "reason", 200);
        if (reason.Length > 0) item.Reason = reason;
        foreach (var one in list)
        {
            if (one.ValueKind != JsonValueKind.Object) { Note("Preço em formato que não dá para ler."); continue; }
            var f = ResearchContract.Finding(one, Today);
            f.Fingerprint = ResearchContract.Sha(string.Join('|', code, ResearchQuality.Plain(f.Establishment), ResearchQuality.Plain(f.ProductName), f.Unit, Dec(f.Quantity), f.Packaging,
                Dec(f.NormalPrice), Dec(f.PromoPrice), f.CollectedOn?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), f.Status == "invalid" ? f.Fingerprint : ""));
            if (!seen.Add(f.Fingerprint)) continue;
            (f.RequestId, f.ImportId, f.ItemId, f.ProductId) = (import.RequestId, import.Id, code, item.ProductId);
            db.ResearchFindings.Add(f);
        }
        static string Dec(decimal? d) => d?.ToString("0.####", CultureInfo.InvariantCulture) ?? "-";
    }

    /// <summary>Recalcula nota e avisos dos achados que esperam decisão. Chamar dentro da trava da pesquisa.</summary>
    public static async Task EvaluateAsync(FruviDbContext db, ResearchRequest r, CancellationToken ct, string? onlyItem = null)
    {
        var settings = await SettingsAsync(db, ct);
        var policy = await PriceListService.PolicyAsync(db, ct);
        var items = await db.ResearchItems.AsNoTracking().Where(i => i.RequestId == r.Id && (onlyItem == null || i.ItemId == onlyItem)).ToListAsync(ct);
        var findings = await db.ResearchFindings.Where(f => f.RequestId == r.Id).ToListAsync(ct);
        var ids = items.Select(i => i.ProductId).ToList();
        var products = await db.Products.AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var own = findings.Where(f => f.MarketReferenceId is not null).Select(f => f.MarketReferenceId!.Value).ToHashSet();
        var references = (await db.MarketReferences.AsNoTracking().Where(m => m.Active && ids.Contains(m.ProductId)).ToListAsync(ct)).Where(m => !own.Contains(m.Id)).ToList();
        foreach (var item in items)
        {
            if (!products.TryGetValue(item.ProductId, out var product)) continue;
            var known = MarketPriceComparison.Compare(product, references, Today, policy.MarketValidityDays).Items.Where(i => i.Comparable)
                .GroupBy(i => ResearchQuality.StoreKey(i.Establishment, r.City)).ToDictionary(g => g.Key, g => g.First().PricePerUnit!.Value);
            ResearchQuality.Evaluate(product, item, findings.Where(f => f.ItemId == item.ItemId).ToList(), known, r, settings.LowRatio, settings.HighRatio, Today,
                parts => JsonSerializer.Serialize(parts, ResearchContract.Web));
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Situação da pesquisa a partir do que já foi respondido e decidido.</summary>
    public static async Task SettleAsync(FruviDbContext db, ResearchRequest r, CancellationToken ct)
    {
        if (r.Status is "cancelled" or "expired") return;
        var items = await db.ResearchItems.AsNoTracking().Where(i => i.RequestId == r.Id).Select(i => i.Status).ToListAsync(ct);
        var findings = await db.ResearchFindings.AsNoTracking().Where(f => f.RequestId == r.Id).Select(f => f.Status).ToListAsync(ct);
        var imports = await db.ResearchImports.AsNoTracking().Where(i => i.RequestId == r.Id).OrderBy(i => i.Id).Select(i => i.Status).ToListAsync(ct);
        var next = imports.Any(s => s is "received" or "processing") ? "processing"
            : findings.Contains("pending") ? "review"
            : items.All(s => s == "pending") && findings.Count == 0 ? imports.LastOrDefault() == "failed" ? "failed" : "exported"
            : items.Contains("pending") ? "partial"
            : findings.Count == 0 || findings.Contains("accepted") ? "done" : "rejected";
        if (next == r.Status) return;
        r.Status = next;
        r.Version++;
        r.FinishedAtUtc = Closed.Contains(next) ? DateTime.UtcNow : null;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Uma volta da tarefa: vence o que passou do prazo e confere os arquivos que esperam.</summary>
    public static async Task<int> SweepAsync(FruviDbContext db, ILogger log, CancellationToken ct)
    {
        if ((await SettingsAsync(db, ct)).Paused) return 0;
        var now = DateTime.UtcNow;
        foreach (var id in await db.ResearchRequests.AsNoTracking().Where(r => (r.Status == "ready" || r.Status == "exported" || r.Status == "failed") && r.ExpiresAtUtc < now).Select(r => r.Id).Take(50).ToListAsync(ct))
            await OrderTransaction.RunAsync(db, Lock(id), async () =>
            {
                var r = (await FreshAsync(db, id, ct))!;
                if (r.Status is not ("ready" or "exported" or "failed")) return false;
                (r.Status, r.FinishedAtUtc) = ("expired", DateTime.UtcNow);
                r.Version++;
                await db.SaveChangesAsync(ct);
                return true;
            }, ct);
        db.ChangeTracker.Clear();

        var count = 0;
        while (await ClaimAsync(db, ct) is { } claim)
        {
            try { if (await ProcessAsync(db, claim.Id, claim.Attempt, ct)) count++; }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Falha ao conferir o resultado de pesquisa {Import} (tentativa {Attempt}).", claim.Id, claim.Attempt);
                db.ChangeTracker.Clear();
                // espera um pouco antes da próxima tentativa
                await db.ResearchImports.Where(i => i.Id == claim.Id && i.Attempts == claim.Attempt && i.Status == "processing")
                    .ExecuteUpdateAsync(u => u.SetProperty(i => i.LeaseUntilUtc, DateTime.UtcNow.AddSeconds(15)).SetProperty(i => i.Error, "A conferência falhou e será tentada de novo."), ct);
            }
            db.ChangeTracker.Clear();
        }
        return count;
    }

    // ---------- decisão da pessoa ----------

    public sealed record DecideRequest(List<int>? Ids, string? Action, string? Note, bool Confirm = false);
    public sealed record DecideResult(int Id, bool Ok, string Code, string Message);

    /// <summary>Aceita, recusa ou desfaz. Em lote só passa o que não tem aviso; com aviso é um a um, confirmando.</summary>
    public static async Task<ResearchOutcome> DecideAsync(FruviDbContext db, string id, DecideRequest req, CancellationToken ct)
    {
        if (req.Ids is not { Count: > 0 and <= 200 }) return No("empty", "Escolha os preços.");
        if (req.Action is not ("accept" or "reject" or "undo")) return No("bad_action", "Ação desconhecida.");
        var note = Redact.Text(ResearchContract.Clean(req.Note, 200));
        return await OrderTransaction.RunAsync(db, MarketLock, () => OrderTransaction.RunAsync(db, Lock(id), async () =>
        {
            var r = await FreshAsync(db, id, ct);
            if (r is null) return No("not_found", "Pesquisa não encontrada.");
            if (r.Status is "cancelled" or "expired") return No("closed", "Essa pesquisa foi encerrada.");
            var ids = req.Ids.Distinct().ToList();
            var findings = await db.ResearchFindings.Where(f => f.RequestId == id && ids.Contains(f.Id)).ToDictionaryAsync(f => f.Id, ct);
            foreach (var f in findings.Values) await db.Entry(f).ReloadAsync(ct);
            var results = new List<DecideResult>();
            foreach (var one in ids)
            {
                if (!findings.TryGetValue(one, out var f)) { results.Add(new(one, false, "not_found", "Preço não encontrado nesta pesquisa.")); continue; }
                results.Add(req.Action switch
                {
                    "accept" => await AcceptAsync(db, r, f, note, ids.Count == 1 && req.Confirm, ct),
                    "reject" => Reject(db, f, note),
                    _ => await UndoAsync(db, f, note, ct)
                });
            }
            await db.SaveChangesAsync(ct);
            await EvaluateAsync(db, r, ct);
            await SettleAsync(db, r, ct);
            var ok = results.Count(x => x.Ok);
            return new ResearchOutcome(ok > 0, ok > 0 ? "decided" : results[0].Code, ok == results.Count ? $"{ok} registrado(s)." : results.First(x => !x.Ok).Message, new { results, status = r.Status });
        }, ct), ct);
    }

    private static void Stamp(FruviDbContext db, ResearchFinding f, string status, string note)
    {
        (f.Status, f.DecidedBy, f.DecidedAtUtc, f.DecisionNote) = (status, db.Actor, DateTime.UtcNow, note);
        f.Version++;
    }

    private static DecideResult Reject(FruviDbContext db, ResearchFinding f, string note)
    {
        if (f.Status == "rejected") return new(f.Id, true, "already", "Já estava recusado.");
        if (f.Status is not ("pending" or "invalid")) return new(f.Id, false, "wrong_status", "Desfaça o aceite antes de recusar.");
        Stamp(db, f, "rejected", note);
        return new(f.Id, true, "rejected", "Recusado.");
    }

    private static async Task<DecideResult> AcceptAsync(FruviDbContext db, ResearchRequest r, ResearchFinding f, string note, bool confirm, CancellationToken ct)
    {
        if (f.Status == "accepted") return new(f.Id, true, "already", "Já estava aceito.");
        if (f.Status == "invalid") return new(f.Id, false, "invalid", $"Precisa corrigir antes: {f.Problem}.");
        if (f.Status != "pending") return new(f.Id, false, "wrong_status", "Esse preço já foi decidido.");
        if (ResearchQuality.Problem(f, Today) is { } problem) return new(f.Id, false, "invalid", $"Precisa corrigir antes: {problem}.");
        if (f.Flags.Length > 0 && !confirm) return new(f.Id, false, "needs_review", "Tem aviso: confira este preço sozinho e confirme.");

        var item = await db.ResearchItems.AsNoTracking().FirstAsync(i => i.RequestId == r.Id && i.ItemId == f.ItemId, ct);
        var product = await db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == f.ProductId, ct);
        if (product is null) return new(f.Id, false, "no_product", "O produto não existe mais.");
        var active = await db.MarketReferences.Where(m => m.Active && m.ProductId == f.ProductId).ToListAsync(ct);
        var siblings = await db.ResearchFindings.AsNoTracking().Where(x => x.RequestId == r.Id && x.ItemId == f.ItemId && x.Status == "accepted" && x.Id != f.Id).ToListAsync(ct);

        // a mesma loja escrita de outro jeito entra com o nome que já existe: o motor conta uma vez só
        var key = ResearchQuality.StoreKey(f.Establishment, r.City);
        var store = active.FirstOrDefault(m => ResearchQuality.StoreKey(m.Establishment, r.City) == key)?.Establishment;
        if (store is null && ResearchQuality.Official.Contains(f.SourceType))
        {
            var twin = siblings.FirstOrDefault(x => ResearchQuality.Official.Contains(x.SourceType) && ResearchQuality.Host(x.SourceUrl) == ResearchQuality.Host(f.SourceUrl));
            store = twin is null ? null : active.FirstOrDefault(m => m.Id == twin.MarketReferenceId)?.Establishment;
        }
        // variedade igual à da ficha não deve fazer o motor achar que é outro produto
        var variety = ResearchQuality.Plain(f.Variety) == ResearchQuality.Plain(item.Variety) ? "" : f.Variety;
        var limit = f.CollectedOn!.Value.AddDays(r.MaxAgeDays);
        var reference = new MarketReference();
        var error = PricingEndpoints.Fill(reference, new PricingEndpoints.MarketRequest(null, store ?? f.Establishment, f.Region, f.ProductId, f.ProductName, variety, f.Classification, f.Unit, f.Quantity,
            f.Packaging, f.Wholesale, f.NormalPrice, f.PromoPrice, f.PromoCondition.Length > 0 ? f.PromoCondition : f.ConditionType == "none" ? "" : ConditionName(f.ConditionType),
            f.CollectedOn, f.ValidUntil < limit ? f.ValidUntil : limit, $"pesquisa {r.Id} · {SourceName(f.SourceType)}", f.SourceUrl, f.Grade), [f.ProductId], db.Actor);
        if (error is not null) return new(f.Id, false, "invalid", $"Precisa corrigir antes: {error}.");

        var print = MarketFingerprint.Of(reference);
        var same = active.FirstOrDefault(m => MarketFingerprint.Of(m) == print);
        if (same is null) { db.MarketReferences.Add(reference); await db.SaveChangesAsync(ct); }
        (f.MarketReferenceId, f.CreatedReference) = ((same ?? reference).Id, same is null);
        Stamp(db, f, "accepted", note);
        await db.SaveChangesAsync(ct);
        return new(f.Id, true, same is null ? "accepted" : "linked", same is null ? "Aceito." : "Aceito: essa referência já existia.");
    }

    public static string SourceName(string type) => type switch
    { "store_site" => "site do mercado", "public_catalog" => "catálogo público", "flyer" => "encarte", "store_app" => "aplicativo do mercado", _ => "fonte secundária" };
    private static string ConditionName(string type) => type switch { "club" => "clube", "min_purchase" => "compra mínima", "payment" => "forma de pagamento", _ => "com condição" };

    private static async Task<DecideResult> UndoAsync(FruviDbContext db, ResearchFinding f, string note, CancellationToken ct)
    {
        if (f.Status == "pending") return new(f.Id, true, "already", "Já estava sem decisão.");
        if (f.Status == "invalid") return new(f.Id, false, "wrong_status", "Não há decisão para desfazer.");
        if (f is { Status: "accepted", MarketReferenceId: { } refId })
        {
            var heir = await db.ResearchFindings.FirstOrDefaultAsync(x => x.MarketReferenceId == refId && x.Id != f.Id && x.Status == "accepted", ct);
            if (f.CreatedReference && heir is null && await db.MarketReferences.FirstOrDefaultAsync(m => m.Id == refId, ct) is { } reference) reference.Active = false;
            else if (f.CreatedReference && heir is not null) heir.CreatedReference = true; // outro achado usa a mesma referência: ela fica
            (f.MarketReferenceId, f.CreatedReference) = (null, false);
        }
        var back = ResearchQuality.Problem(f, Today);
        f.Problem = back ?? "";
        Stamp(db, f, back is null ? "pending" : "invalid", note);
        await db.SaveChangesAsync(ct);
        return new(f.Id, true, "undone", "Decisão desfeita.");
    }

    // ---------- correção ----------

    public sealed record CorrectRequest(int? Version, string? Establishment, string? Region, string? ProductName, string? Variety, string? Classification, string? Unit, decimal? Quantity, string? Packaging,
        bool? Wholesale, decimal? NormalPrice, decimal? PromoPrice, string? ConditionType, string? PromoCondition, DateOnly? CollectedOn, DateOnly? ValidUntil, string? SourceUrl, string? SourceType, string? Evidence,
        string? Reason, List<string>? Clear);

    public static Task<ResearchOutcome> CorrectAsync(FruviDbContext db, string id, int findingId, CorrectRequest c, CancellationToken ct) => OrderTransaction.RunAsync(db, Lock(id), async () =>
    {
        var r = await FreshAsync(db, id, ct);
        var f = await db.ResearchFindings.FirstOrDefaultAsync(x => x.Id == findingId && x.RequestId == id, ct);
        if (r is null || f is null) return No("not_found", "Preço não encontrado.");
        await db.Entry(f).ReloadAsync(ct);
        if (r.Status is "cancelled" or "expired") return No("closed", "Essa pesquisa foi encerrada.");
        if (f.Status is not ("pending" or "invalid")) return No("wrong_status", "Desfaça a decisão antes de corrigir.");
        if (c.Version is { } v && v != f.Version) return No("changed", "Outra pessoa mexeu neste preço. Recarregue.");
        var reason = Redact.Text(ResearchContract.Clean(c.Reason, 200));
        if (reason.Length == 0) return No("no_reason", "Diga o motivo da correção.");

        var before = Values(f);
        string Pick(string? value, string now, int max) => value is null ? now : ResearchContract.Clean(value, max);
        (f.Establishment, f.Region, f.ProductName, f.Variety) = (Pick(c.Establishment, f.Establishment, 120), Pick(c.Region, f.Region, 80), Pick(c.ProductName, f.ProductName, 120), Pick(c.Variety, f.Variety, 60));
        (f.Classification, f.Unit, f.Packaging) = (Pick(c.Classification, f.Classification, 20), Pick(c.Unit, f.Unit, 10), Pick(c.Packaging, f.Packaging, 20));
        (f.Quantity, f.Wholesale, f.NormalPrice, f.PromoPrice) = (c.Quantity ?? f.Quantity, c.Wholesale ?? f.Wholesale, c.NormalPrice ?? f.NormalPrice, c.PromoPrice ?? f.PromoPrice);
        (f.CollectedOn, f.ValidUntil) = (c.CollectedOn ?? f.CollectedOn, c.ValidUntil ?? f.ValidUntil);
        (f.SourceUrl, f.Evidence, f.PromoCondition) = (Pick(c.SourceUrl, f.SourceUrl, 1000), Pick(c.Evidence, f.Evidence, 400), Pick(c.PromoCondition, f.PromoCondition, 120));
        if (c.SourceType is not null) { if (!ResearchQuality.SourceTypes.Contains(c.SourceType)) return No("bad_value", "Tipo de fonte desconhecido."); f.SourceType = c.SourceType; }
        if (c.ConditionType is not null) { if (!ResearchQuality.Conditions.Contains(c.ConditionType)) return No("bad_value", "Condição desconhecida."); f.ConditionType = c.ConditionType; }
        foreach (var field in c.Clear ?? [])
            switch (field) { case "normalPrice": f.NormalPrice = null; break; case "promoPrice": f.PromoPrice = null; break; case "validUntil": f.ValidUntil = null; break; }
        foreach (var price in new[] { f.NormalPrice, f.PromoPrice })
            if (price is { } n && decimal.Round(n, 2) != n) return No("bad_value", "Preço com no máximo duas casas.");

        var changes = Values(f).Where(x => before[x.Key] != x.Value).Select(x => new { field = x.Key, from = before[x.Key], to = x.Value, by = db.Actor, atUtc = DateTime.UtcNow, reason }).ToList();
        if (changes.Count == 0) return No("no_change", "Nada mudou.");
        var all = JsonSerializer.Deserialize<List<JsonElement>>(f.CorrectionsJson, ResearchContract.Web) ?? [];
        all.AddRange(changes.Select(x => JsonSerializer.SerializeToElement(x, ResearchContract.Web)));
        f.CorrectionsJson = JsonSerializer.Serialize(all, ResearchContract.Web);
        f.Problem = ResearchQuality.Problem(f, Today) ?? "";
        f.Status = f.Problem.Length > 0 ? "invalid" : "pending";
        f.Version++;
        db.ChangeReason = reason;
        await db.SaveChangesAsync(ct);
        await EvaluateAsync(db, r, ct);
        await SettleAsync(db, r, ct);
        return new ResearchOutcome(true, f.Status, f.Problem.Length > 0 ? $"Salvo, mas ainda falta: {f.Problem}." : "Correção salva.");
    }, ct);

    private static Dictionary<string, string> Values(ResearchFinding f) => new()
    {
        ["establishment"] = f.Establishment, ["region"] = f.Region, ["productName"] = f.ProductName, ["variety"] = f.Variety, ["classification"] = f.Classification, ["unit"] = f.Unit,
        ["quantity"] = f.Quantity?.ToString("0.####", CultureInfo.InvariantCulture) ?? "", ["packaging"] = f.Packaging, ["wholesale"] = f.Wholesale ? "sim" : "não",
        ["normalPrice"] = f.NormalPrice?.ToString("0.00", CultureInfo.InvariantCulture) ?? "", ["promoPrice"] = f.PromoPrice?.ToString("0.00", CultureInfo.InvariantCulture) ?? "",
        ["conditionType"] = f.ConditionType, ["promoCondition"] = f.PromoCondition, ["collectedOn"] = f.CollectedOn?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
        ["validUntil"] = f.ValidUntil?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "", ["sourceUrl"] = f.SourceUrl, ["sourceType"] = f.SourceType, ["evidence"] = f.Evidence
    };

    // ---------- fim ----------

    public static Task<ResearchOutcome> FinishAsync(FruviDbContext db, string id, bool cancel, string? note, CancellationToken ct) => OrderTransaction.RunAsync(db, Lock(id), async () =>
    {
        var r = await FreshAsync(db, id, ct);
        if (r is null) return No("not_found", "Pesquisa não encontrada.");
        if (cancel && r.Status == "cancelled") return new ResearchOutcome(true, "already", "Já estava cancelada.");
        if (Closed.Contains(r.Status)) return No("closed", "Essa pesquisa já terminou.");
        var accepted = await db.ResearchFindings.AnyAsync(f => f.RequestId == id && f.Status == "accepted", ct);
        if (cancel && accepted) return No("has_accepted", "Já tem preço aceito: encerre em vez de cancelar.");
        if (!cancel && r.Status != "partial") return No("wrong_status", r.Status == "review" ? "Decida os preços que esperam conferência antes de encerrar." : "Só dá para encerrar uma pesquisa respondida em parte.");
        (r.Status, r.FinishedAtUtc) = (cancel ? "cancelled" : accepted ? "done" : "rejected", DateTime.UtcNow);
        r.Version++;
        db.ChangeReason = ResearchContract.Clean(note, 200);
        await db.SaveChangesAsync(ct);
        return new ResearchOutcome(true, r.Status, cancel ? "Pesquisa cancelada." : "Pesquisa encerrada.");
    }, ct);

    /// <summary>Nova tentativa só com o que ficou sem preço aceito (ou com os produtos escolhidos).</summary>
    public static async Task<ResearchOutcome> AgainAsync(FruviDbContext db, string id, List<string>? itemIds, bool canCosts, CancellationToken ct)
    {
        var r = await db.ResearchRequests.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return No("not_found", "Pesquisa não encontrada.");
        var items = await db.ResearchItems.AsNoTracking().Where(i => i.RequestId == id).ToListAsync(ct);
        var solved = (await db.ResearchFindings.AsNoTracking().Where(f => f.RequestId == id && f.Status == "accepted").Select(f => f.ItemId).ToListAsync(ct)).ToHashSet();
        var ids = items.Where(i => itemIds is { Count: > 0 } ? itemIds.Contains(i.ItemId) : !solved.Contains(i.ItemId)).Select(i => i.ProductId).ToList();
        if (ids.Count == 0) return No("empty", "Todos os produtos dessa pesquisa já têm preço aceito.");
        var settings = await SettingsAsync(db, ct);
        return await CreateAsync(db, new ResearchSetup(r.Title, "custom", new(ProductIds: ids), r.Region, r.City, r.Establishments, r.WantedSources, r.MinIndependent, r.MaxAgeDays,
            settings.DueDays, r.Priority, r.Responsible, 100), canCosts, ct, id);
    }
}
