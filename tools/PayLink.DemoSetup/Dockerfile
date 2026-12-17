# Stage 1: build the demo setup utility using the shared PayLink.Api model
FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src
COPY src/PayLink.Api/PayLink.Api.csproj src/PayLink.Api/
COPY tools/PayLink.DemoSetup/PayLink.DemoSetup.csproj tools/PayLink.DemoSetup/
RUN dotnet restore tools/PayLink.DemoSetup/PayLink.DemoSetup.csproj
COPY src/PayLink.Api/ src/PayLink.Api/
COPY tools/PayLink.DemoSetup/ tools/PayLink.DemoSetup/
RUN dotnet publish tools/PayLink.DemoSetup/PayLink.DemoSetup.csproj -c Release -o /app/publish --no-restore /p:UseAppHost=false

# Stage 2: run once as a development-only initialization job and exit
FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS final
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "PayLink.DemoSetup.dll", "--auto"]
