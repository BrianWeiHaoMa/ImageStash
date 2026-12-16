using Avalonia;
using ImageStash.Store;

namespace ImageStash.Windows.Tests;

/// <summary>
/// Startup rendering options from <see cref="Program.Win32OptionsFor"/> (G32, S10): Avalonia's default GPU-first
/// rendering while hardware acceleration is on, and CPU software rendering alone while off.
/// </summary>
[TestClass]
public sealed class ProgramRenderingTests
{
    private static readonly TimeSpan ShortRetry = TimeSpan.FromMilliseconds(300);

    [TestMethod]
    public void HardwareAccelerationOnKeepsAvaloniasDefaultGpuFirstRenderingModes()
    {
        var defaults = new Win32PlatformOptions();
        var options = Program.Win32OptionsFor(hardwareAcceleration: true);

        CollectionAssert.AreEqual(defaults.RenderingMode.ToList(), options.RenderingMode.ToList());
        Assert.AreEqual(Win32RenderingMode.AngleEgl, options.RenderingMode[0]);
    }

    [TestMethod]
    public void HardwareAccelerationOffSelectsSoftwareRenderingAlone()
    {
        var options = Program.Win32OptionsFor(hardwareAcceleration: false);

        CollectionAssert.AreEqual(new[] { Win32RenderingMode.Software }, options.RenderingMode.ToList());
    }

    [TestMethod]
    public void StartupOptionsFollowTheSavedSettingsFileAndDefaultToGpuWhenMissingOrUnreadable()
    {
        var root = Path.Combine(Path.GetTempPath(), "imagestash-render-check-" + Guid.NewGuid().ToString("N"));
        try
        {
            var missing = Settings.Load(Path.Combine(root, "first-run"), ShortRetry);
            Assert.AreEqual(Win32RenderingMode.AngleEgl, Program.Win32OptionsFor(missing.Settings.HardwareAcceleration).RenderingMode[0]);

            var softwareFolder = Path.Combine(root, "software");
            Directory.CreateDirectory(softwareFolder);
            File.WriteAllText(Path.Combine(softwareFolder, Settings.FileName), """{"version":1,"hardwareAcceleration":false}""");
            var software = Settings.Load(softwareFolder, ShortRetry);
            CollectionAssert.AreEqual(new[] { Win32RenderingMode.Software }, Program.Win32OptionsFor(software.Settings.HardwareAcceleration).RenderingMode.ToList());

            var corruptFolder = Path.Combine(root, "corrupt");
            Directory.CreateDirectory(corruptFolder);
            File.WriteAllText(Path.Combine(corruptFolder, Settings.FileName), """{"version":1,"hardwareAcceleration":fal""");
            var corrupt = Settings.Load(corruptFolder, ShortRetry);
            Assert.IsFalse(corrupt.AsSaved);
            Assert.AreEqual(Win32RenderingMode.AngleEgl, Program.Win32OptionsFor(corrupt.Settings.HardwareAcceleration).RenderingMode[0]);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
