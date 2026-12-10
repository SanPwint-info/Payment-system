FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY CoreBank.Api/CoreBank.Api.csproj CoreBank.Api/
RUN dotnet restore CoreBank.Api/CoreBank.Api.csproj
COPY . .
RUN dotnet publish CoreBank.Api/CoreBank.Api.csproj -c Release -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app/publish .
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "CoreBank.Api.dll"]