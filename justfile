# Everything you do with this repo, in one place: run `just` to list the commands.
#   docker-*   runs in Docker: nothing else to install, but the .env file of INSTALLATION.md step 3
#   local-*    runs directly on this PC, with its own tools (.NET 10 SDK, Visual Studio or clang)
# just itself: winget install Casey.Just

set windows-shell := ["powershell.exe", "-NoLogo", "-NoProfile", "-Command"]

# A server as one .exe that needs no .NET to run
publish := "dotnet publish -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -v quiet"

# List the commands
default:
    @just --list

# Build and start the database and the servers, or only those named: just docker-up mapsvr
[group('docker')]
docker-up *services:
    docker compose up -d --build {{ services }}

# Stop everything (the data is kept)
[group('docker')]
docker-down:
    docker compose down

# Show the state of the servers
[group('docker')]
docker-ps:
    docker compose ps -a

# Follow the logs of all the servers, or only those named: just docker-logs mapsvr
[group('docker')]
docker-logs *services:
    docker compose logs -f --tail 100 {{ services }}

# Apply the new database migrations (docker-up does it too)
[group('docker')]
docker-db-migrate:
    docker compose run --rm mssql-importer

# Delete every account, character and item, then install the clean databases and all the migrations again
[confirm("This deletes ALL the game data. Continue? (y/N)")]
[group('docker')]
docker-db-reset:
    docker compose down
    docker volume rm araz_mssql-data
    docker compose up -d

# Make a login token: just sso-token test, or just sso-token test MyChar --days 30 to enter the map with MyChar
[group('sso')]
sso-token account *options:
    docker exec araz-loginsvr dotnet TLogin.Server.dll sso create {{ account }} {{ options }}

# Same as sso-token, and put a shortcut that starts the game with the token on the desktop
[group('sso')]
[windows]
sso-shortcut account *options:
    ./Tools/sso-shortcut.ps1 {{ account }} {{ options }}

# Revoke all the login tokens of an account
[group('sso')]
sso-revoke account:
    docker exec araz-loginsvr dotnet TLogin.Server.dll sso revoke {{ account }}

# Build the servers (.exe) into Servers/Services
[group('docker')]
docker-build-servers:
    docker compose run --rm server-publish

# Run the servers' tests
[group('docker')]
docker-test-servers:
    docker compose run --rm server-test

# Build the Linux client into build/linux
[group('docker')]
docker-build-client:
    docker compose run --rm client-build

# Forget the Linux client's build cache: the next build starts from scratch
[group('docker')]
docker-clean-client:
    docker volume rm araz_client-cache

# Build the servers (.exe) into Servers/Services with dotnet (needs the .NET 10 SDK)
[group('local')]
local-build-servers:
    dotnet build Servers/Servers.Net.slnx -c Release
    {{ publish }} Servers/TLoginSvr.Net/TLogin.Server -o Servers/Services/TLogin
    {{ publish }} Servers/TWorldSvr.Net/TWorld.Server -o Servers/Services/TWorld
    {{ publish }} Servers/TMapSvr.Net/TMap.Server -o Servers/Services/TMap
    {{ publish }} Servers/TPatchSvr.Net/TPatch.Server -o Servers/Services/TPatch
    {{ publish }} Servers/TControlSvr.Net/TControl.Server -o Servers/Services/TControl

# Run the servers' tests with dotnet (needs the .NET 10 SDK)
[group('local')]
local-test-servers:
    dotnet test Servers/Servers.Net.slnx -c Release

# Build the Windows client into Game (needs Visual Studio)
[group('local')]
[windows]
local-build-client:
    ./Client/build.ps1 -Deploy

# Build TCMLParser, the UI script compiler, into build/clang-x64/bin (needs Visual Studio)
[group('local')]
[windows]
local-build-tcmlparser:
    ./Client/build.ps1 -Target TCMLParser

# Build the Linux client into ~/build/tclient-linux (needs clang: ./Client/build-linux.sh --deps)
[group('local')]
[linux]
local-build-client:
    ./Client/build-linux.sh
