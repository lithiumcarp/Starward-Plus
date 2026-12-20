using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Starward.Helpers;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Starward.Features.ViewHost;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Media.Editing;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;
using Windows.Graphics.Imaging;
using System.Threading;
using Starward.Core.HoYoPlay;

namespace Starward.Features.Background;

/// <summary>Opt-in real decoder/render verification, using only generated Plus fixtures.</summary>
internal static class BackgroundNativeVerification
{
    internal static async Task<string[]> RunVideoAsync()
    {
        var results = new List<string>();
        var savedMode = MotionPreferences.Mode;
        var previousCurrent = AppBackground.Current;
        Window? window = null;
        AppBackground? background = null;
        void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException(name);
            results.Add(name);
            File.WriteAllText(Path.Combine(AppConfig.CacheFolder, "plus-video-progress.txt"), name);
        }
        try
        {
            MotionPreferences.Mode = MotionMode.Full;
            var folder = await StorageFolder.GetFolderFromPathAsync(AppConfig.CacheFolder!);
            using (var coverStream = File.OpenRead(BackgroundService.GetFallbackBackgroundImage()!))
            {
                var decoder = await BitmapDecoder.CreateAsync(coverStream.AsRandomAccessStream());
                var originalPixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                    new BitmapTransform(), ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
                var original = AccentColorHelper.GetAccentColor(originalPixels.DetachPixelData(), (int)decoder.PixelWidth, (int)decoder.PixelHeight);
                var resized = await AppBackground.ReadCoverAccentAsync(decoder, default);
                Check(original is { } a && resized is { } b && Math.Abs(a.R - b.R) <= 6 && Math.Abs(a.G - b.G) <= 6 &&
                    Math.Abs(a.B - b.B) <= 6, $"Thumbnail accent preserves bundled artwork color: {original} to {resized}");
                try
                {
                    await AppBackground.ReadCoverAccentAsync(decoder, new CancellationToken(true));
                    throw new InvalidOperationException("Cancelled cover decoded");
                }
                catch (OperationCanceledException) { Check(true, "Superseded cover skips accent decoding"); }
            }
            var fixture = await folder.CreateFileAsync("plus-generated-video.mp4", CreationCollisionOption.ReplaceExisting);
            var composition = new MediaComposition();
            composition.Clips.Add(MediaClip.CreateFromColor(Windows.UI.Color.FromArgb(255, 220, 40, 20), TimeSpan.FromSeconds(.5)));
            composition.Clips.Add(MediaClip.CreateFromColor(Windows.UI.Color.FromArgb(255, 20, 60, 220), TimeSpan.FromSeconds(.5)));
            var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.Vga);
            var status = await composition.RenderToFileAsync(fixture, MediaTrimmingPreference.Precise, profile);
            Check(status == TranscodeFailureReason.None, "Generated isolated H264 fixture");
            background = new AppBackground();
            var viewport = new Grid { Width = 640, Height = 360 };
            viewport.Children.Add(background);
            window = new Window { Title = "Starward Plus · 视频首帧验证", Content = viewport };
            window.Activate();
            await Task.Delay(200);
            var plane = (FrameworkElement)background.FindName("WallpaperPlane");
            var depthVisual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(plane);
            background.SetDepth(false, false);
            Check(depthVisual.Scale.X == (MotionPreferences.Full ? 1.05f : 1f) && depthVisual.CenterPoint.X == 320, "Wallpaper depth uses centered normal framing");
            background.SetDepth(true, false);
            Check(depthVisual.Scale.X == 1 && depthVisual.Scale.Y == 1, "Focused artwork recedes to viewport size");
            var cover = new WriteableBitmap(64, 36);
            byte[] pixels = new byte[64 * 36 * 4];
            for (int i = 0; i < pixels.Length; i += 4) { pixels[i + 1] = 160; pixels[i + 3] = 255; }
            using (var stream = cover.PixelBuffer.AsStream()) stream.Write(pixels, 0, pixels.Length);
            cover.Invalidate();
            background.BackgroundImageSource = cover;
            await Task.Delay(100);
            typeof(AppBackground).GetMethod("InitializeBackgroundImage", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(background, null);
            for (int i = 0; i < 100 && ReferenceEquals(background.BackgroundPresenter.CurrentSource, cover); i++) await Task.Delay(50);
            Check(background.BackgroundPresenter.CurrentSource is BitmapImage { PixelWidth: > 0 }, "No-game initialization explicitly decodes and presents bundled URI");
            await Task.Delay(150);
            Check(background.ActualWidth == 640 && background.ActualHeight == 360 &&
                background.BackgroundPresenter.ActualWidth == 640 && background.BackgroundPresenter.ActualHeight == 360,
                "Unconstrained background ignores intrinsic image size and keeps allocated viewport");
            var validDefault = background.BackgroundPresenter.CurrentSource;
            background.BackgroundImageSource = new BitmapImage(new Uri(Path.Combine(AppConfig.CacheFolder!, "plus-missing-image.png")));
            await Task.Delay(250);
            Check(ReferenceEquals(background.BackgroundPresenter.CurrentSource, validDefault), "Bad URI decode retains last valid native image");
            background.BackgroundImageSource = cover;
            await Task.Delay(850);
            // Exercise the public selection entry, including an actual pending B decode.
            string cached = Path.Combine(AppConfig.CacheFolder!, "bg", "plus-selection-b.png");
            Directory.CreateDirectory(Path.GetDirectoryName(cached)!);
            var imageFolder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(cached)!);
            var png = await imageFolder.CreateFileAsync(Path.GetFileName(cached), CreationCollisionOption.ReplaceExisting);
            using (var output = await png.OpenAsync(FileAccessMode.ReadWrite))
            {
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
                encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, 64, 36, 96, 96, pixels);
                await encoder.FlushAsync();
            }
            var modelA = new GameBackgroundModel(new GameBackground { Id = "plus-a" });
            var modelB = new GameBackgroundModel(new GameBackground { Id = "plus-b", Background = new GameImage { Url = "https://fixtures.invalid/plus-selection-b.png" }, Theme = new GameImage { Url = "" } });
            background.GameBackgrounds = new() { modelA, modelB };
            background.CurrentGameBackground = modelA;
            Task pendingB = background.ChangeCurrentBackgroundIndexAsync(1);
            Check(!pendingB.IsCompleted, "Selection B has a real pending bitmap decode");
            await background.ChangeCurrentBackgroundIndexAsync(0);
            await pendingB;
            Check(ReferenceEquals(background.CurrentGameBackground, modelA) && ReferenceEquals(background.BackgroundImageSource, cover), "Selection entry A-B-A cancels pending B");
            var refresh = typeof(AppBackground).GetMethod("RefreshCancellationToken", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var handleFailure = typeof(AppBackground).GetMethod("HandleBackgroundFailure", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var stale = (CancellationToken)refresh.Invoke(background, new object[] { true })!;
            var current = (CancellationToken)refresh.Invoke(background, new object[] { true })!;
            handleFailure.Invoke(background, new object[] { new IOException("isolated stale failure"), stale });
            Check(ReferenceEquals(background.BackgroundImageSource, cover), "Stale request failure cannot overwrite latest source");
            handleFailure.Invoke(background, new object[] { new IOException("isolated replacement failure"), current });
            Check(ReferenceEquals(background.BackgroundImageSource, cover), "Failed replacement preserves last valid frame");
            var selectionToken = (CancellationToken)refresh.Invoke(background, new object[] { true })!;
            var switcher = new BackgroundSwitcher();
            background.CurrentGameBackground = modelB;
            Check(!selectionToken.IsCancellationRequested, "Switcher model feedback never cancels its owner request");
            background.CurrentGameBackground = modelA;
            typeof(BackgroundSwitcher).GetMethod("BackgroundSwitcher_Unloaded", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(switcher, new object[] { switcher, new RoutedEventArgs() });
            background.PreviewVideo(fixture.Path);
            await background.ChangeCurrentBackgroundIndexAsync(0);
            Check(!background.HasVideoResources && ReferenceEquals(background.BackgroundImageSource, cover), "A reselection cancels pending media before first-frame ownership");
            Check(!background.IsUpdateBackgroundRunning, "Reselecting displayed image clears superseded busy state");
            string corruptPath = Path.Combine(AppConfig.CacheFolder!, "bg", "plus-selection-corrupt.png");
            File.WriteAllText(corruptPath, "invalid isolated PNG fixture");
            var retryTarget = new GameBackgroundModel(new GameBackground { Id = "plus-retry", Background = new GameImage { Url = "https://fixtures.invalid/plus-selection-corrupt.png" }, Theme = new GameImage { Url = "" } });
            var titleFile = await imageFolder.CreateFileAsync("plus-red-title.png", CreationCollisionOption.ReplaceExisting);
            using (var output = await titleFile.OpenAsync(FileAccessMode.ReadWrite))
            {
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
                encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, 1, 1, 96, 96, new byte[] { 0, 0, 240, 255 });
                await encoder.FlushAsync();
            }
            string testTheme = new Uri(titleFile.Path).AbsoluteUri;
            retryTarget.GameBackground.Theme.Url = testTheme;
            background.GameBackgrounds = new() { modelA, retryTarget };
            var retrySwitcher = new BackgroundSwitcher();
            retrySwitcher.CurrentGameBackgroundIndex = 1;
            for (int i = 0; i < 100 && background.IsUpdateBackgroundRunning; i++) await Task.Delay(20);
            Check(retrySwitcher.CurrentGameBackgroundIndex == 0 && ReferenceEquals(background.CurrentGameBackground, modelA), "Failed manual choice restores pager for retry");
            File.Copy(cached, corruptPath, true);
            retrySwitcher.CurrentGameBackgroundIndex = 1;
            for (int i = 0; i < 100 && background.IsUpdateBackgroundRunning; i++) await Task.Delay(20);
            Check(ReferenceEquals(background.CurrentGameBackground, retryTarget), "Same target can be retried successfully after selection failure");
            var presenter = background.BackgroundPresenter;
            Image? FindTitle() => presenter.Children.OfType<Grid>().SelectMany(g => g.Children.OfType<Image>()).FirstOrDefault();
            for (int i = 0; i < 100 && FindTitle()?.Opacity != 1; i++) await Task.Delay(15);
            Check(FindTitle()?.Opacity == 1, "Title image opens on the incoming artwork");
            async Task<byte[]> ReadColorAsync()
            {
                var snapshot = new RenderTargetBitmap();
                await snapshot.RenderAsync(presenter, 16, 16);
                return (await snapshot.GetPixelsAsync()).ToArray();
            }
            await Task.Delay(800);
            var titled = await ReadColorAsync();
            Check(titled[2] > 190 && titled[1] < 30, "Titled wallpaper renders the separate red title pixels");
            typeof(BackgroundSwitcher).GetMethod("BackgroundSwitcher_Unloaded", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(retrySwitcher, new object[] { retrySwitcher, new RoutedEventArgs() });
            var noTitleGame = new GameId("plus-titleless-test", Starward.Core.GameBiz.hk4e_cn);
            string customDir = Path.Join(AppConfig.UserDataFolder, "bg");
            Directory.CreateDirectory(customDir);
            string customFile = Path.Join(customDir, "plus-titleless-test.png");
            File.Copy(cached, customFile, true);
            AppConfig.SetCustomBg(noTitleGame, Path.GetFileName(customFile));
            AppConfig.SetBg(noTitleGame, Path.GetFileName(customFile));
            var sources = new HashSet<object>();
            void Observe(object? _, BackgroundTransitionFrame frame) { if (presenter.CurrentSource is { } currentSource) sources.Add(currentSource); }
            sources.Add(presenter.CurrentSource!);
            presenter.FrameRendered += Observe;
            try
            {
                background.CurrentGameId = noTitleGame;
                Check(FindTitle()?.Opacity != 1, "Game selection starts retiring the actual title immediately");
                for (int i = 0; i < 160 && (sources.Count < 2 || presenter.IsTransitioning || FindTitle() is not null); i++) await Task.Delay(15);
                var untitled = await ReadColorAsync();
                Check(sources.Count == 2, "Cached game switch submits exactly one new wallpaper");
                Check(FindTitle() is null && untitled[1] > 125 && untitled[2] < 30, "Titleless game has no title element and renders only green wallpaper pixels");
            }
            finally
            {
                presenter.FrameRendered -= Observe;
                AppConfig.SetCustomBg(noTitleGame, null);
                AppConfig.SetBg(noTitleGame, null);
            }
            background.BackgroundImageSource = cover;
            await Task.Delay(850);
            string cachedVideo = Path.Combine(AppConfig.CacheFolder!, "bg", "plus-selection-video.mp4");
            File.Copy(fixture.Path, cachedVideo, true);
            var selectedVideo = new GameBackgroundModel(new GameBackground { Id = "plus-selected-video", Type = GameBackground.BACKGROUND_TYPE_VIDEO,
                Video = new GameImage { Url = "https://fixtures.invalid/plus-selection-video.mp4" },
                Background = new GameImage { Url = "https://fixtures.invalid/plus-selection-b.png" }, Theme = new GameImage { Url = "" } });
            background.GameBackgrounds = new() { selectedVideo, modelB };
            background.CurrentGameBackground = selectedVideo;
            MainWindow.Current.Minimize();
            await Task.Delay(150);
            await background.ChangeCurrentBackgroundIndexAsync(0);
            Check(background.HasVideoResources && background.VideoFramesDrawn == 0, "Selected video without first frame restarts missing media");
            Task pendingStaticB = background.ChangeCurrentBackgroundIndexAsync(1);
            await background.ChangeCurrentBackgroundIndexAsync(0);
            await pendingStaticB;
            Check(background.HasVideoResources && ReferenceEquals(background.CurrentGameBackground, selectedVideo), "Video A-B-A restores pending video ownership");
            MainWindow.Current.Show();
            for (int i = 0; i < 100 && background.VideoFramesDrawn == 0; i++) await Task.Delay(50);
            Check(background.VideoFramesDrawn > 0, "Reselected pending video eventually presents a real frame");
            background.ReleasePreviewVideo();
            background.GameBackgrounds = new() { modelA, modelB };
            background.CurrentGameBackground = modelA;
            background.BackgroundImageSource = cover;
            await Task.Delay(850);
            // A real WM_SIZE must be remembered before a player even exists.
            MainWindow.Current.Minimize();
            await Task.Delay(200);
            background.PreviewVideo(fixture.Path);
            await Task.Delay(250);
            Check(background.VideoFramesDrawn == 0, $"Minimized window suppresses newly created video playback ({background.VideoDiagnosticState})");
            MainWindow.Current.Show();
            Check(ReferenceEquals(background.BackgroundImageSource, cover), "Cover retained before real first-frame draw");
            for (int i = 0; i < 100 && background.VideoFramesDrawn < 4; i++) await Task.Delay(50);
            Check(background.VideoFramesDrawn > 0 && background.BackgroundPresenter.CurrentSource is Microsoft.UI.Composition.CompositionDrawingSurface, "Real decoded video frame submitted to composition surface");
            if (MotionPreferences.Full) Check(background.VideoFramesDrawn >= 4, "Real decoder delivered subsequent frames");
            Check(background.VideoPresentations == 1, "Subsequent video frames never restart background entrance");
            Check(!ReferenceEquals(background.BackgroundPresenter.CurrentSource, cover), "Drawn first frame replaces cover");
            if (MotionPreferences.Full)
            {
                MainWindow.Current.Minimize();
                await Task.Delay(150);
                int minimizedFrames = background.VideoFramesDrawn;
                await Task.Delay(250);
                Check(background.VideoFramesDrawn == minimizedFrames, "Real WM_SIZE minimize pauses decoded video");
                MainWindow.Current.Show();
                await Task.Delay(300);
                Check(background.VideoFramesDrawn > minimizedFrames, "Real WM_SIZE restore resumes decoded video");
                var notify = typeof(AppBackground).GetMethod("OnMainWindowStateChanged", BindingFlags.Instance | BindingFlags.NonPublic)!;
                notify.Invoke(background, new object[] { background, new MainWindowStateChangedMessage { SessionLock = true } });
                await Task.Delay(150);
                int lockedFrames = background.VideoFramesDrawn;
                await Task.Delay(250);
                Check(background.VideoFramesDrawn == lockedFrames, "Session lock pauses real decorative decoder");
                notify.Invoke(background, new object[] { background, new MainWindowStateChangedMessage { Activate = true } });
                await Task.Delay(300);
                Check(background.VideoFramesDrawn > lockedFrames, "Activation resumes requested video playback");
                notify.Invoke(background, new object[] { background, new MainWindowStateChangedMessage { Hide = true } });
                await Task.Delay(150);
                background.IsVideoPlaying = false;
                int pausedFrames = background.VideoFramesDrawn;
                notify.Invoke(background, new object[] { background, new MainWindowStateChangedMessage { Activate = true } });
                // A decoder callback already in flight can reach the dispatcher after Pause.
                var player = typeof(AppBackground).GetField("_mediaPlayer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(background)!;
                typeof(AppBackground).GetMethod("MediaPlayer_VideoFrameAvailable", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(background, new object[] { player, new object() });
                await Task.Delay(250);
                Check(background.VideoFramesDrawn == pausedFrames, "Activation and queued frames preserve explicit paused playback intent (" + background.VideoDiagnosticState + ")");
            }
            foreach (var mode in new[] { MotionMode.Light, MotionMode.Off })
            {
                background.ReleasePreviewVideo();
                MotionPreferences.Mode = MotionMode.Full;
                MainWindow.Current.Minimize();
                await Task.Delay(150);
                background.PreviewVideo(fixture.Path);
                MotionPreferences.Mode = mode;
                await Task.Delay(200);
                Check(background.VideoFramesDrawn == 0, mode + " preserves hidden state before video first frame (" + background.VideoDiagnosticState + ")");
                MainWindow.Current.Show();
                for (int i = 0; i < 100 && background.VideoFramesDrawn == 0; i++) await Task.Delay(50);
                Check(background.VideoFramesDrawn > 0 && background.VideoPresentations == 1, mode + " restores one real video first frame");
                await Task.Delay(150);
                int frozenFrames = background.VideoFramesDrawn;
                await Task.Delay(250);
                Check(background.VideoFramesDrawn == frozenFrames, mode + " freezes decoration after first-frame presentation");
            }
            background.ReleasePreviewVideo();
            Check(!background.HasVideoResources, "Video decoder and render target released");
            Check(background.BackgroundPresenter.CurrentSource is Microsoft.UI.Composition.CompositionDrawingSurface, "Released video retains a frozen outgoing frame");
            window.Close(); window = null;
            Check(!background.BackgroundPresenter.IsTransitioning, "Video control unload stops transition rendering");
            await background.UpdateBackgroundAsync();
            Check(!background.HasVideoResources && !background.BackgroundPresenter.IsTransitioning, "Unloaded background rejects new update requests");
        }
        finally
        {
            background?.ReleasePreviewVideo();
            window?.Close();
            AppBackground.RestoreCurrentAfterVerification(previousCurrent);
            MotionPreferences.Mode = savedMode;
        }
        return results.ToArray();
    }
}
