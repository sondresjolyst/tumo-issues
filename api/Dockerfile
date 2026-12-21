FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS base
WORKDIR /app
EXPOSE 8080
USER app

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY ["Directory.Build.props", "global.json", "./"]
COPY ["TumoIssues.Api/TumoIssues.Api.csproj", "TumoIssues.Api/"]
RUN dotnet restore "TumoIssues.Api/TumoIssues.Api.csproj"
COPY TumoIssues.Api/ TumoIssues.Api/
RUN dotnet publish "TumoIssues.Api/TumoIssues.Api.csproj" -c $BUILD_CONFIGURATION -o /app/publish --no-restore /p:UseAppHost=false

FROM base AS final
WORKDIR /app
COPY --from=build /app/publish .
ENV ASPNETCORE_URLS="http://+:8080"
USER app
ENTRYPOINT ["dotnet", "TumoIssues.Api.dll"]
