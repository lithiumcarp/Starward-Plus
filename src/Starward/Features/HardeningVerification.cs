using Dapper;
using Microsoft.UI.Xaml.Controls;
using Starward.Features.Database;
using Starward.Features.GameRecord.DailyNote;
using Starward.Features.Passport;
using Starward.Features.RPC;
using Starward.Setup.Core;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Starward.Core.HoYoPlay;
using Starward.Features.GameSelector;
using Starward.Features.UrlProtocol;

namespace Starward.Features;

internal static class HardeningVerification
{
    internal static async Task<string[]> RunAsync()
    {
        var checks = new List<string>();
        void Check(bool ok, string name) { if (!ok) throw new InvalidOperationException(name); checks.Add(name); }
        var folder = Path.Combine(AppConfig.CacheFolder, "hardening-" + Guid.NewGuid().ToString("N"));
        string game = Path.Combine(folder, "game"), outside = Path.Combine(folder, "outside");
        Directory.CreateDirectory(game);
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "sentinel.txt"), "preserve");
        try
        {
            Check(GamePathBoundary.Resolve(game, "data/inside.txt") == Path.Combine(game, "data", "inside.txt"), "Normal game relative paths remain supported");
            foreach (var path in new[] { "../outside/sentinel.txt", Path.Combine(outside, "sentinel.txt"), "data:stream", "../game-other/file" })
            {
                bool denied = false;
                try { GamePathBoundary.Resolve(game, path); } catch (InvalidDataException) { denied = true; }
                Check(denied, "Manifest path outside the game boundary is rejected: " + Path.GetFileName(path));
            }
            string junction = Path.Combine(game, "escape");
            var start = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true,
                Arguments = $"/d /c mklink /J \"{junction}\" \"{outside}\"" };
            using (var process = Process.Start(start)!)
            {
                await process.WaitForExitAsync();
                Check(process.ExitCode == 0, "Isolated junction fixture created");
            }
            try
            {
                bool denied = false;
                try { GamePathBoundary.Resolve(game, "escape/sentinel.txt"); } catch (InvalidDataException) { denied = true; }
                Check(denied && File.ReadAllText(Path.Combine(outside, "sentinel.txt")) == "preserve", "Junction cannot redirect a manifest operation outside the game");
            }
            finally { Directory.Delete(junction); }
            var gameId = new GameId("hardening-protocol-probe", "hk4e_cn");
            GameEntryService.SetInstallPath(gameId, "test", game, false);
            try
            {
                Check(UrlProtocolService.ResolveRegisteredInstallPath(gameId, game) == game && UrlProtocolService.ResolveRegisteredInstallPath(gameId, null) is null, "Protocol launch preserves registered and default game paths");
                bool denied = false;
                try { UrlProtocolService.ResolveRegisteredInstallPath(gameId, outside); } catch (InvalidOperationException) { denied = true; }
                Check(denied, "Protocol launch rejects an unregistered executable directory");
                denied = false;
                try { UrlProtocolService.ResolveRegisteredInstallPath(gameId, @"\\invalid.invalid\share\game"); } catch (InvalidOperationException) { denied = true; }
                Check(denied, "Protocol rejects an unknown network path before probing its files");
            }
            finally
            {
                using var connection = DatabaseService.CreateConnection();
                connection.Execute("DELETE FROM GameEntry WHERE GameId=@Id", gameId);
            }

            string sourceFile = Path.Combine(game, "old.bin"), patchFile = Path.Combine(game, "bad.hdiff"), targetFile = Path.Combine(game, "new.bin");
            File.WriteAllText(sourceFile, "old-valid-file");
            File.WriteAllText(targetFile, "previous-valid-target");
            File.WriteAllText(patchFile, "invalid-patch");
            try
            {
                var type = typeof(Starward.GameInstall.GameInstallProgress).Assembly.GetType("Starward.GameInstall.Step.PackageUpdateStep")!;
                var step = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);
                var logger = typeof(Microsoft.Extensions.Logging.Abstractions.NullLogger<>).MakeGenericType(type).GetField("Instance")!.GetValue(null);
                type.GetField("_logger", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(step, logger);
                var method = type.GetMethod("PatchFileAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                bool rejected = false;
                try { await (Task)method.Invoke(step, new object?[] { sourceFile, patchFile, targetFile, CancellationToken.None, null, null })!; }
                catch (Exception ex) when (ex is not OperationCanceledException) { rejected = true; }
                Check(rejected && File.ReadAllText(sourceFile) == "old-valid-file" && File.ReadAllText(targetFile) == "previous-valid-target" && File.Exists(patchFile) && !File.Exists(targetFile + ".tmp"),
                    "A failed package diff reports failure and preserves source, target and retry inputs");
            }
            finally { File.Delete(sourceFile); File.Delete(patchFile); File.Delete(targetFile); }
        }
        finally
        {
            File.Delete(Path.Combine(outside, "sentinel.txt"));
            Directory.Delete(game);
            Directory.Delete(outside);
            Directory.Delete(folder);
        }

        Check(!RpcStartupSecurity.ValidAuthorization(null) && !RpcStartupSecurity.ValidAuthorization("") && !RpcStartupSecurity.ValidAuthorization(new string('x', 64)), "RPC rejects missing and malformed authorization");
        Check(RpcStartupSecurity.ValidAuthorization(new string('a', 64)), "RPC accepts a full 256-bit authorization token");
        Check(RpcStartupSecurity.Authorizes(new string('a', 64), new string('a', 64)) && !RpcStartupSecurity.Authorizes(new string('b', 64), new string('a', 64)) && !RpcStartupSecurity.Authorizes(null, new string('a', 64)),
            "RPC authentication accepts the current owner token and rejects missing or incorrect tokens");
        using (var process = Process.GetCurrentProcess())
        using (var identity = WindowsIdentity.GetCurrent())
        {
            Check(RpcStartupSecurity.UserSid(process) == identity.User, "RPC owner token resolves the actual Windows user SID");
            var rules = RpcStartupSecurity.CreatePipeSecurity(identity.User!).GetAccessRules(true, false, typeof(SecurityIdentifier)).Cast<System.IO.Pipes.PipeAccessRule>();
            Check(!rules.Any(rule => rule.IdentityReference == new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null)), "RPC pipe grants no access to the general local Users group");
        }

        string pipeName = "StarwardPlus.FakeServer." + Guid.NewGuid().ToString("N");
        using (var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        {
            var connected = pipe.WaitForConnectionAsync(timeout.Token);
            bool denied = false;
            try { using var stream = await new NamedPipesConnectionFactory(pipeName).ConnectAsync(default, timeout.Token); }
            catch (IOException) { denied = true; }
            await connected;
            var bytes = new byte[1];
            Check(denied && await pipe.ReadAsync(bytes, timeout.Token) == 0, "An unregistered pipe server receives no authorization or request bytes");
        }
        string ownPipe = "StarwardPlus.OwnerServer." + Guid.NewGuid().ToString("N");
        using (var identity = WindowsIdentity.GetCurrent())
        using (var server = NamedPipeServerStreamAcl.Create(ownPipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, RpcStartupSecurity.CreatePipeSecurity(identity.User!)))
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        {
            var accepted = server.WaitForConnectionAsync(timeout.Token);
            using var client = await new NamedPipesConnectionFactory(ownPipe, () => (uint)Environment.ProcessId).ConnectAsync(default, timeout.Token);
            await accepted;
            var input = new byte[1];
            var reading = server.ReadAsync(input, timeout.Token);
            await client.WriteAsync(new byte[] { 42 }, timeout.Token);
            Check(await reading == 1 && input[0] == 42, "The restricted pipe accepts its verified owner process and exchanges data");
        }

        const string sample = "isolated-placeholder-credential";
        byte[] cipher = UserCredentialProtection.Protect(sample);
        Check(UserCredentialProtection.Unprotect(cipher) == sample, "Windows user credential protection round-trips");
        cipher[^1] ^= 1;
        bool tampered = false;
        try { UserCredentialProtection.Unprotect(cipher); } catch (CryptographicException) { tampered = true; }
        Check(tampered, "Tampered protected credentials are rejected");

        using var db = DatabaseService.CreateConnection();
        long aid = 919620;
        var legacy = (byte[])typeof(PassportService).GetMethod("EncryptStoken", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.Invoke(null, new object[] { sample })!;
        db.Execute("INSERT INTO PassportUserInfo(Region,Aid,Mid,Stoken,SecretType,Nickname,AvatarUrl) VALUES(1,@aid,'test',@legacy,0,'test','');", new { aid, legacy });
        try
        {
            db.Execute("CREATE TRIGGER plus_credential_migration_failure BEFORE UPDATE ON PassportUserInfo WHEN OLD.Aid=919620 BEGIN SELECT RAISE(ABORT, 'isolated test'); END;");
            try { Check(PassportService.GetPassportUserInfo(aid)?.Stoken == sample && db.QuerySingle<int>("SELECT SecretType FROM PassportUserInfo WHERE Aid=@aid", new { aid }) == 0, "A blocked credential rewrite preserves the readable legacy login"); }
            finally { db.Execute("DROP TRIGGER plus_credential_migration_failure;"); }
            Check(PassportService.GetPassportUserInfo(aid)?.Stoken == sample && db.QuerySingle<int>("SELECT SecretType FROM PassportUserInfo WHERE Aid=@aid", new { aid }) == 1, "Legacy credentials migrate only after a successful Windows protection write");
            Check(PassportService.GetPassportUserInfo(aid)?.Stoken == sample, "Migrated credentials remain readable on subsequent use");
        }
        finally { db.Execute("DELETE FROM PassportUserInfo WHERE Aid=@aid", new { aid }); }

        string key = "HardeningSettingProbe";
        AppConfig.SetValue(1, key);
        db.Execute("CREATE TRIGGER plus_hardening_setting_failure BEFORE INSERT ON Setting WHEN NEW.Key='HardeningSettingProbe' BEGIN SELECT RAISE(ABORT, 'isolated test'); END;");
        try { Check(!AppConfig.TrySetValue(2, key) && AppConfig.GetValue(0, key) == 1, "Rejected settings report failure and keep the previously committed value"); }
        finally { db.Execute("DROP TRIGGER plus_hardening_setting_failure;"); }
        Check(AppConfig.TrySetValue(2, key) && AppConfig.GetValue(0, key) == 2, "A failed settings write can be retried successfully");
        string previousSelection = AppConfig.GetValue("", "DailyNoteHomeItems", "hk4e");
        AppConfig.SetValue("resin", "DailyNoteHomeItems", "hk4e");
        db.Execute("CREATE TRIGGER plus_home_setting_failure BEFORE INSERT ON Setting WHEN NEW.Key='DailyNoteHomeItems' BEGIN SELECT RAISE(ABORT, 'isolated test'); END;");
        try
        {
            var card = new DailyNoteCard { CurrentGameId = new("hardening-home-probe", "hk4e_cn") };
            Check(!card.SetHomeItems(["commission"]) && AppConfig.GetValue("", "DailyNoteHomeItems", "hk4e") == "resin", "Home metric selection reports an actual persistence failure");
        }
        finally { db.Execute("DROP TRIGGER plus_home_setting_failure;"); AppConfig.SetValue(previousSelection, "DailyNoteHomeItems", "hk4e"); }

        var expiry = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        db.Execute("INSERT OR REPLACE INTO CacheEntry(Key,Value,ExpireTime) VALUES('hardening_expired',X'01',@expired),('hardening_valid',X'02',@valid);", new { expired = expiry - 60000, valid = expiry + 60000 });
        DatabaseService.TrimExpiredCache();
        Check(db.QuerySingle<int>("SELECT COUNT(*) FROM CacheEntry WHERE Key='hardening_expired'") == 0 && db.QuerySingle<int>("SELECT COUNT(*) FROM CacheEntry WHERE Key='hardening_valid'") == 1, "Maintenance removes expired cache while preserving live cache");
        db.Execute("DELETE FROM CacheEntry WHERE Key='hardening_valid';");

        string backup = Path.Combine(AppConfig.CacheFolder, "backup;unicode 数据.db");
        try
        {
            DatabaseService.BackupDatabase(backup);
            using var copy = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = backup, Pooling = false }.ToString());
            copy.Open();
            Check(copy.QuerySingle<string>("PRAGMA integrity_check;") == "ok", "Online backup supports Unicode and semicolon paths and passes integrity verification");
        }
        finally { File.Delete(backup); }
        Check(File.Exists(Path.Combine(AppContext.BaseDirectory, "x64", "7z.dll")) && !File.Exists(Path.Combine(AppContext.BaseDirectory, "x86", "7z.dll")) && !File.Exists(Path.Combine(AppContext.BaseDirectory, "arm64", "7z.dll")), "x64 publish retains its working archive library and omits other architectures");
        return checks.ToArray();
    }
}
