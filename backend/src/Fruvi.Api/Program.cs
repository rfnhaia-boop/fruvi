using System.IO.Compression;
using System.Security.Claims;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Fruvi.Algorithms;
using Fruvi.Api.Auth;
using Fruvi.Api.Endpoints;
using Fruvi.Api.Hubs;
using Fruvi.Api.Payments;
using Fruvi.Api.Security;
using Fruvi.Infrastructure;
using Fruvi.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.OpenApi.Models;

var builder = WebApplication.CreateBuilder(args);
var isDev = builder.Environment.IsDevelopment();

// Fail-fast: produção nunca sobe com segredo fraco/padrão.
if (!isDev)
{
    var jwtSecret = builder.Configuration["Auth:JwtSecret"];
    if (string.IsNullOrWhiteSpace(jwtSecret) || jwtSecret.Length < JwtTokenService.MinSecretLength || jwtSecret.StartsWith("TROQUE", StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException($"Defina JWT_SECRET (Auth:JwtSecret) com no mínimo {JwtTokenService.MinSecretLength} caracteres aleatórios antes de subir em produção.");
    // sem o endereço do Postgres a loja subiria com um banco novo e vazio dentro do contêiner, e os pedidos sumiriam no próximo deploy
    if (string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString("Postgres")) && !builder.Configuration.GetValue("Storage:AllowSqlite", false))
        throw new InvalidOperationException("Defina ConnectionStrings__Postgres antes de subir em produção.");
}

// Atrás de nginx/Caddy: usa o IP real do cliente (rate limit) e o https original. Só ligue se a API NÃO estiver exposta direto.
var trustForwarded = string.Equals(builder.Configuration["Security:TrustForwardedHeaders"], "true", StringComparison.OrdinalIgnoreCase);
if (trustForwarded)
{
    builder.Services.Configure<ForwardedHeadersOptions>(opt =>
    {
        opt.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        opt.KnownNetworks.Clear();
        opt.KnownProxies.Clear();
        opt.ForwardLimit = 1;
    });
}

// Kestrel hardening: hide server banner, bound payload size & header timeouts (anti-DoS / anti-Slowloris)
builder.WebHost.ConfigureKestrel(k =>
{
    k.AddServerHeader = false;
    k.Limits.MaxRequestBodySize = 15 * 1024 * 1024; // 15 MB hard ceiling
    k.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(15);
    k.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(60);
});

builder.Services.ConfigureHttpJsonOptions(opt =>
{
    opt.SerializerOptions.ReferenceHandler = ReferenceHandler.IgnoreCycles;
    opt.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
});

// High-speed Brotli + Gzip compression (shrinks HTML + JSON payloads by ~70% over the wire)
builder.Services.AddResponseCompression(opt =>
{
    opt.EnableForHttps = true;
    opt.Providers.Add<BrotliCompressionProvider>();
    opt.Providers.Add<GzipCompressionProvider>();
    opt.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(
        ["text/html", "application/json", "application/javascript", "text/css", "image/svg+xml"]);
});
builder.Services.Configure<BrotliCompressionProviderOptions>(opt => opt.Level = CompressionLevel.Fastest);
builder.Services.Configure<GzipCompressionProviderOptions>(opt => opt.Level = CompressionLevel.Fastest);

// Native ASP.NET Core 8 Rate Limiting (DDoS + brute-force shield)
builder.Services.AddRateLimiter(opt =>
{
    opt.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    opt.OnRejected = async (ctx, ct) =>
    {
        ctx.HttpContext.Response.Headers["Retry-After"] = "60";
        await ctx.HttpContext.Response.WriteAsJsonAsync(new
        {
            error = "Muitas requisições em pouco tempo. Aguarde alguns segundos e tente novamente.",
            requestId = ctx.HttpContext.TraceIdentifier
        }, ct);
    };

    // Global per-IP limiter: 240 req/min
    opt.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(httpCtx =>
    {
        // foto, página e estilo não contam: quem divide a internet (wi-fi, 4G) ficava sem as fotos da loja
        if (!httpCtx.Request.Path.StartsWithSegments("/api") && !httpCtx.Request.Path.StartsWithSegments("/hubs"))
            return RateLimitPartition.GetNoLimiter("arquivos");
        var ip = httpCtx.Connection.RemoteIpAddress?.ToString() ?? "local";
        return RateLimitPartition.GetFixedWindowLimiter(ip, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 240,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 8,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst
        });
    });

    // Coleta de eventos (M2): 120 lotes/min por IP
    opt.AddPolicy("events", httpCtx =>
    {
        var ip = httpCtx.Connection.RemoteIpAddress?.ToString() ?? "local";
        return RateLimitPartition.GetFixedWindowLimiter($"events:{ip}", _ => new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
    });

    // Criar cobranca: 30/min por IP (separado do login, para um nao travar o outro)
    opt.AddPolicy("pay", httpCtx =>
    {
        var ip = httpCtx.Connection.RemoteIpAddress?.ToString() ?? "local";
        return RateLimitPartition.GetFixedWindowLimiter($"pay:{ip}", _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
    });

    // Busca de endereco pela localizacao: 10/min por IP
    opt.AddPolicy("geo", httpCtx =>
    {
        var ip = httpCtx.Connection.RemoteIpAddress?.ToString() ?? "local";
        return RateLimitPartition.GetFixedWindowLimiter($"geo:{ip}", _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
    });

    // Webhook de pagamento: o provedor reenvia, entao a folga e maior que a do login
    opt.AddPolicy("webhook", httpCtx =>
    {
        var ip = httpCtx.Connection.RemoteIpAddress?.ToString() ?? "local";
        return RateLimitPartition.GetFixedWindowLimiter($"webhook:{ip}", _ => new FixedWindowRateLimiterOptions { PermitLimit = 300, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
    });

    // Strict auth brute-force limiter: 15 attempts/min per IP
    opt.AddPolicy("auth", httpCtx =>
    {
        var ip = httpCtx.Connection.RemoteIpAddress?.ToString() ?? "local";
        return RateLimitPartition.GetFixedWindowLimiter($"auth:{ip}", _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 15,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        });
    });
});

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    // áreas diferentes têm modelos com o mesmo nome (ex.: Change): o nome completo evita a colisão
    c.CustomSchemaIds(t => (t.FullName ?? t.Name).Replace('+', '.'));
    c.SwaggerDoc("v1", new()
    {
        Title = "Fruvi OS & App API (.NET 8)",
        Version = "v1",
        Description = "Back-end .NET 8 blindado com JWT HS256 estrito, Rate Limiting, OWASP Headers, Brotli, Docker non-root, PostgreSQL resiliente e Gateway seguro para Agentes Externos."
    });
    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Token JWT obtido em POST /api/auth/login, /api/auth/register ou /api/auth/google."
    });
    c.AddSecurityDefinition("AgentKey", new OpenApiSecurityScheme
    {
        Name = "X-Fruvi-Agent-Key",
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Description = "Chave secreta exclusiva para agentes externos de IA acessarem /api/agents/*."
    });
    c.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" }
            },
            Array.Empty<string>()
        }
    });
});

