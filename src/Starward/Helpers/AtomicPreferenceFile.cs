using System;
using System.IO;
using System.Threading;

namespace Starward.Helpers;

internal static class AtomicPreferenceFile
{
    private static readonly Lock WriteLock = new();

    internal static void Write(string path, string value)
    {
        lock (WriteLock) WriteCore(path, value);
    }

    private static void WriteCore(string path, string value)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, value);
            for (int attempt = 0; ; attempt++)
            {
                try { File.Move(temporary, path, true); return; }
                catch (Exception ex) when (attempt < 4 &&
                    ex is IOException or UnauthorizedAccessException &&
                    (ex.HResult & 0xffff) is 5 or 32 or 33)
                {
                    // File system filters can briefly hold a just-written file.
                    // Bound the total wait to 150 ms; permanent errors still propagate.
                    Thread.Sleep(10 << attempt);
                }
            }
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
