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
/// Em produção cria só o admin, e exige SEED_ADMIN_EMAIL e SEED_ADMIN_PASSWORD forte (nada de senha no log).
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
        public int MinPortionG { get; set; }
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

    private const string AdminSetupHint =
        "Produção exige um administrador próprio: defina SEED_ADMIN_EMAIL e SEED_ADMIN_PASSWORD " +
        "(12 caracteres ou mais, com letra e número, diferente da senha de demonstração).";

    public static bool IsProductionAdminPassword(string? password) =>
        password is { Length: >= 12 }
        && password.Any(char.IsLetter) && password.Any(char.IsDigit)
        && !password.Contains(DevDemoPassword, StringComparison.OrdinalIgnoreCase)
        && !password.StartsWith("TROQUE", StringComparison.OrdinalIgnoreCase);

    /// <summary>Em produção nenhum administrador pode entrar com a senha de demonstração.</summary>
    private static async Task ProtectProductionAdminsAsync(FruviDbContext db, FruviSeedOptions opts, ILogger? log, CancellationToken ct)
    {
        var admins = await db.UserProfiles.Where(u => u.Role == "admin").ToListAsync(ct);
        foreach (var admin in admins.Where(a => !string.IsNullOrEmpty(a.PasswordHash) && PasswordHasher.Verify(DevDemoPassword, a.PasswordHash)))
        {
            if (admin.Id != "user-rafael")
            {
                admin.PasswordHash = string.Empty; // entra de novo só por "esqueci a senha" ou Google
                admin.TokenVersion++;
                log?.LogWarning("Senha de demonstração desativada no administrador {UserId}.", admin.Id);
                continue;
            }
            if (!IsProductionAdminPassword(opts.AdminPassword)) throw new InvalidOperationException(AdminSetupHint);
            admin.PasswordHash = PasswordHasher.Hash(opts.AdminPassword!);
            admin.TokenVersion++;
            log?.LogWarning("Senha de demonstração do administrador substituída pela de SEED_ADMIN_PASSWORD.");
        }
    }

    public static async Task SeedAsync(FruviDbContext db, FruviSeedOptions opts, ILogger? log = null, CancellationToken ct = default)
    {
        // Esquema: migrations (ou a atualização antiga, uma vez, em banco anterior a elas). Ver SchemaManager.
        var (hadFirstOrderOnly, hadPromoFirstOnly, hadAllowEarly) = await SchemaManager.PrepareAsync(db, log, ct);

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

        await HouseRules.ApplyAsync(db, log, ct);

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
            if (opts.IsDevelopment)
            {
                if (string.IsNullOrWhiteSpace(password)) password = DevDemoPassword;
            }
            else if (string.IsNullOrWhiteSpace(opts.AdminEmail) || !IsProductionAdminPassword(password))
            {
                // Nada de senha gerada: ela ficaria gravada no log do servidor.
                throw new InvalidOperationException(AdminSetupHint);
            }

            db.UserProfiles.Add(new UserProfile
            {
                Id = "user-rafael",
                Name = "Rafael",
                Email = adminEmail,
                Phone = opts.IsDevelopment ? "(11) 98421-3310" : string.Empty,
                Cpf = string.Empty,
                Role = "admin",
                PasswordHash = PasswordHasher.Hash(password!),
                QuizEstilo = "tropicais",
                QuizPonto = "hoje",
                QuizMomento = "noite"
            });

            if (opts.IsDevelopment)
            {
                db.UserAddresses.Add(new UserAddress { Id = "addr-1", UserId = "user-rafael", Label = "Casa", Street = "R. Lauro Nalini, 76", Complement = "Portaria · Condomínio", Neighborhood = "Jundiaí · SP", IsDefault = true });
                db.UserPaymentMethods.Add(new UserPaymentMethod { Id = "pay-1", UserId = "user-rafael", Kind = "pix", Label = "Pix instantâneo", Subtitle = "Aprovação imediata", IsDefault = true });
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
            if (opts.IsDevelopment)
            {
                if (admin is not null && string.IsNullOrWhiteSpace(admin.PasswordHash))
                {
                    admin.Role = "admin";
                    admin.PasswordHash = PasswordHasher.Hash(string.IsNullOrWhiteSpace(opts.AdminPassword) ? DevDemoPassword : opts.AdminPassword);
                }
            }
            else
            {
                await ProtectProductionAdminsAsync(db, opts, log, ct);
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

    internal static async Task<bool> ColumnExistsAsync(FruviDbContext db, string table, string column, bool isPg, CancellationToken ct)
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
            MinPortionG = d.MinPortionG,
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