builder.Services.AddSingleton<IGoogleTokenVerifier, GoogleTokenVerifier>();

builder.Services.AddMemoryCache();
builder.Services.AddSingleton<IJwtTokenService, JwtTokenService>();
builder.Services.AddSingleton<RealtimeConnections>();
builder.Services.AddSingleton<ISessionVersionStore, SessionVersionStore>();
builder.Services.AddSingleton<LoginThrottle>();
builder.Services.AddSingleton<IEmailSender, SmtpEmailSender>();
builder.Services.AddHttpClient("geo");
builder.Services.AddSingleton<FakePaymentGateway>();
builder.Services.AddSingleton<IPaymentGateway>(sp =>
{
    var cfg = sp.GetRequiredService<IConfiguration>();
    var mp = new MercadoPagoGateway(new HttpClient { Timeout = TimeSpan.FromSeconds(15) }, cfg);
    // Sem credencial: em Development usa o gateway de mentira; em producao fica "nao configurado" (cobranca recusada com 503).
    return !mp.IsConfigured && sp.GetRequiredService<IHostEnvironment>().IsDevelopment() ? sp.GetRequiredService<FakePaymentGateway>() : mp;
});
builder.Services.AddHostedService<PendingPaymentSweeper>();
builder.Services.AddHostedService<Fruvi.Api.Money.FinancialSyncSweeper>();
builder.Services.AddHostedService<Fruvi.Api.Emails.CustomerEmailWorker>();
builder.Services.AddSingleton<Fruvi.Api.Push.IPushSender, Fruvi.Api.Push.WebPushSender>();
builder.Services.AddHostedService<Fruvi.Api.Push.PushWorker>();
builder.Services.AddSingleton<Fruvi.Api.Research.ResearchSignal>();
builder.Services.AddHostedService<Fruvi.Api.Research.ResearchWorker>();
builder.Services.AddAuthentication(JwtAuthHandler.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, JwtAuthHandler>(JwtAuthHandler.SchemeName, _ => { });
builder.Services.AddAuthorization(opt =>
{
    opt.AddPolicy("AdminOnly", policy => policy.RequireAuthenticatedUser().RequireClaim(ClaimTypes.Role, "admin"));
    opt.AddPolicy("Customer", policy => policy.RequireAuthenticatedUser().RequireClaim(ClaimTypes.Role, "customer", "admin"));
    opt.AddPolicy("AdminOrAgent", policy => policy.RequireClaim(ClaimTypes.Role, "admin", "agent"));
    foreach (var permission in Fruvi.Domain.Security.Permissions.All)
        opt.AddPolicy(Fruvi.Api.Team.StaffAccess.Policy(permission),
            policy => policy.RequireAuthenticatedUser().RequireClaim(Fruvi.Api.Team.StaffAccess.Claim, permission));
});

builder.Services.AddSignalR(opt =>
{
    opt.MaximumReceiveMessageSize = 64 * 1024; // 64 KB cap per SignalR frame
});

// Explicit CORS origin allowlist (no wildcard AllowCredentials vulnerability!)
var rawOrigins = builder.Configuration["Security:AllowedOrigins"];
var allowedOrigins = string.IsNullOrWhiteSpace(rawOrigins)
    ? new[] { "http://localhost:5080", "http://127.0.0.1:5080", "https://localhost:5080" }
    : rawOrigins.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

builder.Services.AddCors(opt =>
{
    opt.AddDefaultPolicy(policy => policy
        .WithOrigins(allowedOrigins)
        .AllowAnyHeader()
        .AllowAnyMethod()
        .AllowCredentials());
});

// Core Fruvi Layers (Clean Architecture)
builder.Services.AddFruviAlgorithms();
// M1 — ponte com o motor de agentes (desligada por padrão; ver seção "Agents" do appsettings / variáveis Agents__*).
builder.Services.AddSingleton(builder.Configuration.GetSection("Agents").Get<Fruvi.Api.Bridge.AgentsBridgeOptions>() ?? new Fruvi.Api.Bridge.AgentsBridgeOptions());
builder.Services.AddSingleton<Fruvi.Api.Bridge.AgentsBridge>();
builder.Services.AddSingleton<Fruvi.Api.Bridge.AgentsInbox>();
builder.Services.AddFruviInfrastructure(builder.Configuration, builder.Environment.ContentRootPath);

var app = builder.Build();

// Ensure schema, indexes & seed real Fruvi catalog on startup
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<FruviDbContext>();
    var seedLog = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Fruvi.Seed");
    // só leitura: mostra quem receberia cada perfil e sai, sem criar tabela nem gravar nada
    if (args.Contains("previa-equipe"))
    {
        foreach (var p in await Fruvi.Api.Team.StaffAccess.PreviewAsync(db, builder.Configuration, default, isDev))
            Console.WriteLine($"{p.UserId}\t{p.Email}\t{p.Proposed ?? "SEM PROPRIETÁRIO INEQUÍVOCO"}");
        return;
    }
    await using var startupLock = await SchemaManager.StartupLockAsync(db, default);
    await FruviDataSeeder.SeedAsync(db, new FruviSeedOptions(
        isDev,
        builder.Configuration["Seed:AdminEmail"],
        builder.Configuration["Seed:AdminPassword"]), seedLog);
    await Fruvi.Api.Team.StaffAccess.AdoptExistingAsync(db, builder.Configuration, seedLog, default, isDev);

    // Valida o serviço de JWT já no boot (em produção, segredo inválido derruba aqui e não no 1º login).
    scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
    if (!isDev && string.IsNullOrWhiteSpace(builder.Configuration["Security:AgentApiKey"]))
        seedLog.LogWarning("FRUVI_AGENT_API_KEY não definida: gateway /api/agents desligado.");
}

