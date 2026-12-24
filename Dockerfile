# Bases fixadas por versão e digest (o do índice, que serve a mais de uma arquitetura): uma máquina com cache antigo não
# constrói sobre um runtime vulnerável.
FROM mcr.microsoft.com/dotnet/sdk:10.0.405@sha256:20ea3ff66cb468380b277c332b64cf816a385e44179a11f43fbd9385de4b0f60 AS build
WORKDIR /src

# Primeiro só o que a restauração lê: enquanto os pacotes não mudam, esta camada vem do cache.
COPY Directory.Build.props global.json ./

COPY src/Rende.Auth.Domain/Rende.Auth.Domain.csproj src/Rende.Auth.Domain/packages.lock.json src/Rende.Auth.Domain/
COPY src/Rende.Auth.Application/Rende.Auth.Application.csproj src/Rende.Auth.Application/packages.lock.json src/Rende.Auth.Application/
COPY src/Rende.Auth.Infrastructure/Rende.Auth.Infrastructure.csproj src/Rende.Auth.Infrastructure/packages.lock.json src/Rende.Auth.Infrastructure/
COPY src/Rende.Auth.Api/Rende.Auth.Api.csproj src/Rende.Auth.Api/packages.lock.json src/Rende.Auth.Api/

RUN dotnet restore src/Rende.Auth.Api/Rende.Auth.Api.csproj --locked-mode

COPY src/ src/

RUN dotnet publish src/Rende.Auth.Api/Rende.Auth.Api.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0.16@sha256:e83845da0084bbd5e7ec2caf16a003804bfe8758096e83bb6490e3b4081f432b AS final
WORKDIR /app

# A pasta da chave de assinatura nasce com o dono certo: um volume novo montado nela herda o dono e a permissão, e o
# serviço consegue gravar sem rodar como root.
RUN install --directory --owner=app --group=app --mode=0700 /var/lib/rende-auth

COPY --from=build /app/publish .

# A base já traz o usuário sem privilégio `app` (UID 1654).
USER app

EXPOSE 8080

ENTRYPOINT ["dotnet", "Rende.Auth.Api.dll"]
