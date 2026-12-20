using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using CommunityToolkit.WinUI.Helpers;
using Microsoft.Extensions.Logging;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Starward.Core.HoYoPlay;
using Starward.Features.Codec;
using Starward.Features.ViewHost;
using Starward.Helpers;
using System;
using System.Collections.ObjectModel;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.System;
using Windows.UI;
using WinRT;


namespace Starward.Features.Background;

[INotifyPropertyChanged]
public sealed partial class AppBackground : UserControl
{

    public static AppBackground Current { get; private set; }
    internal static void RestoreCurrentAfterVerification(AppBackground background) => Current = background;


    private readonly ILogger<AppBackground> _logger = AppConfig.GetLogger<AppBackground>();

    private readonly BackgroundService _backgroundService = AppConfig.GetService<BackgroundService>();


    public AppBackground()
    {
        Current = this;
        this.InitializeComponent();
        this.Unloaded += AppBackground_Unloaded;
        this.Loaded += (_, _) => { _unloaded = false; MotionPreferences.Changed += MotionPreferences_Changed; RuntimeBudget.Changed += ApplyBudget; };
        WeakReferenceMessenger.Default.Register<MainWindowStateChangedMessage>(this, OnMainWindowStateChanged);
    }



    private void AppBackground_Unloaded(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        _unloaded = true;
        CancelPreload();
        BackgroundImageCache.Clear();
        ++_imageRequest;
        _updateCancelTokenSource?.Cancel();
        _updateCancelTokenSource?.Dispose();
        _updateCancelTokenSource = null;
        MotionPreferences.Changed -= MotionPreferences_Changed;
        RuntimeBudget.Changed -= ApplyBudget;
        if (_canvasDevice is not null) _canvasDevice.DeviceLost -= CanvasDevice_DeviceLost;
        _canvasDevice = null;
        DisposeVideoResource();
        WeakReferenceMessenger.Default.UnregisterAll(this);
    }



    public GameId CurrentGameId
    {
        get; set
        {
            if (field is not null && value is not null && field.ToString() == value.ToString()) return;
            _previousSelection = _recentSelection;
            _recentSelection = value;
            field = value;
            CancelPreload();
            ++_imageRequest;
            SetTheme(null, null);
            _lastBackgroundFile = null;
            _needsGameArtwork = true;
            _ = UpdateBackgroundAsync();
        }
    }

    public ImageSource? PlaceholderImageSource
    {
        get; set
        {
            SetProperty(ref field, value);
        }
    }

    public ImageSource? BackgroundImageSource
    {
        get; set
        {
            if (!SetProperty(ref field, value)) return;
            SetTheme(null, null);
            if (value is not null) _ = PresentBackgroundAsync(value);
        }
    }

    private bool _needsGameArtwork;
    private object? _themeSource;
    private Uri? _requestedTheme;
    private string? _videoTheme;
    private void SetTheme(object? owner, string? url)
    {
        _themeSource = owner;
        _requestedTheme = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri : null;
        TransitionPresenter.SetTitle(owner, _requestedTheme);
    }

    public bool IsUpdateBackgroundRunning { get; set => SetProperty(ref field, value); }

    public ObservableCollection<GameBackgroundModel>? GameBackgrounds { get; set => SetProperty(ref field, value); }

    public GameBackgroundModel? CurrentGameBackground { get; set => SetProperty(ref field, value); }


    private bool _unloaded;
    private bool _videoHasPresented;
    private bool _windowSuspended;
    private long _imageRequest;
    public BackgroundTransitionPresenter BackgroundPresenter => TransitionPresenter;
    public int VideoFramesDrawn { get; private set; }
    public int VideoPresentations { get; private set; }
    public bool HasVideoResources => _mediaPlayer is not null || _videoSurface is not null;
    internal string VideoDiagnosticState => $"drawn={VideoFramesDrawn}, presented={VideoPresentations}, suspended={_windowSuspended}, intent={IsVideoPlaying}, playback={_mediaPlayer?.PlaybackSession.PlaybackState}";
    internal Task PreviewBackgroundAsync(string file) => SetImageBackgroundAsync(file, RefreshCancellationToken());
    internal void PreviewVideo(string file) { DisposeVideoResource(); StartMediaPlayer(file); }
    internal void ReleasePreviewVideo() => DisposeVideoResource();

    private GameId? _previousSelection;
    private GameId? _recentSelection;
    private CancellationTokenSource? _preloadCancellation;
    private void CancelPreload()
    {
        _preloadCancellation?.Cancel();
        _preloadCancellation?.Dispose();
        _preloadCancellation = null;
    }

