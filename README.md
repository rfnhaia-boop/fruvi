# Fruvi — OS Cockpit, App Mobile & Back-end .NET 8 + Docker + Motor de Algoritmos

Plataforma completa **Fruvi** unindo:
- **Back-end .NET 8 (Clean Architecture)** com API REST, **SignalR** (tempo real), **Swagger/OpenAPI** e banco **PostgreSQL 16** (com fallback automático para **SQLite** fora do Docker);
- **Motor de Algoritmos (`Fruvi.Algorithms`)** dedicado e extensível para ranking personalizado, precificação dinâmica progressiva por kg, validação de cupons, cross-sell culinário e previsão de reposição;
- **Docker + Docker Compose** com imagem multi-stage `.NET 8` + volume persistente para banco (`fruvi_pgdata`) e imagens/fotos (`fruvi_media`);
- **Domínio Compartilhado (`Fruvi.Domain`)** pronto para reutilização direta em futuro aplicativo nativo **.NET MAUI (iOS/Android)**;
- **Front-end Split-Screen (Fruvi OS Desk + App Mobile)** conectado em tempo real à API `.NET 8`.

## Arquitetura da Solução (`Fruvi.sln`)

```
fruvi/
├── Fruvi.sln
├── Dockerfile                         # Imagem multi-stage .NET 8 (SDK -> ASP.NET Runtime)
├── docker-compose.yml                 # PostgreSQL 16 + Fruvi.Api + volumes persistentes
├── src/fruvi-os-template.html         # Front-end unificado + FruviApiBridge (.NET 8)
├── assets/images.json                 # Imagens de estúdio dos produtos
├── scripts/
│   ├── build.ps1                      # Compila index.html e copia para wwwroot/index.html
│   └── docker-up.ps1                  # Sobe a stack completa via Docker Compose
└── backend/src/
    ├── Fruvi.Domain/                  # Entidades & enums (reutilizável no futuro app .NET MAUI)
    ├── Fruvi.Algorithms/              # Motor de Algoritmos (Recomendação, Preço/Bulk, Reposição)
    ├── Fruvi.Infrastructure/          # EF Core 8 (PostgreSQL / SQLite), Seeder (90 produtos), MediaStorage
    └── Fruvi.Api/                     # ASP.NET Core 8 Web API, SignalR Hub (/hubs/fruvi), Swagger e wwwroot
```

## Motor de Algoritmos (`Fruvi.Algorithms`)

1. **`FruviRecommendationEngine`** (`POST /api/algorithms/recommend`):
   - Combina perfil do Quiz (`estilo`, `ponto`, `momento`), favoritos (**Gostei**), afinidade de categoria, decaimento temporal de compras (com curva de reposição semanal), telemetria em tempo real (`POST /api/algorithms/events`) e margem/safra.
   - Pesos ajustáveis ao vivo via `GET/PUT /api/algorithms/weights`.
2. **`FruviPricingEngine`** (`GET /api/algorithms/bulk-tier`, `POST /api/algorithms/price-cart`):
   - Desconto progressivo por volume (`10 kg = 10% OFF`, `20 kg = 20% OFF`), cálculo de `Custo + Margem`, meta de frete grátis e validação de cupons (`fixed`, `pct`, `shipping`).
3. **`FruviReplenishmentEngine`** (`POST /api/algorithms/replenishment`):
   - Sugere itens para fechar a diferença do frete grátis, detecta itens no ponto de reposição e recomenda combinações culinárias para a sacola.

## Como Rodar

### Opção 1 — Docker Compose (PostgreSQL + .NET 8 + Volume de Imagens)
```powershell
.\scripts\docker-up.ps1
```
Acesse:
- **Fruvi OS & App (conectado ao back-end):** http://localhost:5080
- **Swagger / OpenAPI:** http://localhost:5080/swagger
- **Healthcheck:** http://localhost:5080/health

### Opção 2 — Local via .NET 8 SDK (SQLite automático)
```powershell
.\scripts\build.ps1
dotnet run --project backend/src/Fruvi.Api/Fruvi.Api.csproj --urls http://localhost:5080
```
