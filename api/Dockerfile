FROM mcr.microsoft.com/dotnet/aspnet:11.0@sha256:7307feb1b08419ff3d001b9f0280fbc090f5ec31f8de3caddac5b460e9e284a9 AS base
WORKDIR /app
EXPOSE 8080
USER app

FROM mcr.microsoft.com/dotnet/sdk:11.0@sha256:d50f6bd1a60bcc7a16eb0ea542e5663a7ddba5308a35f106c53e5c4465873831 AS build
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
