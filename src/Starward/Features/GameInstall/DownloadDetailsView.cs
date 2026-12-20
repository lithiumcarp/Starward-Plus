using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Starward.GameInstall;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Windows.Foundation;

namespace Starward.Features.GameInstall;

public sealed class DownloadDetailsView : UserControl
{
    private readonly TextBlock _title = new() { Text = "下载与安装详情", FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
    private readonly TextBlock _storageLegend = new() { Text = "● 安装处理", FontSize = 11, Foreground = StorageBrush };
    private readonly TextBlock _summary = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _scale = new() { FontSize = 11, Opacity = 0.75 };
    private readonly TextBlock _hover = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _hardware = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap, Opacity = 0.85 };
    private readonly Canvas _chart = new() { Height = 90, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
    private DownloadTelemetry? _telemetry;
    private int _workerId;
    private TimeSpan? _lastCpu;
    private long _lastCpuTick;
    private static readonly SolidColorBrush NetworkBrush = new(Microsoft.UI.ColorHelper.FromArgb(255, 155, 200, 255));
    private static readonly SolidColorBrush StorageBrush = new(Microsoft.UI.ColorHelper.FromArgb(255, 237, 209, 157));

    public DownloadDetailsView()
    {
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(_title);
        body.Children.Add(_summary);
        var legend = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        legend.Children.Add(new TextBlock { Text = "● 下载", FontSize = 11, Foreground = NetworkBrush });
        legend.Children.Add(_storageLegend);
        legend.Children.Add(new TextBlock { Text = "最近两分钟", FontSize = 11, Opacity = 0.7 });
        body.Children.Add(legend);
        body.Children.Add(_scale);
        body.Children.Add(_chart);
        body.Children.Add(_hover);
        body.Children.Add(_hardware);
        Content = body;
        _chart.SizeChanged += (_, _) => Draw();
        _chart.PointerMoved += Chart_PointerMoved;
    }

    internal void Update(GameInstallProgress task, DownloadTelemetry telemetry)
    {
        _telemetry = telemetry;
        bool predownload = task.Operation == GameInstallOperation.Predownload;
        _title.Text = predownload ? "预下载详情" : "下载与安装详情";
        _storageLegend.Text = predownload ? "● 资源处理" : "● 安装处理";
        _summary.Text = $"有效用时 {telemetry.ActiveTime:hh\\:mm\\:ss}    预计下载剩余 {GameInstallProgressDisplay.ToRemainTimeText(task.RemainTimeSeconds) ?? "计算中"}";
        if (task.State != RunnerState.Running || task.Step != RunnerStep.Downloading)
            _summary.Text = $"有效用时 {telemetry.ActiveTime:hh\\:mm\\:ss}    {GameInstallProgressDisplay.GetPhaseText(task.State, task.Step)}";
        var last = telemetry.Samples.LastOrDefault();
        _hover.Text = last is null ? "等待速度采样…" : Format(last);
        Draw();
        ReadHardware(task);
    }

    private static string Speed(double value) => double.IsFinite(value) ? GameInstallProgressDisplay.FormatSpeed(Math.Max(0, (long)value)) : "—";
    private static string Format(DownloadSample sample) => $"{sample.Time:HH:mm:ss}    下载 {Speed(sample.Network)}    处理 {Speed(sample.Storage)}";
    private void Chart_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_telemetry?.Samples.Count is not > 0) return;
        var samples = _telemetry.Samples;
        var time = samples[^1].Time.AddSeconds(-120 + Math.Clamp(e.GetCurrentPoint(_chart).Position.X / Math.Max(1, _chart.ActualWidth), 0, 1) * 120);
        var nearest = samples.MinBy(sample => Math.Abs((sample.Time - time).TotalSeconds));
        if (nearest is not null) _hover.Text = Format(nearest);
    }

    private void Draw()
    {
        _chart.Children.Clear();
        var samples = _telemetry?.Samples;
        if (samples?.Count is not > 0) return;
        double width = _chart.ActualWidth;
        double max = Math.Max(1, samples.Max(s => Math.Max(s.Network, double.IsFinite(s.Storage) ? s.Storage : 0)));
        _scale.Text = $"{Speed(max)}";
        foreach (double y in new[] { 0d, 45, 90 })
            _chart.Children.Add(new Line { X2 = width, Y1 = y, Y2 = y, Stroke = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(30, 255, 255, 255)), StrokeThickness = 1 });
        DrawLine(s => s.Network, NetworkBrush);
        DrawLine(s => s.Storage, StorageBrush);
        void DrawLine(Func<DownloadSample, double> value, Brush brush)
        {
            Polyline? line = null;
            RunnerStep? step = null;
            for (int i = 0; i < samples.Count; i++)
            {
                var sample = samples[i];
                double v = value(sample);
                if (!double.IsFinite(v)) { line = null; continue; }
                if (line is null || step != sample.Step)
                {
                    line = new Polyline { Stroke = brush, StrokeThickness = 1.8 };
                    _chart.Children.Add(line);
                }
                step = sample.Step;
                double x = Math.Clamp(1 - (samples[^1].Time - sample.Time).TotalSeconds / 120, 0, 1) * width;
                line.Points.Add(new Point(x, 90 - Math.Clamp(v / max, 0, 1) * 86));
            }
        }
    }

    private void ReadHardware(GameInstallProgress task)
    {
        long tick = Stopwatch.GetTimestamp();
        if (_lastCpuTick != 0 && Stopwatch.GetElapsedTime(_lastCpuTick, tick) < DownloadDisplayPreferences.Interval * 2) return;
        string disk = "磁盘空间暂不可用";
        try { var drive = new DriveInfo(System.IO.Path.GetPathRoot(task.InstallPath)!); disk = $"{drive.Name} 可用 {GameInstallProgressDisplay.FormatBytes(drive.AvailableFreeSpace)}"; }
        catch (IOException) { }
        catch (ArgumentException) { }
        catch (UnauthorizedAccessException) { }
        try
        {
            using var process = Process.GetProcessById(task.WorkerProcessId);
            var cpu = process.TotalProcessorTime;
            double elapsed = _lastCpuTick == 0 ? 0 : Stopwatch.GetElapsedTime(_lastCpuTick, tick).TotalSeconds;
            string load = _workerId == task.WorkerProcessId && _lastCpu is { } previous && elapsed > 0
                ? $"{Math.Clamp((cpu - previous).TotalSeconds / elapsed / Environment.ProcessorCount * 100, 0, 100):F1}%" : "采样中";
            _hardware.Text = $"安装进程 CPU {load}    内存 {GameInstallProgressDisplay.FormatBytes(process.WorkingSet64)}\n{disk}";
            _lastCpu = cpu;
            _workerId = task.WorkerProcessId;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { _hardware.Text = $"安装进程占用暂不可用\n{disk}"; _lastCpu = null; }
        _lastCpuTick = tick;
    }
}
