using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Windows.AppLifecycle;
using Serilog;
using Starward.Features.GameInstall;
using Starward.GameInstall;
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.IO.Pipes;
using System.Net;
using System.Net.Http;
using System.Security.AccessControl;
using System.Security.Principal;
using ZiggyCreatures.Caching.Fusion;

namespace Starward.Features.RPC;

public static class RpcRunner
{

    public static void Run(string[] args)
    {
        if (args.Length < 4 || args[1] is not RpcService.StartupMagic || !RpcStartupSecurity.ValidAuthorization(args[3]) || !int.TryParse(args[2], out int ownerPid))
        {
            return;
        }
        if (!AppConfig.IsAdmin || !AppInstance.FindOrRegisterForKey(PlusIdentity.RpcInstanceKey).IsCurrent)
        {
            return;
        }

        SecurityIdentifier ownerSid;
        try
        {
            var owner = Process.GetProcessById(ownerPid);
            var registered = App.FindInstanceForKey(PlusIdentity.MainInstanceKey);
            if (registered?.ProcessId != (uint)ownerPid || owner.SessionId != Process.GetCurrentProcess().SessionId ||
                !string.Equals(owner.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) return;
            ownerSid = RpcStartupSecurity.UserSid(owner);
            owner.EnableRaisingEvents = true;
            owner.Exited += (_, _) => Environment.Exit(0);
            if (owner.HasExited) return;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return; }
        string authorization = args[3];
        RpcService.UseAuthorization(authorization);


        var builder = WebApplication.CreateBuilder(Array.Empty<string>());

        var logFolder = PlusIdentity.Paths.Logs;
        Directory.CreateDirectory(logFolder);
        var logFile = Path.Combine(logFolder, $"StarwardPlus_{DateTime.Now:yyMMdd}.log");
        Log.Logger = new LoggerConfiguration().WriteTo.File(path: logFile, shared: true, outputTemplate: $$"""[{Timestamp:HH:mm:ss.fff}] [{Level:u4}] [Starward Plus RPC ({{Environment.ProcessId}})] {SourceContext} {ExtraContext}{NewLine}{Message}{NewLine}{Exception}{NewLine}""")
                                              .Enrich.FromLogContext()
                                              .MinimumLevel.Override("Microsoft.AspNetCore", Serilog.Events.LogEventLevel.Warning)
                                              .MinimumLevel.Override("Microsoft.Hosting.Lifetime", Serilog.Events.LogEventLevel.Warning)
                                              .MinimumLevel.Override("ZiggyCreatures.Caching.Fusion", Serilog.Events.LogEventLevel.Error)
                                              .CreateLogger();
        Log.Information($"Welcome to Starward Plus RPC v{AppConfig.AppVersion}\r\nSystem: {Environment.OSVersion}");

        builder.WebHost.ConfigureKestrel(serverOptions =>
        {
            serverOptions.ListenNamedPipe(RpcService.PipeName, listenOptions =>
            {
                listenOptions.Protocols = HttpProtocols.Http2;
            });
        }).UseNamedPipes(options =>
        {
            options.PipeSecurity = RpcStartupSecurity.CreatePipeSecurity(ownerSid);
            options.CurrentUserOnly = false;
        });

        builder.Services.AddGrpc(options =>
        {
            options.EnableDetailedErrors = true;
            options.ResponseCompressionLevel = CompressionLevel.NoCompression;
        });

        builder.Services.AddHttpClient().ConfigureHttpClientDefaults(config =>
        {
            config.RemoveAllLoggers();
            config.ConfigureHttpClient(client =>
            {
                client.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrHigher;
                client.DefaultRequestHeaders.Add("User-Agent", $"StarwardPlus.RPC/{AppConfig.AppVersion}");
            });
            config.ConfigurePrimaryHttpMessageHandler(GetDefaultSocketsHttpHandler);
        });

        builder.Logging.ClearProviders();
        builder.Logging.AddSerilog(Log.Logger, dispose: true);

        builder.Services.AddMemoryCache();
        builder.Services.AddStarwardGameInstall();
        builder.Services.AddFusionCache().WithDefaultEntryOptions(op =>
                                         {
                                             op.Duration = TimeSpan.FromMinutes(5);
                                             op.EagerRefreshThreshold = 0.6f;
                                             op.AllowStaleOnReadOnly = true;
                                         });


        var app = builder.Build();

            app.Use(async (context, next) =>
            {
                if (!RpcStartupSecurity.Authorizes(context.Request.Headers.Authorization.ToString(), authorization))
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return;
                }
                await next(context);
            });
        app.MapGrpcService<GameInstallController>();

        app.Run();
    }



    private static SocketsHttpHandler GetDefaultSocketsHttpHandler()
    {
        return new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            EnableMultipleHttp2Connections = true,
            EnableMultipleHttp3Connections = true,
        };
    }




}
