# syntax=docker/dockerfile:1
# NEXUS API — ASP.NET Core (.NET 10) + FFmpeg + FFprobe
# Banco: Neon PostgreSQL externo (nenhum banco neste container).
# Implantação no Render: a porta é informada pela variável PORT e a API escuta em 0.0.0.0:${PORT}.
# Contexto de build: raiz do repositório (caminhos COPY referenciam backend/).

# ---------- build ----------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restauração em camada separada para aproveitar cache do Docker.
COPY backend/Directory.Build.props ./
COPY backend/src/Nexus.Domain/Nexus.Domain.csproj src/Nexus.Domain/
COPY backend/src/Nexus.Application/Nexus.Application.csproj src/Nexus.Application/
COPY backend/src/Nexus.Infrastructure/Nexus.Infrastructure.csproj src/Nexus.Infrastructure/
COPY backend/src/Nexus.Api/Nexus.Api.csproj src/Nexus.Api/
RUN dotnet restore src/Nexus.Api/Nexus.Api.csproj

COPY backend/src ./src
RUN dotnet publish src/Nexus.Api/Nexus.Api.csproj -c Release -o /app/publish --no-restore /p:UseAppHost=false

# ---------- runtime ----------
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime

# FFmpeg/FFprobe para renderização e QC; fontes para legendas (SkiaSharp + drawtext); ca-certificates para TLS.
RUN apt-get update \
    && apt-get install -y --no-install-recommends ffmpeg fonts-dejavu-core fontconfig ca-certificates curl \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /app
COPY --from=build /app/publish ./

ENV ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_RUNNING_IN_CONTAINER=true \
    STORAGE_ROOT=/app/storage \
    FFMPEG_PATH=/usr/bin/ffmpeg \
    FFPROBE_PATH=/usr/bin/ffprobe \
    SUBTITLE_FONT="DejaVu Sans" \
    # Porta injetada pelo Render. Padrão 8080 para execução local fora do Render.
    PORT=8080

EXPOSE 8080
VOLUME ["/app/storage"]

# Pasta de storage gravável e pertencente ao usuário sem privilégios.
RUN mkdir -p /app/storage && chown -R app:0 /app

# Usuário não privilegiado fornecido pela imagem oficial .NET (app, UID 1000).
USER app

HEALTHCHECK --interval=30s --timeout=5s --start-period=30s --retries=3 \
    CMD curl -fsS http://127.0.0.1:8080/api/health/live || exit 1

# O Render injeta a variável PORT; a API escuta em 0.0.0.0:${PORT}.
ENTRYPOINT ["sh", "-c", "exec dotnet Nexus.Api.dll --urls http://0.0.0.0:${PORT}"]
