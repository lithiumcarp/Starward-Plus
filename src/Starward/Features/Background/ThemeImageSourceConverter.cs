using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System;

namespace Starward.Features.Background;

public static class ThemeImageSourceConverter
{
    public static ImageSource? FromUri(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) ? new BitmapImage(uri) : null;
}
