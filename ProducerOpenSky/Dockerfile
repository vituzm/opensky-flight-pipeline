FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src
COPY ProducerOpenSky.csproj ./
RUN dotnet restore
COPY . .
RUN dotnet publish -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/runtime:9.0
RUN apt-get update \
    && apt-get install -y --no-install-recommends libsnappy1v5 \
    && ln -s /usr/lib/x86_64-linux-gnu/libdl.so.2 /usr/lib/x86_64-linux-gnu/libdl.so \
    && ldconfig
WORKDIR /app
COPY --from=build /app/publish .
CMD ["dotnet", "ProducerOpenSky.dll"]