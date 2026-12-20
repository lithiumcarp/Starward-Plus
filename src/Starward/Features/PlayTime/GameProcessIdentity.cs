using Microsoft.Win32.SafeHandles;
using Starward.Setup.Core;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Starward.Features.PlayTime;

internal static class GameProcessIdentity
{
    private static readonly int SessionId = Process.GetCurrentProcess().SessionId;

    internal static bool Matches(Process process, string executable)
    {
        try
        {
            if (process.HasExited || process.SessionId != SessionId) return false;
            using var handle = OpenProcess(0x1000, false, process.Id); // QueryLimitedInformation also supports elevated games.
            if (handle.IsInvalid) return false;
            var path = new StringBuilder(32768);
            int length = path.Capacity;
            if (!QueryFullProcessImageName(handle, 0, path, ref length)) return false;
            return string.Equals(GamePathBoundary.ResolveLinks(path.ToString()), GamePathBoundary.ResolveLinks(executable), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder name, ref int size);
}
