using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;

namespace Starward.Helpers;

/// <summary>Only an explicitly opted-in game surface owns these resources.</summary>
internal static class GameTypography
{
    private static readonly ConditionalWeakTable<FrameworkElement, Scope> Scopes = new();
    private static readonly Dictionary<string, FontFamily?> Fonts = new();
    internal static long ScanCountFor(FrameworkElement root) => Scopes.TryGetValue(root, out var scope) ? scope.ScanCount : 0;

    internal static FontFamily? ForGame(string? gameBiz)
    {
        var descriptor = GameFontPolicy.ForGame(gameBiz);
        if (descriptor is null) return null;
        if (Fonts.TryGetValue(descriptor.FileName, out var cached)) return cached;
        var font = ReadFont(descriptor, Path.Combine(AppContext.BaseDirectory, "Assets", "Font", "Game", descriptor.FileName));
        Fonts[descriptor.FileName] = font;
        return font;
    }

    internal static FontFamily? ReadFont(GameFontDescriptor descriptor, string path)
    {
        FontFamily? font = null;
        try
        {
            using var stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[12];
            if (stream.Read(header) == 12 && stream.Length > 1024 &&
                ((header[0] == 0 && header[1] == 1 && header[2] == 0 && header[3] == 0) ||
                 (header[0] == 'O' && header[1] == 'T' && header[2] == 'T' && header[3] == 'O')))
                font = new FontFamily($"ms-appx:///Assets/Font/Game/{descriptor.FileName}#{descriptor.Family}, {FontFamily.XamlAutoFontFamily.Source}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        return font;
    }

    internal static void ApplyPage(Page page, string? gameBiz) =>
        Apply(page, GameFontPolicy.IsGamePage(page.GetType().Name) ? gameBiz : null);

    internal static void Apply(FrameworkElement root, string? gameBiz)
    {
        if (Scopes.TryGetValue(root, out var previous))
        {
            if (previous.Uses(ForGame(gameBiz))) return;
            previous.Restore();
            Scopes.Remove(root);
        }
        if (ForGame(gameBiz) is not FontFamily font) return;
        Scopes.Add(root, new Scope(root, font));
    }

    // The main view feedback scan already visits every launcher child. Let it
    // pick up dynamic text too, while standalone pages keep their own timer.
    internal static Action<DependencyObject>? JoinScan(DependencyObject root)
    {
        if (root is not Features.GameLauncher.GameLauncherPage page || !Scopes.TryGetValue(page,out var scope)) return null;
        return scope.Join();
    }

    private sealed class Scope
    {
        internal bool Uses(FontFamily? value) => ReferenceEquals(value, _font);
        internal long ScanCount { get; private set; }
        private readonly FrameworkElement _root;
        private readonly Dictionary<object, object> _resources = new();
        private readonly object? _originalFont;
        private readonly FontFamily _font;
        private readonly ConditionalWeakTable<DependencyObject, SavedFont> _savedFonts = new();
        private readonly List<WeakReference<DependencyObject>> _textNodes = new();
        private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _timer;
        private bool _scanning;

        private sealed record SavedFont(DependencyProperty Property, object Original);

        internal Scope(FrameworkElement root, FontFamily font)
        {
            _root = root;
            _font = font;
            if (root is Control control)
            {
                _originalFont = control.ReadLocalValue(Control.FontFamilyProperty);
                control.FontFamily = font;
            }
            SetResource("ContentControlThemeFontFamily", font);
            // Preserve existing implicit styles; explicit icon and monospace styles
            // are never touched. Dynamic text gets this same local style on creation.
            var textStyle = new Style(typeof(TextBlock));
            if (root.Resources.TryGetValue(typeof(TextBlock), out var existing) && existing is Style style) textStyle.BasedOn = style;
            textStyle.Setters.Add(new Setter(TextBlock.FontFamilyProperty, font));
            SetResource(typeof(TextBlock), textStyle);
            _timer = root.DispatcherQueue.CreateTimer();
            _timer.Interval = TimeSpan.FromMilliseconds(120);
            _timer.IsRepeating = false;
            _timer.Tick += OnTick;
            root.Loaded += OnLoaded;
            root.Unloaded += OnUnloaded;
            root.LayoutUpdated += OnLayout;
            if (root.IsLoaded || root is not Features.GameLauncher.GameLauncherPage) Scan();
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            _root.LayoutUpdated -= OnLayout;
            _root.LayoutUpdated += OnLayout;
            Scan();
        }
        private void OnUnloaded(object sender, RoutedEventArgs e) { _timer.Stop(); _root.LayoutUpdated -= OnLayout; ReleaseTextNodes(); }
        private void OnLayout(object? sender, object e) { if (!_scanning && !_timer.IsRunning) _timer.Start(); }
        private void OnTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args) => Scan();
        private void Scan()
        {
            if (_scanning) return;
            _scanning = true;
            ScanCount++;
            try
            {
                _textNodes.RemoveAll(weak => !weak.TryGetTarget(out var node) || !_savedFonts.TryGetValue(node, out _));
                Visit(_root);
            }
            finally { _scanning = false; }
        }
        internal Action<DependencyObject> Join()
        {
            _timer.Stop();
            _textNodes.RemoveAll(weak => !weak.TryGetTarget(out var node) || !_savedFonts.TryGetValue(node, out _));
            return ApplyFont;
        }

        private void Visit(DependencyObject node)
        {
            ApplyFont(node);
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++) Visit(VisualTreeHelper.GetChild(node, i));
        }

        private void ApplyFont(DependencyObject node)
        {
            DependencyProperty? property = node switch
            {
                TextBlock => TextBlock.FontFamilyProperty,
                RichTextBlock => RichTextBlock.FontFamilyProperty,
                Control => Control.FontFamilyProperty,
                _ => null,
            };
            if (property is not null && !ReferenceEquals(node, _root) && !_savedFonts.TryGetValue(node, out _))
            {
                object local = node.ReadLocalValue(property);
                // Explicit icon/monospace/font bindings remain authoritative.
                if (ReferenceEquals(local, DependencyProperty.UnsetValue) && node.GetValue(property) is FontFamily current &&
                    !current.Source.Contains("Icons", StringComparison.OrdinalIgnoreCase) &&
                    !current.Source.Contains("Symbol", StringComparison.OrdinalIgnoreCase) &&
                    !current.Source.Contains("Consolas", StringComparison.OrdinalIgnoreCase) &&
                    !current.Source.Contains("Cascadia", StringComparison.OrdinalIgnoreCase))
                {
                    _savedFonts.Add(node, new SavedFont(property, local));
                    _textNodes.Add(new(node));
                    if (node is FrameworkElement element) element.Unloaded += OnTextUnloaded;
                    node.SetValue(property, _font);
                }
            }
        }

        private void SetResource(object key, object value)
        {
            // TryGetValue also resolves system/theme fallback resources. Only save
            // entries actually owned by this dictionary, so restore stays local.
            object old = DependencyProperty.UnsetValue;
            foreach (var pair in _root.Resources) if (Equals(pair.Key, key)) { old = pair.Value; break; }
            _resources[key] = old;
            _root.Resources[key] = value;
        }

        private void OnTextUnloaded(object sender, RoutedEventArgs e) { if (sender is DependencyObject node) ReleaseText(node); }
        private void ReleaseText(DependencyObject node)
        {
            if (node is FrameworkElement element) element.Unloaded -= OnTextUnloaded;
            if (!_savedFonts.TryGetValue(node, out var saved)) return;
            if (node.ReadLocalValue(saved.Property) is FontFamily font && font.Source == _font.Source)
            {
                if (ReferenceEquals(saved.Original, DependencyProperty.UnsetValue)) node.ClearValue(saved.Property);
                else node.SetValue(saved.Property, saved.Original);
            }
            _savedFonts.Remove(node);
        }
        private void ReleaseTextNodes()
        {
            foreach (var weak in _textNodes) if (weak.TryGetTarget(out var node)) ReleaseText(node);
            _textNodes.Clear();
        }

        internal void Restore()
        {
            _timer.Stop();
            _timer.Tick -= OnTick;
            _root.Loaded -= OnLoaded;
            _root.Unloaded -= OnUnloaded;
            _root.LayoutUpdated -= OnLayout;
            foreach (var (key, value) in _resources)
                if (ReferenceEquals(value, DependencyProperty.UnsetValue)) _root.Resources.Remove(key); else _root.Resources[key] = value;
            ReleaseTextNodes();
            if (_root is Control control)
            {
                if (ReferenceEquals(_originalFont, DependencyProperty.UnsetValue)) control.ClearValue(Control.FontFamilyProperty);
                else control.SetValue(Control.FontFamilyProperty, _originalFont);
            }
        }
    }
}