    internal async Task PreloadNearbyAsync(IReadOnlyList<GameId> games, GameId? selected)
    {
        CancelPreload();
        if (_unloaded || selected is null || games.Count < 2) return;
        var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        _preloadCancellation = cancellation;
        var token = cancellation.Token;
        try
        {
            await Task.Delay(1100, token);
            while (IsUpdateBackgroundRunning || TransitionPresenter.IsTransitioning)
                await Task.Delay(100, token);
            if (CurrentGameId == selected && GameBackgrounds is { Count: > 0 } catalogue)
                Setting.StorageCare.RecordCatalogue(selected.ToString(),catalogue.SelectMany(g =>
                    new[] { g.GameBackground.Background?.Url, g.GameBackground.Video?.Url }));
            int index = games.ToList().FindIndex(g => g == selected);
            if (index < 0 || _windowSuspended || RuntimeBudget.Reduced || BackgroundImageCache.UnderPressure) return;
            var neighbours = new[] { games[(index + 1) % games.Count], games[(index + games.Count - 1) % games.Count] };
            // Preload the most likely return target last so LRU retains it.
            var targets = neighbours.Distinct().ToList();
            if (selected == _recentSelection && _previousSelection is { } last && last != selected && games.Contains(last))
            {
                targets.Remove(last);
                if (targets.Count >= 2) targets.RemoveAt(1);
                targets.Add(last);
            }
            foreach (var game in targets)
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    _ = GameTypography.ForGame(game.GameBiz.Value);
                    string? file = null;
                    if (BackgroundService.TryGetCustomBgFilePath(game, out var custom))
                    {
                        if (!BackgroundService.FileIsSupportedVideo(custom)) file = custom;
                    }
                    else
                    {
                        var (_, background) = await _backgroundService.GetGameBackgroundsAsync(game, token);
                        if (background is not null)
                        {
                            file = await _backgroundService.GetBackgroundFileAsync(background.GameBackground.Background.Url, token);
                            if (Uri.TryCreate(background.GameBackground.Theme?.Url, UriKind.Absolute, out var title))
                                await FileCache.GetFromCacheAsync(title.ToString(), false, token);
                        }
                    }
                    if (file is not null) await BackgroundImageCache.LoadAsync(file, token);
                    token.ThrowIfCancellationRequested();
                    if (AppConfig.EnableBannerAndPost)
                    {
                        var service = AppConfig.GetService<Starward.GameInstall.HoYoPlayService>();
                        var content = await service.GetGameContentAsync(game, token);
                        if (content?.Banners?.FirstOrDefault()?.Image?.Url is { Length: > 0 } banner)
                            await FileCache.GetFromCacheAsync(banner, false, token);
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { _logger.LogDebug(ex, "Prepare nearby game {Game}", game); }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _logger.LogDebug(ex, "Prepare nearby game assets"); }
        finally
        {
            if (ReferenceEquals(_preloadCancellation, cancellation)) _preloadCancellation = null;
            cancellation.Dispose();
        }
    }

    private async Task PresentBackgroundAsync(ImageSource source)
    {
        long request = ++_imageRequest;
        try
        {
            // x:Bind calls this during Loading. A cached FileStream can complete
            // SetSourceAsync's read callback inline and reenter XAML layout.
            // Leave that binding callback before calling the native decoder.
            await Task.Yield();
            if (_unloaded || request != _imageRequest) return;
            if (source is BitmapImage bitmap && bitmap.PixelWidth == 0 && bitmap.UriSource is Uri uri)
            {
                // BitmapImage can defer URI decoding until attached to an Image.
                // Decode explicitly instead of waiting for an unattached ImageOpened.
                string imagePath = uri.Scheme == "ms-appx"
                    ? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, Uri.UnescapeDataString(uri.AbsolutePath).TrimStart('/').Replace('/', Path.DirectorySeparatorChar)))
                    : uri.LocalPath;
                if (uri.Scheme == "ms-appx" && !imagePath.StartsWith(Path.GetFullPath(AppContext.BaseDirectory), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Bundled background path escaped the application directory.");
                // StorageFile can synchronously pump COM messages before returning
                // its async operation. This entry runs from x:Bind initialization;
                // avoid that shell/storage RPC reentrancy by opening the local file
                // directly, as the ordinary decoded-image path already does.
                using var file = File.OpenRead(imagePath);
                using var stream = file.AsRandomAccessStream();
                await bitmap.SetSourceAsync(stream);
                if (_unloaded || request != _imageRequest) return;
                await TransitionPresenter.PresentAsync(bitmap, ReferenceEquals(source, _themeSource) ? _requestedTheme : null);
                return;
            }
            if (_unloaded || request != _imageRequest) return;
            await TransitionPresenter.PresentAsync(source, ReferenceEquals(source, _themeSource) ? _requestedTheme : null);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Present background");
            if (!_unloaded && request == _imageRequest && TransitionPresenter.CurrentSource is ImageSource valid)
                BackgroundImageSource = valid;
        }
    }

    private void ApplyBudget()
    {
        if (_unloaded) return;
        if (RuntimeBudget.Reduced) { CancelPreload(); BackgroundImageCache.Clear(); }
        try { MotionPreferences_Changed(this, EventArgs.Empty); }
        catch (Exception ex) { _logger.LogDebug(ex,"Switch wallpaper budget"); }
    }

    private void MotionPreferences_Changed(object? sender, EventArgs e)
    {
        SetDepth(_depthFocused, false);
        if (_mediaPlayer is null) return;
        if (!_windowSuspended && !RuntimeBudget.Reduced && IsVideoPlaying && (!_videoHasPresented || MotionPreferences.Full)) _mediaPlayer.Play();
        else _mediaPlayer.Pause();
    }

    private bool _depthFocused;
    private void WallpaperPlane_SizeChanged(object sender, Microsoft.UI.Xaml.SizeChangedEventArgs args)
    {
        var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(WallpaperPlane);
        visual.CenterPoint = new((float)args.NewSize.Width / 2, (float)args.NewSize.Height / 2, 0);
    }

    internal void SetDepth(bool focused, bool animate = true)
    {
        if (animate && focused == _depthFocused) return;
        _depthFocused = focused;
        var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(WallpaperPlane);
        float zoom = focused || !MotionPreferences.Enabled ? 1 : MotionPreferences.Full ? 1.05f : 1.02f;
        var target = new System.Numerics.Vector3(zoom, zoom, 1);
        var duration = animate ? MotionPreferences.Duration(360, 150) : TimeSpan.Zero;
        if (duration == TimeSpan.Zero)
        {
            visual.StopAnimation("Scale");
            visual.Scale = target;
            return;
        }
        using var ease = visual.Compositor.CreateCubicBezierEasingFunction(new(.2f, 0), new(0, 1));
        using var scale = visual.Compositor.CreateVector3KeyFrameAnimation();
        scale.InsertKeyFrame(1, target, ease);
        scale.Duration = duration;
        visual.StartAnimation("Scale", scale);
    }

    private string? _lastBackgroundUrl;

    private string? _lastBackgroundFile;

    private CancellationTokenSource? _updateCancelTokenSource;


    private void HandleBackgroundFailure(Exception ex, CancellationToken cancellationToken)
    {
        if (!IsCurrentRequest(cancellationToken)) return;
        _logger.LogError(ex, "Update background image");
        InAppToast.MainWindow?.Warning(Lang.AppBackground_ImageDecodingFailed);
        if (_needsGameArtwork || (TransitionPresenter.CurrentSource is null && CurrentGameId is null))
        {
            InitializeBackgroundImage();
            _needsGameArtwork = false;
        }
    }

    private bool IsCurrentRequest(CancellationToken token) => !_unloaded && !token.IsCancellationRequested &&
        _updateCancelTokenSource is not null && token == _updateCancelTokenSource.Token;

    private CancellationToken RefreshCancellationToken(bool retirePendingVideo = true)
    {
        CancelPreload();
        if (retirePendingVideo && _mediaPlayer is not null && !_videoHasPresented)
        {
            DisposeVideoResource();
            _lastBackgroundFile = null;
        }
        _updateCancelTokenSource?.Cancel();
        _updateCancelTokenSource?.Dispose();
        _updateCancelTokenSource = new();
        return _updateCancelTokenSource.Token;
    }



    private void InitializeBackgroundImage()
    {
        try
        {
            if (CurrentGameId is null)
            {
                BackgroundImageSource = new BitmapImage(new Uri("ms-appx:///Assets/Image/UI_CutScene_1130320101A.png"));
                return;
            }
            var file = BackgroundService.GetLastAppBackgroundFile(CurrentGameId);
            if (file != null && !BackgroundService.FileIsSupportedVideo(file))
            {
                BackgroundImageSource = new BitmapImage(new Uri(file));
                try
                {
                    string? hex = AppConfig.AccentColor;
                    if (!string.IsNullOrWhiteSpace(hex))
                    {
                        Color color = ColorHelper.ToColor(hex);
                        AccentColorHelper.ChangeAppAccentColor(color);
                    }
                }
                catch { }
            }
            else
            {
                // A transparent cover avoids displaying another game's artwork
                // while this game's first image or video frame loads.
                BackgroundImageSource = new WriteableBitmap(1, 1);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Initialize background image");
        }

    }


    public async Task UpdateBackgroundAsync()
    {
        if (_unloaded) return;
        CancellationToken cancellationToken = RefreshCancellationToken(false);
        try
        {
            // Navigation can originate inside a XAML binding callback.
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            if (_mediaPlayer is not null && _videoGame != CurrentGameId?.ToString()) DisposeVideoResource();
            IsUpdateBackgroundRunning = true;
            GameBackgrounds = null;
            CurrentGameBackground = null;


            if (CurrentGameId is null)
            {
                DisposeVideoResource();
                InitializeBackgroundImage();
                _needsGameArtwork = false;
                return;
            }

            try
            {
                if (BackgroundService.TryGetCustomBgFilePath(CurrentGameId, out string? path))
                {
                    if (BackgroundService.FileIsSupportedVideo(path))
                    {
                        DisposeVideoResource();
                        StartMediaPlayer(path);
                        _lastBackgroundFile = path;
                    }
                    else
                    {
                        await SetImageBackgroundAsync(path, cancellationToken);
                    }
                    _needsGameArtwork = false;
                    return;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Load custom background");
                throw;
            }

            await UpdateGameBackgroundAsync(cancellationToken);

        }
        catch (OperationCanceledException) { }
        catch (Exception) when (!IsCurrentRequest(cancellationToken)) { }
        catch (COMException ex) when (ex.HResult == -2003292277)
        {
            // 0x88982F8B
            if (Path.GetExtension(_lastBackgroundUrl)?.StartsWith(".webp", StringComparison.OrdinalIgnoreCase) ?? false)
            {
                InAppToast.MainWindow?.ShowWithButton(InfoBarSeverity.Warning,
                                                      Lang.AppBackground_ImageDecodingFailed,
                                                      Lang.AppBackground_PleaseInstallTheWebPImageExtension,
                                                      Lang.SettingPage_Download,
                                                      async () => await Launcher.LaunchUriAsync(new("https://apps.microsoft.com/detail/9pg2dk419drg")));
            }
            else
            {
                InAppToast.MainWindow?.Warning(Lang.AppBackground_ImageDecodingFailed);
            }
            _logger.LogError(ex, "Cannot decode image: '{path}'", _lastBackgroundUrl);
        }
        catch (Exception ex)
        {
            HandleBackgroundFailure(ex, cancellationToken);
        }
        finally
        {
            if (IsCurrentRequest(cancellationToken))
            {
                IsUpdateBackgroundRunning = false;
            }
        }
    }


    private async Task UpdateGameBackgroundAsync(CancellationToken cancellationToken)
    {
        var lookup = _backgroundService.GetGameBackgroundsAsync(CurrentGameId, cancellationToken);
        if (!lookup.IsCompleted && TransitionPresenter.CurrentSource is null)
        {
            try { await lookup.WaitAsync(TimeSpan.FromSeconds(1), cancellationToken); }
            catch (TimeoutException) when (!lookup.IsCompleted)
            {
                cancellationToken.ThrowIfCancellationRequested();
                InitializeBackgroundImage();
            }
        }
        (var models, var selected) = await lookup;
        cancellationToken.ThrowIfCancellationRequested();
        GameBackgrounds = new(models);
        if (selected is not null)
        {
            if (selected.Type is 1 && selected.GameBackground.Type is GameBackground.BACKGROUND_TYPE_VIDEO)
            {
                _lastBackgroundUrl = selected.GameBackground.Video.Url;
                await SetVideoBackgroundAsync(selected.GameBackground, cancellationToken);
            }
            else
            {
                _lastBackgroundUrl = selected.GameBackground.Background.Url;
                await SetImageBackgroundAsync(selected.GameBackground, cancellationToken);
            }
        }
        else if (_needsGameArtwork) InitializeBackgroundImage();
        cancellationToken.ThrowIfCancellationRequested();
        _needsGameArtwork = false;
        CurrentGameBackground = selected;
        SaveGameBackgroundSetting();
    }


    private async Task SetImageBackgroundAsync(GameBackground gameBackground, CancellationToken cancellationToken = default)
    {
        CancellationToken token = cancellationToken.CanBeCanceled ? cancellationToken : RefreshCancellationToken();
        try
        {
            if (!cancellationToken.CanBeCanceled)
            {
                IsUpdateBackgroundRunning = true;
            }
            string file = await _backgroundService.GetBackgroundFileAsync(gameBackground.Background.Url, token);
            await SetImageBackgroundAsync(file, token);
            token.ThrowIfCancellationRequested();
            SetTheme(BackgroundImageSource, gameBackground.Theme?.Url);
        }
        finally
        {
            if (!cancellationToken.CanBeCanceled)
            {
                IsUpdateBackgroundRunning = false;
            }
        }
    }


    private async Task SetImageBackgroundAsync(string file, CancellationToken cancellationToken)
    {
        if (_lastBackgroundFile == file || (BackgroundImageSource is BitmapImage { UriSource: { IsFile: true } cached } &&
            string.Equals(cached.LocalPath, file, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }
        var image = await BackgroundImageCache.LoadAsync(file, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        DisposeVideoResource();
        SetTheme(null, null);
        BackgroundImageSource = image.Source;
        Color? color = image.Accent;
        _ = ApplyAccentAfterSelectionAsync(color,cancellationToken);
        _lastBackgroundFile = file;
        if (CurrentGameId is not null) AppConfig.SetBg(CurrentGameId, Path.GetFileName(file));
    }


    private async Task ApplyAccentAfterSelectionAsync(Color? color, CancellationToken token)
    {
        try
        {
            await Task.Delay(155,token);
            if (!IsCurrentRequest(token)) return;
            AccentColorHelper.ChangeAppAccentColor(color);
            AppConfig.AccentColor = color?.ToHex();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _logger.LogWarning(ex,"Apply wallpaper color"); }
    }

    private async Task SetVideoBackgroundAsync(GameBackground gameBackground, CancellationToken cancellationToken = default)
    {
        CancellationToken token = cancellationToken.CanBeCanceled ? cancellationToken : RefreshCancellationToken();
        try
        {
            if (!cancellationToken.CanBeCanceled)
            {
                IsUpdateBackgroundRunning = true;
            }
            string filePath = await _backgroundService.GetBackgroundFileAsync(gameBackground.Video.Url, token);
            token.ThrowIfCancellationRequested();
            if (_lastBackgroundFile == filePath)
            {
                return;
            }
            await ChangeAccentColorToImageFileAsync(gameBackground.Background.Url, token);
            token.ThrowIfCancellationRequested();
            DisposeVideoResource();
            _videoTheme = gameBackground.Theme?.Url;
            SetTheme(null, null);
            StartMediaPlayer(filePath);
            _lastBackgroundFile = filePath;
        }
        finally
        {
            if (!cancellationToken.CanBeCanceled)
            {
                IsUpdateBackgroundRunning = false;
            }
        }

    }


    private void SaveGameBackgroundSetting()
    {
        if (CurrentGameId is null) return;
        if (GameBackgrounds != null && CurrentGameBackground != null)
        {
            int index = GameBackgrounds.IndexOf(CurrentGameBackground);
            if (index >= 0)
            {
                string content = $"{index};{string.Join(';', GameBackgrounds.Select(x => $"{x.Id},{x.Type}"))}";
                AppConfig.SetGameBackground(CurrentGameId, content);
            }
        }
        else
        {
            AppConfig.SetGameBackground(CurrentGameId, null);
        }
    }


    private void CanvasDevice_DeviceLost(CanvasDevice sender, object args)
    {
        if (_unloaded) return;
        try
        {
            DispatcherQueue?.TryEnqueue(() =>
            {
                if (_unloaded || !ReferenceEquals(_canvasDevice, sender)) return;
                sender.DeviceLost -= CanvasDevice_DeviceLost;
                _canvasDevice = null;
                _logger.LogWarning("Background video device lost; reloading artwork");
                DisposeVideoResource();
                _lastBackgroundUrl = null;
                _lastBackgroundFile = null;
                _ = UpdateBackgroundAsync();

            });
        }
        catch { }
    }


    #region Video


    private MediaPlayer? _mediaPlayer;
    private CanvasDevice? _canvasDevice;
    private string? _videoGame;

    private CanvasDevice VideoDevice()
    {
        if (_canvasDevice is null)
        {
            _canvasDevice = CanvasDevice.GetSharedDevice();
            _canvasDevice.DeviceLost += CanvasDevice_DeviceLost;
        }
        return _canvasDevice;
    }

    private CanvasRenderTarget? _videoSurface;

    private CompositionGraphicsDevice? _videoGraphics;
    private CompositionDrawingSurface? _videoFrame;

    private SemaphoreSlim _videoSemaphore = new SemaphoreSlim(1, 1);

    public bool IsVideoPlaying { get; set => SetProperty(ref field, value); }

    public int VideoBgVolume
    {
        get; set
        {
            if (SetProperty(ref field, value))
            {
                _mediaPlayer?.Volume = Math.Clamp(value / 100.0, 0, 1);
                AppConfig.VideoBgVolume = value;
            }
        }
    } = Math.Clamp(AppConfig.VideoBgVolume, 0, 100);


    public async void PlayPauseVideo()
    {
        try
        {
            if (CurrentGameBackground is null)
            {
                return;
            }
            if (CurrentGameBackground.GameBackground.Type is not GameBackground.BACKGROUND_TYPE_VIDEO)
            {
                return;
            }
            CurrentGameBackground.Type = CurrentGameBackground.Type is 1 ? 0 : 1;
            SaveGameBackgroundSetting();
            if (CurrentGameBackground.Type is 1)
            {
                await SetVideoBackgroundAsync(CurrentGameBackground.GameBackground);
            }
            else
            {
                await SetImageBackgroundAsync(CurrentGameBackground.GameBackground);
            }
        }
        catch { }
    }


    private void StartMediaPlayer(string file)
    {
        if (_unloaded) return;
        _videoGame = CurrentGameId?.ToString();
        _videoHasPresented = false;
        SetTheme(null, null);
        if (Path.GetExtension(file).Equals(".webm", StringComparison.OrdinalIgnoreCase))
        {
            bool decoderInstalled = VP9Helper.IsVP9DecoderInstalled();
            bool vp8 = VP9Helper.IsVP8VideoFile(file);
            if (vp8)
            {
                if (!decoderInstalled)
                {
                    _needToInstallVp9VideoExtension = true;
                }
            }
            else
            {
                bool highProfileOrRgb = VP9Helper.IsVP9HighProfileOrRGB(file);
                if (!decoderInstalled || highProfileOrRgb)
                {
                    VP9Helper.RegisterVP9Decoder(true);
                }
                if (!decoderInstalled && !highProfileOrRgb)
                {
                    SuggestToInstallVP9Decoder();
                }
            }
        }
        VP9Helper.RegisterVorbisDecoder();
        _mediaPlayer = new MediaPlayer
        {
            AutoPlay = false,
            IsLoopingEnabled = true,
            Volume = VideoBgVolume / 100.0,
            IsMuted = false,
            IsVideoFrameServerEnabled = true,
            Source = MediaSource.CreateFromUri(new Uri(file)),
        };
        _mediaPlayer.CommandManager.IsEnabled = false;
        _mediaPlayer.SystemMediaTransportControls.IsEnabled = false;
        _mediaPlayer.VideoFrameAvailable += MediaPlayer_VideoFrameAvailable;
        _mediaPlayer.MediaFailed += MediaPlayer_MediaFailed;
        VideoFramesDrawn = 0;
        VideoPresentations = 0;
        if (!_windowSuspended && !RuntimeBudget.Reduced) _mediaPlayer.Play(); // Hidden/locked requests wait for activation before decoding.
        IsVideoPlaying = true;
    }


    private bool _needToInstallVp9VideoExtension;


    private void MediaPlayer_MediaFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
    {
        _logger.LogError(args.ExtendedErrorCode, "Media player failed.");
        DispatcherQueue?.TryEnqueue(async () =>
        {
            if (_unloaded || !ReferenceEquals(sender, _mediaPlayer) || _videoGame != CurrentGameId?.ToString())
                return;
            if (_needToInstallVp9VideoExtension)
            {
                InAppToast.MainWindow?.ShowWithButton(InfoBarSeverity.Warning, null,
                    Lang.AppBackground_VideoDecodingFailedPleaseInstallTheVP9VideoExtensions,
                    Lang.SettingPage_Download,
                    async () => await Launcher.LaunchUriAsync(new("https://apps.microsoft.com/detail/9n4d0msmp0pt")));
                _needToInstallVp9VideoExtension = false;
            }
            else InAppToast.MainWindow?.Warning(Lang.AppBackground_VideoDecodingFailed);
            try
            {
                if (CurrentGameBackground is not null)
                {
                    CurrentGameBackground.Type = 0;
                    SaveGameBackgroundSetting();
                    await SetImageBackgroundAsync(CurrentGameBackground.GameBackground);
                }
                else DisposeVideoResource();
            }
            catch { }
        });
    }
    private void MediaPlayer_VideoFrameAvailable(MediaPlayer sender, object args)
    {
        if (!_videoSemaphore.Wait(0))
        {
            return;
        }
        bool queue = DispatcherQueue?.TryEnqueue(() =>
        {
            try
            {
                if (!ReferenceEquals(sender, _mediaPlayer) || _videoGame != CurrentGameId?.ToString())
                {
                    return;
                }
                // Source assignment can preroll a frame even without Play().
                // Reject it before allocating/drawing or replacing the cover.
                if (_windowSuspended || (_videoHasPresented && (!IsVideoPlaying || !MotionPreferences.Full)))
                {
                    sender.Pause();
                    return;
                }
                if (_videoSurface is null || _videoFrame is null)
                {
                    int width = (int)sender.PlaybackSession.NaturalVideoWidth;
                    int height = (int)sender.PlaybackSession.NaturalVideoHeight;
                    if (width <= 0 || height <= 0) return;
                    var device = VideoDevice();
                    _videoGraphics = CanvasComposition.CreateCompositionGraphicsDevice(ElementCompositionPreview.GetElementVisual(this).Compositor, device);
                    _videoFrame = _videoGraphics.CreateDrawingSurface(new Size(width, height),
                        Microsoft.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized, Microsoft.Graphics.DirectX.DirectXAlphaMode.Premultiplied);
                    _videoSurface = new CanvasRenderTarget(device, width, height, 96);
                }
                sender.CopyFrameToVideoSurface(_videoSurface);
                using (var ds = CanvasComposition.CreateDrawingSession(_videoFrame))
                {
                    ds.DrawImage(_videoSurface);
                } // Submit the drawing session before presenting the first frame.
                VideoFramesDrawn++;
                if (!_videoHasPresented)
                {
                    ++_imageRequest;
                    BackgroundImageSource = null;
                    SetTheme(_videoFrame, _videoTheme);
                    _ = TransitionPresenter.PresentAsync(_videoFrame, _requestedTheme);
                    VideoPresentations++;
                    _videoHasPresented = true;
                }
                if (_windowSuspended || RuntimeBudget.Reduced || !MotionPreferences.Full) sender.Pause();
            }
            catch { }
            finally
            {
                _videoSemaphore.Release();
            }
        }) ?? false;
        if (!queue)
        {
            _videoSemaphore.Release();
        }
    }


    private async Task ChangeAccentColorToImageFileAsync(string url, CancellationToken cancellationToken = default)
    {
        try
        {
            Color? color = await Task.Run(async () =>
            {
                string filePath = await _backgroundService.GetBackgroundFileAsync(url, cancellationToken);
                using var fs = File.OpenRead(filePath);
                var decoder = await BitmapDecoder.CreateAsync(fs.AsRandomAccessStream());
                return await ReadCoverAccentAsync(decoder, cancellationToken);
            }, cancellationToken);
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            if (color is not null)
            {
                AccentColorHelper.ChangeAppAccentColor(color);
                AppConfig.AccentColor = color?.ToHex();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Prepare video overlay image");
        }
    }


    internal static async Task<Color?> ReadCoverAccentAsync(BitmapDecoder decoder, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        double scale = Math.Min(1, 256d / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
        var transform = new BitmapTransform
        {
            ScaledWidth = Math.Max(1u, (uint)Math.Round(decoder.PixelWidth * scale)),
            ScaledHeight = Math.Max(1u, (uint)Math.Round(decoder.PixelHeight * scale)),
            InterpolationMode = BitmapInterpolationMode.Fant,
        };
        var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            transform, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage).AsTask(token);
        token.ThrowIfCancellationRequested();
        return AccentColorHelper.GetAccentColor(pixels.DetachPixelData(), (int)transform.ScaledWidth, (int)transform.ScaledHeight);
    }

    private void DisposeVideoResource()
    {
        var player = _mediaPlayer;
        _mediaPlayer = null;
        var surface = _videoSurface;
        _videoSurface = null;
        _videoFrame = null;
        _videoGraphics = null;
        _videoTheme = null;
        if (player is not null)
        {
            player.MediaFailed -= MediaPlayer_MediaFailed;
            player.VideoFrameAvailable -= MediaPlayer_VideoFrameAvailable;
            player.Dispose();
        }
        surface?.Dispose();
        VP9Helper.UnregisterVP9Decoder(true);
        VP9Helper.UnregisterVorbisDecoder();
        IsVideoPlaying = false;
        // The presenter retains the last submitted composition frame during the fade.
    }


    #endregion


    public async Task ChangeCurrentBackgroundIndexAsync(int value)
    {
        CancellationToken token = default;
        try
        {
            if (GameBackgrounds is null)
            {
                return;
            }
            if (value < 0 || value >= GameBackgrounds.Count)
            {
                return;
            }
            GameBackgroundModel model = GameBackgrounds[value];
            // Even reselecting the displayed image supersedes an in-flight target.
            token = RefreshCancellationToken();
            IsUpdateBackgroundRunning = true;
            if (CurrentGameBackground == model && !(model.Type is 1 && _mediaPlayer is null))
            {
                return;
            }
            if (model.Type is 1)
            {
                await SetVideoBackgroundAsync(model.GameBackground, token);
            }
            else
            {
                await SetImageBackgroundAsync(model.GameBackground, token);
            }
            token.ThrowIfCancellationRequested();
            CurrentGameBackground = model;
            SaveGameBackgroundSetting();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (token.CanBeCanceled && IsCurrentRequest(token))
            {
                HandleBackgroundFailure(ex, token);
                // Restore the pager from the last successful model so the failed
                // target remains selectable for an immediate retry.
                OnPropertyChanged(nameof(CurrentGameBackground));
            }
        }
        finally
        {
            if (token.CanBeCanceled && IsCurrentRequest(token)) IsUpdateBackgroundRunning = false;
        }
    }



    private void OnMainWindowStateChanged(object _, MainWindowStateChangedMessage message)
    {
        try
        {
            // Remember visibility even while download/decode has no player yet.
            if (message.Hide || message.SessionLock) _windowSuspended = true;
            else if (message.Activate) _windowSuspended = false;
            if (_windowSuspended) { CancelPreload(); BackgroundImageCache.Clear(); }
            if (_mediaPlayer is not null)
            {
                var state = _mediaPlayer.PlaybackSession.PlaybackState;
                if (message.Activate && !RuntimeBudget.Reduced && IsVideoPlaying && (!_videoHasPresented || MotionPreferences.Full) && state is not MediaPlaybackState.Playing)
                {
                    _mediaPlayer.Play();
                }
                else if (message.Hide || message.SessionLock)
                {
                    _mediaPlayer.Pause();
                }
            }
        }
        catch { }
    }



    public async Task CopyCurrentBackgroundAsync()
    {
        try
        {
            if (CurrentGameBackground is null)
            {
                return;
            }
            string path;
            if (CurrentGameBackground.GameBackground.Type is GameBackground.BACKGROUND_TYPE_VIDEO && IsVideoPlaying)
            {
                path = await _backgroundService.GetBackgroundFileAsync(CurrentGameBackground.GameBackground.Video.Url);
            }
            else
            {
                path = await _backgroundService.GetBackgroundFileAsync(CurrentGameBackground.GameBackground.Background.Url);
            }
            var file = await StorageFile.GetFileFromPathAsync(path);
            ClipboardHelper.SetStorageItems(DataPackageOperation.Copy, file);
            InAppToast.MainWindow?.Information(Lang.Common_CopiedToClipboard);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Copy current background image {GameId}", CurrentGameId);
        }
    }



    public async Task SaveCurrentBackgroundAsync()
    {
        try
        {
            if (CurrentGameBackground is null)
            {
                return;
            }
            string path;
            if (CurrentGameBackground.GameBackground.Type is GameBackground.BACKGROUND_TYPE_VIDEO && IsVideoPlaying)
            {
                path = await _backgroundService.GetBackgroundFileAsync(CurrentGameBackground.GameBackground.Video.Url);
            }
            else
            {
                path = await _backgroundService.GetBackgroundFileAsync(CurrentGameBackground.GameBackground.Background.Url);
            }
            var savePath = await FileDialogHelper.OpenSaveFileDialogAsync(this.XamlRoot, Path.GetFileName(path));
            if (!string.IsNullOrWhiteSpace(savePath))
            {
                File.Copy(path, savePath, true);
                var file = await StorageFile.GetFileFromPathAsync(savePath);
                var options = new FolderLauncherOptions();
                options.ItemsToSelect.Add(file);
                await Launcher.LaunchFolderAsync(await file.GetParentAsync(), options);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Save as current background image {GameId}", CurrentGameId);
        }
    }



    private bool _vp9DecoderSuggested;


    private void SuggestToInstallVP9Decoder()
    {
        if (!_vp9DecoderSuggested)
        {
            InAppToast.MainWindow?.ShowWithButton(InfoBarSeverity.Warning, null, Lang.ItIsRecommendedToInstallTheVP9VideoExtensionsToReduceCPUUsage, Lang.SettingPage_Download, async () => await Launcher.LaunchUriAsync(new("https://apps.microsoft.com/detail/9n4d0msmp0pt")));
            _vp9DecoderSuggested = true;
        }
    }


}
