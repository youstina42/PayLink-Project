FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /app
COPY . .
RUN dotnet publish ElectroCo.Mock.csproj -c Release -o /out

FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS runtime
WORKDIR /app
EXPOSE 5101
ENV ASPNETCORE_URLS=http://+:5101
COPY --from=build /out .
ENTRYPOINT ["dotnet", "ElectroCo.Mock.dll"]
