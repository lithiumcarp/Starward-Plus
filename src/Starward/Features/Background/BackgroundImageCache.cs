using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.CompilerServices;
using Windows.Graphics.Imaging;
using Windows.UI;
using WinRT;

namespace Starward.Features.Background;

// Accessed on the UI dispatcher. XAML retains sources that are still on screen.
internal static class BackgroundImageCache
{
    internal sealed record Entry(SoftwareBitmapSource Source, Color? Accent, long Bytes, long Length, DateTime Modified);
    private static readonly Dictionary<string, Entry> Images = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<string> Recent = new();
    private static readonly ConditionalWeakTable<SoftwareBitmapSource, SoftwareBitmap> Owners = new();
    internal const long Budget = 64L * 1024 * 1024;
    internal static long Bytes => Images.Values.Sum(e => e.Bytes);
    internal static int Count => Images.Count;
    internal static int Hits { get; private set; }

    internal static void Clear() { Images.Clear(); Recent.Clear(); }

    internal static async Task<Entry> LoadAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var file = new FileInfo(path);
        if (Images.TryGetValue(path, out var cached) && cached.Length == file.Length && cached.Modified == file.LastWriteTimeUtc)
        {
            Recent.Remove(path);
            Recent.AddLast(path);
            Hits++;
            return cached;
        }
        using var stream = File.OpenRead(path);
        var decoder = await BitmapDecoder.CreateAsync(stream.AsRandomAccessStream());
        token.ThrowIfCancellationRequested();
        // Preserve native resolution through 4K and bound unusually large custom images.
        double ratio = Math.Min(1, 3840d / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
        var transform = new BitmapTransform
        {
            ScaledWidth = Math.Max(1, (uint)(decoder.PixelWidth * ratio)),
            ScaledHeight = Math.Max(1, (uint)(decoder.PixelHeight * ratio)),
            InterpolationMode = BitmapInterpolationMode.Fant,
        };
        var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            transform, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
        if (token.IsCancellationRequested) { bitmap.Dispose(); token.ThrowIfCancellationRequested(); }
        Color? accent;
        using (var buffer = bitmap.LockBuffer(BitmapBufferAccessMode.Read))
        using (var reference = buffer.CreateReference())
        {
            reference.As<AccentColorHelper.IMemoryBufferByteAccess>().GetBuffer(out nint ptr, out uint capacity);
            accent = AccentColorHelper.GetAccentColor(ptr, capacity, bitmap.PixelWidth, bitmap.PixelHeight);
        }
        var source = new SoftwareBitmapSource();
        try { await source.SetBitmapAsync(bitmap); }
        catch { source.Dispose(); bitmap.Dispose(); throw; }
        if (token.IsCancellationRequested) { source.Dispose(); bitmap.Dispose(); token.ThrowIfCancellationRequested(); }
        // WinUI may consume the media frame after SetBitmapAsync completes.
        // Closing the bitmap here invalidates frames still queued for display.
        Owners.Add(source, bitmap);
        var entry = new Entry(source, accent, (long)bitmap.PixelWidth * bitmap.PixelHeight * 4, file.Length, file.LastWriteTimeUtc);
        Images.Remove(path);
        Recent.Remove(path);
        if (entry.Bytes <= Budget)
        {
            while (Recent.First is { } first && (Images.Count >= 2 || Bytes + entry.Bytes > Budget))
            {
                Images.Remove(first.Value);
                Recent.RemoveFirst();
            }
            Images[path] = entry;
            Recent.AddLast(path);
        }
        return entry;
    }
}
