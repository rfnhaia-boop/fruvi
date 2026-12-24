# Stage 1: Build & Publish .NET 8 Backend + Algorithm Engine
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY backend/src/Fruvi.Domain/Fruvi.Domain.csproj backend/src/Fruvi.Domain/
COPY backend/src/Fruvi.Algorithms/Fruvi.Algorithms.csproj backend/src/Fruvi.Algorithms/
COPY backend/src/Fruvi.Infrastructure/Fruvi.Infrastructure.csproj backend/src/Fruvi.Infrastructure/
COPY backend/src/Fruvi.Api/Fruvi.Api.csproj backend/src/Fruvi.Api/

# Restaura só a API (o projeto de testes fica fora da imagem)
RUN dotnet restore backend/src/Fruvi.Api/Fruvi.Api.csproj

COPY backend/src/ backend/src/
RUN dotnet publish backend/src/Fruvi.Api/Fruvi.Api.csproj -c Release -o /app/publish /p:UseAppHost=false

# Stage 2: Hardened Non-Root ASP.NET Core 8 Production Image
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app

# tesseract + poppler: leitura local (sem serviço externo) de tabelas de fornecedor em foto ou PDF escaneado
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl tesseract-ocr tesseract-ocr-por poppler-utils \
    && rm -rf /var/lib/apt/lists/*

ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    Storage__DataDir=/app/data \
    Storage__MediaDir=/app/storage/media

RUN mkdir -p /app/data /app/storage/media \
    && chown -R app:app /app

COPY --from=build --chown=app:app /app/publish ./

# Security: run runtime process as non-root built-in 'app' user (UID 1654)
USER app

EXPOSE 8080

HEALTHCHECK --interval=15s --timeout=5s --start-period=10s --retries=3 \
  CMD curl -fsS http://localhost:8080/health || exit 1

ENTRYPOINT ["dotnet", "Fruvi.Api.dll"]