if (trustForwarded) app.UseForwardedHeaders();

// Global exception shield (zero stack-trace leakage in responses, graceful recovery)
app.UseExceptionHandler(errApp =>
{
    errApp.Run(async ctx =>
    {
        var ex = ctx.Features.Get<IExceptionHandlerFeature>()?.Error;
        // chamada incompleta é erro de quem chamou, não do servidor
        if (ex is BadHttpRequestException bad)
        {
            ctx.Response.StatusCode = bad.StatusCode;
            await ctx.Response.WriteAsJsonAsync(new { error = "Faltou informação nessa chamada.", requestId = ctx.TraceIdentifier });
            return;
        }
        var logger = ctx.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Fruvi.GlobalException");
        logger.LogError(ex, "Unhandled exception on {Method} {Path} (RequestId={RequestId})",
            ctx.Request.Method, ctx.Request.Path, ctx.TraceIdentifier);

        ctx.Response.StatusCode = StatusCodes.Status500InternalServerError;
        ctx.Response.ContentType = "application/json";
        await ctx.Response.WriteAsJsonAsync(new
        {
            error = "Erro interno temporário. A operação foi protegida e registrada com segurança.",
            requestId = ctx.TraceIdentifier
        });
    });
});

app.UseMiddleware<SecurityHeadersMiddleware>();
if (!isDev) app.UseHsts();
app.UseResponseCompression();
app.UseCors();
app.UseRateLimiter();
app.UseAuthentication();
// Tentativa negada da equipe também fica na trilha.
app.Use(async (ctx, next) =>
{
    await next();
    if (ctx.Response.StatusCode != StatusCodes.Status403Forbidden || HttpMethods.IsGet(ctx.Request.Method) || !ctx.User.IsInRole("admin")) return;
    using var scope = app.Services.CreateScope();
    var audit = scope.ServiceProvider.GetRequiredService<Fruvi.Infrastructure.Persistence.FruviDbContext>();
    var path = ctx.Request.Path.ToString();
    audit.AuditEntries.Add(new Fruvi.Domain.Entities.AuditEntry
    {
        ActorId = ctx.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "", ActorName = "equipe: " + ctx.User.Identity?.Name,
        Operation = ctx.Request.Method, Entity = "Rota", EntityId = path.Length > 200 ? path[..200] : path, Result = "negado"
    });
    await audit.SaveChangesAsync();
});
app.UseAuthorization();
// Quem está mexendo: vai para o histórico do pedido.
app.Use(async (ctx, next) =>
{
    if (ctx.User.Identity?.IsAuthenticated == true && !HttpMethods.IsGet(ctx.Request.Method))
    {
        var db = ctx.RequestServices.GetRequiredService<Fruvi.Infrastructure.Persistence.FruviDbContext>();
        var staff = ctx.User.IsInRole("admin");
        db.Actor = (staff ? "equipe: " : "cliente: ") + (ctx.User.Identity.Name ?? "");
        if (staff) db.ActorId = ctx.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";
    }
    await next();
});

