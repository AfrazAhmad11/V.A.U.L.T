FROM mcr.microsoft.com/dotnet/sdk:8.0-bookworm-slim AS build
WORKDIR /src
COPY vault-backend/vault-backend.csproj vault-backend/
RUN dotnet restore vault-backend/vault-backend.csproj
COPY vault-backend/ vault-backend/
RUN dotnet publish vault-backend/vault-backend.csproj -c Release --no-restore -o /out /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:8.0-bookworm-slim AS runtime
WORKDIR /app
ENV ASPNETCORE_ENVIRONMENT=Production
ENV PORT=10000
ENV DOTNET_EnableDiagnostics=0
COPY --from=build /out/ ./
USER app
EXPOSE 10000
ENTRYPOINT ["dotnet", "vault-backend.dll"]
