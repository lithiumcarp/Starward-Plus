using Microsoft.UI.Dispatching;
using System;
using System.IO;
using Windows.UI.ViewManagement;

namespace Starward.Helpers;

/// <summary>Plus preference. The Windows accessibility setting always takes precedence.</summary>
public static class MotionPreferences
{
    private static readonly UISettings Settings = new();
    private static readonly DispatcherQueue Queue = DispatcherQueue.GetForCurrentThread();
    private static MotionMode? _mode;
    private static EventHandler? _changed;
    private static string PreferencePath => Path.Combine(AppConfig.UserDataFolder ?? throw new InvalidOperationException("Plus data directory is not initialized."), "plus-motion.txt");

    public static MotionMode Mode
    {
        get
        {
            if (_mode is null)
            {
                _mode = File.Exists(PreferencePath) ? MotionPolicy.Parse(File.ReadAllText(PreferencePath).Trim()) : MotionMode.Full;
            }
            return _mode.Value;
        }
        set
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            if (Mode == value) return;
            // Persist before publishing so a failed save never masquerades as a saved preference.
            AtomicPreferenceFile.Write(PreferencePath, value.ToString());
            _mode = value;
            NotifyChanged();
        }
    }

    public static bool Enabled => Mode != MotionMode.Off && Settings.AnimationsEnabled;
    public static bool Full => Mode == MotionMode.Full && Settings.AnimationsEnabled;
    public static TimeSpan Duration(double fullMs, double lightMs) => MotionPolicy.Duration(Mode, Settings.AnimationsEnabled, fullMs, lightMs);

    public static event EventHandler? Changed
    {
        add
        {
            if (_changed is null && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) Settings.AnimationsEnabledChanged += OnSystemChanged;
            _changed += value;
        }
        remove
        {
            _changed -= value;
            if (_changed is null && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) Settings.AnimationsEnabledChanged -= OnSystemChanged;
        }
    }
    private static void OnSystemChanged(UISettings sender, object args) => NotifyChanged();
    private static void NotifyChanged()
    {
        if (Queue.HasThreadAccess) _changed?.Invoke(null, EventArgs.Empty);
        else Queue.TryEnqueue(() => _changed?.Invoke(null, EventArgs.Empty));
    }
}

