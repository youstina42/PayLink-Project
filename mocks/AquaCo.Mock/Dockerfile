FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /app
COPY . .
RUN dotnet publish AquaCo.Mock.csproj -c Release -o /out

FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS runtime
WORKDIR /app
EXPOSE 5102
ENV ASPNETCORE_URLS=http://+:5102
COPY --from=build /out .
ENTRYPOINT ["dotnet", "AquaCo.Mock.dll"]
