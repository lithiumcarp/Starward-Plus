using System.IO;
using System.IO.Pipes;
using System.Net.Http;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Starward.Features.RPC;

internal class NamedPipesConnectionFactory
{
    private readonly string pipeName;
    private readonly Func<uint?> expectedServer;

    public NamedPipesConnectionFactory(string pipeName, Func<uint?>? expectedServer = null)
    {
        this.pipeName = pipeName;
        this.expectedServer = expectedServer ?? (() => App.FindInstanceForKey(PlusIdentity.RpcInstanceKey)?.ProcessId);
    }

    public async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext _, CancellationToken cancellationToken = default)
    {
        var clientStream = new NamedPipeClientStream(serverName: ".",
                                                     pipeName: this.pipeName,
                                                     direction: PipeDirection.InOut,
                                                     options: PipeOptions.WriteThrough | PipeOptions.Asynchronous,
                                                     impersonationLevel: TokenImpersonationLevel.Anonymous);

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            await clientStream.ConnectAsync(timeout.Token).ConfigureAwait(false);
            if (expectedServer() is not { } expectedPid || !GetNamedPipeServerProcessId(clientStream.SafePipeHandle, out uint pid) || pid != expectedPid)
                throw new IOException("RPC server identity verification failed.");
            return clientStream;
        }
        catch
        {
            clientStream.Dispose();
            throw;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);

}
