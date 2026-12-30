FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/Smp.Api/Smp.Api.csproj src/Smp.Api/
RUN dotnet restore src/Smp.Api/Smp.Api.csproj
COPY . .
RUN dotnet publish src/Smp.Api/Smp.Api.csproj -c Release -o /app/publish --no-restore
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
COPY --from=build /app/publish .
USER $APP_UID
ENTRYPOINT ["dotnet","Smp.Api.dll"]
