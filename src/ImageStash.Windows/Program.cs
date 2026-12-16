using Avalonia;
using Avalonia.Controls;
using ImageStash.Files;
using ImageStash.Seams;
using ImageStash.Store;
using ImageStash.Windows.Seams;

namespace ImageStash.Windows;

/// <summary>
/// The entry point: holds the session's instance before anything else, builds the seams, and starts Avalonia,
/// whose <see cref="App"/> runs the rest of the start sequence, handed the arguments that tell the start at sign-in
/// from a launch by hand (G3).
/// </summary>
public static class Program
{
    // Held in a static for the process's lifetime: a local would be collected and release the instance (G3).
    private static WindowsOneInstance? instance;

    [STAThread]
    public static int Main(string[] args)
    {
        instance = HoldInstance(args);
        if (instance is null)
        {
            return 0;
        }

        try
        {
            using var tray = new WindowsTray();
            using var shortcuts = new WindowsShortcuts();
            using var target = new WindowsTarget();
            var locations = new WindowsLocations();
            var seams = new PlatformSeams(tray, new WindowsRecycleBin(), new WindowsStartWithWindows(WindowsStartWithWindows.ProductValueName), locations, instance,
                new WindowsQuietWindows(tray), new WindowsClipboardAndDrops(), new WindowsDialogsAndExplorer(), shortcuts, target, new WindowsScreen(), new WindowsFonts(), new WindowsBorderDrag(), new WindowsWindowOrder());
            // Read settings once before starting Avalonia so Win32PlatformOptions matches the settings this run uses (G32).
            var settings = Settings.Load(locations.SettingsFolder, HeldFileRetry.Duration);
            return StartAvalonia(seams, args, settings);
        }
        finally
        {
            // Released after the seams, even when one of them fails to let go: a launch that finds the instance free then
            // finds the shortcuts free too, rather than taking them as another program's (G3, G33).
            instance.Dispose();
        }
    }

    /// <summary>
    /// The session's instance, or null once another process holds it, which a launch by hand has asked to show its window
    /// and the start at sign-in has not; touches no folder (G3, E2).
    /// </summary>
    private static WindowsOneInstance? HoldInstance(string[] args)
    {
        var one = new WindowsOneInstance(WindowsOneInstance.SessionName);
        if (Launch.HoldInstance(one, args))
        {
            return one;
        }

        one.Dispose();
        return null;
    }

    /// <summary>
    /// The Windows rendering options for <paramref name="hardwareAcceleration"/>: Avalonia's defaults (GPU first,
    /// software fallback) while on, and CPU software rendering alone while off (G32).
    /// </summary>
    public static Win32PlatformOptions Win32OptionsFor(bool hardwareAcceleration) =>
        hardwareAcceleration
            ? new Win32PlatformOptions()
            : new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] };

    /// <summary>With no window ImageStash keeps running until Quit (F4).</summary>
    private static int StartAvalonia(PlatformSeams seams, string[] args, SettingsLoad settings) =>
        AppBuilder.Configure(() => new App(seams, args, settings))
            .UsePlatformDetect()
            .With(Win32OptionsFor(settings.Settings.HardwareAcceleration))
            .StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
}
