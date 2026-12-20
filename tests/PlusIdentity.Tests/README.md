# Starward Plus isolation checks

These tests link the production `PlusIdentity` and `LogUploadClient` source. They use temporary owned fixtures and an in-memory HTTP handler; they never inspect installed Starward, real account databases, registry keys, games or GUI windows.

```powershell
$env:DOTNET_CLI_HOME = Join-Path $pwd '.test-cli'
$env:APPDATA = $env:DOTNET_CLI_HOME
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'

dotnet restore tests/PlusIdentity.Tests/PlusIdentity.Tests.csproj --configfile tests/PlusIdentity.Tests/NuGet.Config
dotnet run --no-restore --project tests/PlusIdentity.Tests/PlusIdentity.Tests.csproj
& tests/PlusIdentity.Tests/Audit.ps1
```

2026-12-02 result: 20 behavior checks and 16 source wiring checks passed. Before implementation, baseline checks for Plus-owned startup paths, absence of RPC credential logging and absence of default global hotkeys all failed on upstream source. Main application build and native acceptance are performed separately by the integrating owner.

Behavior coverage includes writable subdirectories and failed writes without fallback, development/portable roots, Unicode paths passed to a real child process, unique instance/pipe identities, protocol quoting and root forwarding, rejection of upstream login scheme and zero HTTP requests from the actual telemetry client.

Release files inside the current `app-<PlusIdentity.Version>` directory resolve the package parent as their data root; other release layouts use the executable directory. Debug uses `StarwardPlus.Development` under the executable directory. Explicit `--plus-root64=<base64 UTF-8 path>` overrides both, and is propagated to RPC, playtime children, restarts and registered protocol commands. Each root contains `UserData`, `Cache`, `Logs`, `Backups`, `WebView2` and `config.ini`. Configured upstream directory paths are never followed.

The upstream namespaces, database file/schema names, licenses, historical citations and game-service metadata remain compatible. Global guide-button/Game Bar association changes and launcher self-update are disabled in this preview. Users upgrade the launcher by replacing its application files while retaining the owned data directories. Game installation/update services retain their normal functionality.

Not exercised here: actual registry registration/UAC, a provider accepting the independent OAuth callback schema, system shortcut conflict UI, and full game installation/update. No upstream protocol fallback is implemented.
