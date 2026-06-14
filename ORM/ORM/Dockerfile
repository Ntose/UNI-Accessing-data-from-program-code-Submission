FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
RUN dotnet restore "ORM/Apolon.csproj"
RUN dotnet publish "ORM/Apolon.csproj" -c Release -o /app/publish
ENTRYPOINT ["dotnet", "Apolon.dll"]
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "Apolon.dll"]
