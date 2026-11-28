# Setup: what to download and install

Versions checked on **27 Nov 2026**. Newer patch versions are fine.

| Tool | Version | Why |
|---|---|---|
| .NET SDK | **10.0.404** (.NET 10 LTS, C# 14) | Build and run everything |
| Visual Studio 2026 | **18.11.x** (Community is free) | IDE. Alternative: VS Code + C# Dev Kit |
| Temporal CLI | **latest 1.9.x** | Single binary: local Temporal Server + Web UI + `temporal` command |
| NuGet `Temporalio` | **1.22.0** | Temporal .NET SDK (client, worker, workflows, activities, testing) |
| NuGet `Temporalio.Extensions.Hosting` | **1.22.0** | DI + `AddHostedTemporalWorker` + `AddTemporalClient` |
| Git | latest | Source control, one tag per episode |
| Razorpay account (Test Mode) | free | Real payments without real money. Setup in **docs/PAYMENTS.md** |
| Microsoft Dev Tunnels CLI | latest (optional) | Lets Razorpay webhooks reach your laptop |

No Docker, no database server and no Node.js are needed. Until you add Razorpay keys, the app uses a built-in fake gateway. The Temporal dev server keeps its data in one SQLite file.

---

## 1. Install the .NET 10 SDK

**Windows:** `winget install Microsoft.DotNet.SDK.10`
**macOS:** `brew install --cask dotnet-sdk`
**Linux:** https://learn.microsoft.com/dotnet/core/install/linux

```bash
dotnet --version      # 10.0.4xx
```

## 2. Install an IDE

- **Visual Studio 2026** (Windows): https://visualstudio.microsoft.com/downloads/. Tick the **ASP.NET and web development** workload.
- **or VS Code** + the **C# Dev Kit** extension (Windows, macOS, Linux).

## 3. Install the Temporal CLI

**Windows:** `winget install Temporal.TemporalCLI`.
If winget can't find it, download https://temporal.download/cli/archive/latest?platform=windows&arch=amd64,
extract `temporal.exe` to `C:\tools\temporal`, and add that folder to your PATH.
**macOS:** `brew install temporal`
**Linux:** `curl -sSf https://temporal.download/cli.sh | sh`

```bash
temporal --version
```

## 4. Start the local Temporal server

```bash
temporal server start-dev --db-filename quickbite.db
```
- gRPC endpoint: `localhost:7233`. Workers and clients connect here.
- Web UI: http://localhost:8233. Workflows, event history, stack traces.
- `--db-filename` keeps your workflows across restarts. Without it, everything is in memory.

## 5. Run QuickBite

```bash
dotnet run --project src/QuickBite.Worker     # terminal 2
dotnet run --project src/QuickBite.Web        # terminal 3 → http://localhost:5190
```
On Windows, `scripts\run-all.ps1` opens all three processes.

Arrange four browser windows: **Order food**, **Restaurant app** (pick *Namma Dosa Corner*), **Rider app** (pick *Arjun*, the nearest rider to that restaurant), and the **Temporal UI**.

## 6. Creating the solution from scratch (commands used in Episode 2)

```bash
mkdir QuickBite && cd QuickBite
dotnet new sln --name QuickBite             # creates QuickBite.slnx on .NET 10
dotnet new classlib -o src/QuickBite.Core
dotnet new worker   -o src/QuickBite.Worker
dotnet new blazor   -o src/QuickBite.Web --interactivity Server --empty

dotnet sln add src/QuickBite.Core src/QuickBite.Worker src/QuickBite.Web
dotnet add src/QuickBite.Worker reference src/QuickBite.Core
dotnet add src/QuickBite.Web    reference src/QuickBite.Core

dotnet add src/QuickBite.Core   package Temporalio
dotnet add src/QuickBite.Worker package Temporalio.Extensions.Hosting
dotnet add src/QuickBite.Worker package Microsoft.Extensions.Http
dotnet add src/QuickBite.Web    package Temporalio.Extensions.Hosting
```

## Troubleshooting

| Symptom | Fix |
|---|---|
| `Connection refused localhost:7233` | The dev server isn't running (step 4). |
| Track page says "Waiting for the worker…" | Queries need a running worker. Start terminal 2. |
| Workflow stuck on "Workflow Task" in the UI | The worker isn't polling `quickbite-orders`. Check the task queue name. |
| `NU1102: Unable to find package …` | Run `dotnet nuget locals all --clear`, or set the version in `Directory.Packages.props` to what NuGet shows. |
| Port 5190 in use | Change `applicationUrl` in `src/QuickBite.Web/Properties/launchSettings.json` **and** `WebBaseUrl` in the worker's appsettings. |