var enableSwagger = isDev
    || string.Equals(builder.Configuration["Security:EnableSwagger"], "true", StringComparison.OrdinalIgnoreCase);
if (enableSwagger)
{
    app.UseSwagger();
    app.UseSwaggerUI(c =>
    {
        c.SwaggerEndpoint("/swagger/v1/swagger.json", "Fruvi API v1");
        c.RoutePrefix = "swagger";
    });
}

// Endereço que não existe: página 404 da Fruvi. Só entra quando a resposta 404 veio vazia; a API segue com 404 vazio.
app.UseStatusCodePages(async ctx =>
{
    var http = ctx.HttpContext;
    if (http.Response.StatusCode != StatusCodes.Status404NotFound) return;
    var path = http.Request.Path;
    var isApi = path.StartsWithSegments("/api") || path.StartsWithSegments("/hubs") || path.StartsWithSegments("/swagger");
    var accepts = http.Request.Headers.Accept.ToString();
    var wantsHtml = HttpMethods.IsGet(http.Request.Method) && (accepts.Length == 0 || accepts.Contains("text/html") || accepts.Contains("*/*"));
    var file = Path.Combine(http.RequestServices.GetRequiredService<IWebHostEnvironment>().WebRootPath, "404.html");
    if (isApi || !wantsHtml || !File.Exists(file)) return;
    http.Response.ContentType = "text/html; charset=utf-8";
    http.Response.Headers.CacheControl = "no-cache";
    await http.Response.SendFileAsync(file);
});

