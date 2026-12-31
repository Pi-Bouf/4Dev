# 4Dev — Installation

Get 4Dev running on one Windows PC in **4 steps**: install the tools, get the files, start the
servers, build and launch the game.

- The **servers** all run in **Docker**, so you don't build them yourself.
- The **game client** is built on your machine: with Visual Studio on Windows, or with clang on Linux.

---

## Step 1 — Install the tools

| Tool | Why you need it |
|---|---|
| **Windows 10/11 (x64)** | Runs the servers (Docker) and the game client. The client also runs on Linux: see Step 4. |
| **[Docker Desktop](https://www.docker.com/products/docker-desktop/)** | Runs the database and every game server. |
| **[Git](https://git-scm.com/) + [Git LFS](https://git-lfs.com/)** | Downloads the project, including the big game files. |
| **Visual Studio 2022 or newer** (Community or Build Tools) with **Desktop development with C++** | Builds the Windows game client. CMake and Ninja come with it. |
| **[just](https://just.systems/)** (optional): `winget install Casey.Just` | Short commands for everything: run `just` in the project to list them. |

> Tip: in the Visual Studio Installer, *More > Import configuration* with the `.vsconfig` of the repo
> picks everything the client needs.

Everything else (DirectX SDK, SDL3, bgfx, zlib…) is already included in the repo.

---

## Step 2 — Get the files

```powershell
git clone https://github.com/Pi-Bouf/4Dev.git
cd 4Dev
git lfs install
git lfs pull
```

**Don't skip `git lfs pull`.** Without it, some big files are just tiny placeholders: the database can't
be created and the game crashes as soon as it starts. To check, look at this file's size. It should be
around **146 MB**, not a few bytes:

```powershell
(Get-Item "Game\Data\Mesh\Character.TMH").Length
```

---

## Step 3 — Start the servers

1. **Choose a database password.** Copy the example settings, then open `.env` and change the password:

   ```powershell
   Copy-Item .env.example .env
   notepad .env
   ```

   Use 8+ characters with upper case, lower case and digits. For symbols, use only `! # - _` (others
   can break the install). Choose it once: changing it later needs a reset, which deletes the game data.
   This file is private, so never commit it.

2. **Only if other PCs will connect:** in the same file, remove the `#` in front of `SERVER_IP` and put
   this PC's IP on your network. To play on this PC only, skip this.

3. **Start everything:**

   ```powershell
   docker compose up -d --build
   ```

   The first start takes a few minutes, mostly downloads. Docker creates the databases, sets them up,
   then starts the five game servers. There is nothing to import by hand.

4. **Check that everything is up:**

   ```powershell
   docker compose ps -a
   ```

   `mssql-importer` should say **Exited (0)**. That's normal: it only runs once. All the other
   containers should say **Up**.

### What's running

| Server | Service | Port |
|---|---|---|
| Database (SQL Server 2022) | `mssql` | 11433 |
| Login (the game connects here first) | `loginsvr` | 4816 |
| World | `worldsvr` | 3816 (this PC only) |
| Map (the game world itself) | `mapsvr` | 5816 |
| Patch | `patchsvr` | 3716 |
| Control | `controlsvr` | 3615 (this PC only) |

---

## Step 4 — Build and launch the game

The game client runs on **Windows** and on **Linux**. Pick your section.

### Windows

1. **Build the client** (from the project root):

   ```powershell
   .\Client\build.ps1 -Deploy
   ```

   This builds the game and copies `TClient.exe` into the `Game\` folder.

2. **Launch it.** The game needs the server address and port:

   ```powershell
   cd Game
   .\TClient.exe 127.0.0.1 4816
   ```

   Windows asks for **administrator** permission. Accept it.

3. **Log in** with the test account: **`test`** / **`test123`** 🎉

> The window size is set in `Game\config.ini` (`ScreenX` / `ScreenY`, 1600×1200 by default).

### Linux

**With Docker** (from Windows, Linux or macOS, nothing else to install):

From the project root (with the `.env` file of step 3):

```bash
docker compose run --rm client-build     # or: just docker-build-client
```

The game is built in `build/linux/` (`TClient` and its `Fonts`). The first build takes a few minutes,
the next ones only recompile what changed. To launch it, see step 3 below with `build/linux/`
in place of `~/build/tclient-linux/bin/`.

**Without Docker:**

Tested on Ubuntu 24.04 (and in WSL). Debian 13 works the same way; on Debian 12, add the
[apt.llvm.org](https://apt.llvm.org/) repository first, since its own clang is too old.

1. **Install the build tools** (clang 18, CMake, Ninja and the SDL3 headers). This uses `sudo`:

   ```bash
   ./Client/build-linux.sh --deps
   ```

2. **Build the client:**

   ```bash
   ./Client/build-linux.sh
   ```

   The game is built in `~/build/tclient-linux/bin/TClient`. To use another clang version, prefix
   both commands with it, e.g. `LLVM=19 ./Client/build-linux.sh`.

3. **Launch it** from the `Game` folder, with a `config.ini` next to the binary:

   ```bash
   cp Game/config.ini ~/build/tclient-linux/bin/
   cd Game
   ~/build/tclient-linux/bin/TClient 127.0.0.1 4816
   ```

   Use the IP of the PC running the servers if it's another machine.

4. **Log in** with **`test`** / **`test123`** 🐧

> In WSL the game runs on your GPU through Windows, and picks the right settings by itself. It is
> slower than native Linux, and turning the camera with the mouse is limited.

### Choosing the renderer (`BGFXRenderer`)

The game draws through **bgfx**, which can talk to your graphics card in several ways. You choose
in `config.ini`, in the `[Settings]` section:

```ini
BGFXRenderer=Auto
```

| Value | What it uses |
|---|---|
| `Auto` (default) | The best one for your system. Keep this unless something looks wrong. |
| `D3D11` / `D3D12` | Direct3D (Windows only). |
| `Vulkan` | Vulkan (Windows and Linux). |
| `OpenGL` | OpenGL 4.3 or newer (Windows and Linux; used in WSL). |

If the value isn't available on your PC, the game falls back to `Auto`. For a quick test without
touching the file, set the `TCLIENT_RENDERER` environment variable to one of these values.

---

## Everyday use

| I want to… | Command |
|---|---|
| Start the servers | `docker compose up -d` |
| Stop the servers | `docker compose down` |
| See a server's logs | `docker compose logs mapsvr` (or any service name) |
| Rebuild the servers after a code change | `docker compose up -d --build` |
| Update the databases after a `git pull` | `docker compose up -d` (only the new migrations run, your data is kept) |

### Build the servers without Docker

To build the servers, install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). After
cloning the repository, run these commands from its root directory:

```bash
dotnet build Servers/Servers.Net.slnx -c Release
dotnet test Servers/Servers.Net.slnx -c Release
```

`just local-build-servers` also puts each server's `.exe` in `Servers/Services`, and
`just local-test-servers` runs the tests. Without the SDK, use `just docker-build-servers` and
`just docker-test-servers`: they do the same in Docker.

### Reset the databases

```powershell
docker compose down -v ; docker compose up -d     # or: just docker-db-reset
```

> ⚠️ This **permanently deletes every account, character and item**, then installs the clean databases
> and all the migrations again. To keep your data, make a backup first.

### Back up and restore your data

Run these from the project root, when nobody is playing.

**Back up** everything into `db-backup.tgz`:

```powershell
docker compose stop
docker run --rm -v araz_mssql-data:/d -v "${PWD}:/b" alpine tar czf /b/db-backup.tgz -C /d .
docker compose up -d
```

**Restore** it (this replaces the current data):

```powershell
docker compose stop
docker run --rm -v araz_mssql-data:/d -v "${PWD}:/b" alpine sh -c "tar tzf /b/db-backup.tgz >/dev/null && find /d -mindepth 1 -delete && tar xzf /b/db-backup.tgz -C /d"
docker compose up -d
```

> The backup contains your players' data: keep it private. It also keeps the database password it was
> made with, so `SA_PASSWORD` in `.env` must be that same password when you restore it.

> Never run `Database/baseline/clean.sql` on your server: it deletes all the players. It was only used
> to prepare the clean databases, and the installation doesn't need it.

---

## Something's wrong?

| Problem | Fix |
|---|---|
| The game crashes right at startup | The big files are missing. Run `git lfs pull` (Step 2). |
| The game opens then closes | Launch it with the address: `TClient.exe 127.0.0.1 4816`. |
| Login works but the game hangs or can't enter the world | The address is wrong. Set `SERVER_IP` in `.env` (`127.0.0.1` for this PC only), then `docker compose up -d` and `docker compose restart patchsvr`. Nothing is deleted. |
| `mssql-importer` says `The volume on device ... is empty` | The database files are still tiny placeholders. Run `git lfs pull` (Step 2), then `docker compose up -d`. |
| `mssql` stops right away (`Exited`) | The password is too weak: see `docker compose logs mssql`. Fix it in `.env`, then `docker compose up -d`. |
| `mssql` is `unhealthy` | The password in `.env` changed after the first start. Put the old one back, or reset with `docker compose down -v` (this deletes all the game data). |
| Servers don't start | Read `docker compose logs mssql-importer`, fix what it says, then `docker compose up -d`: it continues where it stopped. |
| Nothing works after a reboot | Docker Desktop isn't running, or the containers are stopped. Start Docker, then `docker compose up -d`. |
| Can't log in | Check that all the servers are up (`docker compose ps -a`), then read `docker compose logs loginsvr`. |

---

Thanks Zemi, thanks Araz <3
