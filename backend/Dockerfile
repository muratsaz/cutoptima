# syntax=docker/dockerfile:1
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY CutOptima.sln ./
COPY src/CutOptima.Domain/CutOptima.Domain.csproj src/CutOptima.Domain/
COPY src/CutOptima.Application/CutOptima.Application.csproj src/CutOptima.Application/
COPY src/CutOptima.Infrastructure/CutOptima.Infrastructure.csproj src/CutOptima.Infrastructure/
COPY src/CutOptima.Api/CutOptima.Api.csproj src/CutOptima.Api/

RUN dotnet restore src/CutOptima.Api/CutOptima.Api.csproj

COPY src ./src
RUN dotnet publish src/CutOptima.Api/CutOptima.Api.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app

# Install fontconfig + Arial-compatible Liberation fonts (with full Turkish glyph coverage for QuestPDF) and curl for healthcheck
RUN apt-get update && apt-get install -y --no-install-recommends \
        curl \
        fontconfig \
        fonts-liberation \
        libfontconfig1 \
    && fc-cache -f -v \
    && rm -rf /var/lib/apt/lists/*

COPY --from=build /app/publish ./

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

HEALTHCHECK --interval=15s --timeout=5s --start-period=25s --retries=5 \
    CMD curl -fsS http://127.0.0.1:8080/health || exit 1

ENTRYPOINT ["dotnet", "CutOptima.Api.dll"]