// Rascunhos (arquivos que começam com "_", como tabela de preços) nunca são servidos.
app.Use(async (ctx, next) =>
{
    var path = ctx.Request.Path.Value ?? "";
    if (!path.StartsWith("/api", StringComparison.OrdinalIgnoreCase) && path.Contains("/_", StringComparison.Ordinal))
    {
        ctx.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }
    await next();
});

// Serve Fruvi OS & Mobile App frontend from wwwroot/ with smart caching
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        // o sw.js e o manifest também sempre conferem versão nova
        var isHtml = ctx.File.Name.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || ctx.File.Name == "sw.js" || ctx.File.Name is "painel-inteligencia.js" or "painel-precos.js" or "painel-pesquisa.js" or "painel-catalogo.js" or "painel-loja.js" or "painel-kit.js" or "painel-kit.css" or "cena.js" || ctx.File.Name.EndsWith(".webmanifest", StringComparison.Ordinal);
        ctx.Context.Response.Headers.CacheControl = isHtml ? "no-cache" : "public, max-age=86400";
    }
});

// Painel da equipe: mesma pagina, o front decide pelo endereco. Os dados seguem protegidos por papel na API.
app.MapGet("/painel", (HttpContext http, IWebHostEnvironment env) =>
{
    http.Response.Headers.CacheControl = "no-cache";
    http.Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
    return Results.File(Path.Combine(env.WebRootPath, "index.html"), "text/html; charset=utf-8");
}).ExcludeFromDescription();

// SignalR Real-Time Sync Hub
app.MapHub<FruviHub>("/hubs/fruvi");

// Entrada do tempo real: vale 60 s e só abre o hub. Assim o token de login nunca vai na URL (nem para os logs).
app.MapPost("/api/realtime/ticket", (HttpContext ctx, IJwtTokenService jwt) => Results.Ok(new { ticket = jwt.GenerateRealtimeTicket(ctx.User) }))
    .RequireAuthorization("Customer").ExcludeFromDescription();

// REST + Auth + Security + Agent Gateway + Algorithm Engine Endpoints
app.MapAuthEndpoints();
app.MapBootstrapEndpoints();
app.MapAgentAndSecurityEndpoints();
app.MapCatalogEndpoints();
app.MapCampaignEndpoints();
app.MapCouponEndpoints();
app.MapDeliveryEndpoints();
app.MapStoreSetupEndpoints();
app.MapSupplyEndpoints();
app.MapDemandEndpoints();
app.MapGeoEndpoints();
app.MapPushEndpoints();
app.MapTeamEndpoints();
app.MapOrderEndpoints();
app.MapProfileAndFavoritesEndpoints();
app.MapAlgorithmEndpoints();
app.MapEventEndpoints();
app.MapBridgeEndpoints();
app.MapFinanceEndpoints();
app.MapFinanceReportEndpoints();
app.MapPricingEndpoints();
app.MapIntelligenceEndpoints();
app.MapResearchEndpoints();
app.MapCatalogAdminEndpoints();
app.MapStaffEndpoints();
app.MapPurchasingEndpoints();
app.MapSupplierPortalEndpoints();
app.MapPaymentEndpoints();
app.MapMediaEndpoints();

app.Run();
