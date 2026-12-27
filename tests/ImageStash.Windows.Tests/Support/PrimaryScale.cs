using System.Diagnostics;

namespace ImageStash.Windows.Tests.Support;

/// <summary>
/// The primary display's scale changed for real while a check runs, by <c>tools/display-scale.ps1</c>, as Settings
/// changes it, and set back to what it was, read back, however the check ends.
/// </summary>
public sealed class PrimaryScale : IDisposable
{
    private readonly int before = Now;

    /// <summary>The primary display's scale now, in percent, as the Screen seam reads it.</summary>
    public static int Now => (int)Math.Round(DisplayPlaces.Primary().Scaling * 100);

    /// <summary>A scale other than the one the display had: 125 %, or 100 % on a display at 125 %.</summary>
    public int Other => before == 125 ? 100 : 125;

    /// <summary>The scale the display had.</summary>
    public int Before => before;

    /// <summary>Sets the scale and returns once Windows reads it back.</summary>
    public void Set(int percent)
    {
        var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Script(), "-Set", $"{percent}" })
        {
            start.ArgumentList.Add(argument);
        }

        using var script = Process.Start(start)!;
        // PowerShell reports its progress as errors when it has no console.
        var errors = script.StandardError.ReadToEndAsync();
        var said = script.StandardOutput.ReadToEnd();
        script.WaitForExit();
        Assert.AreEqual(0, script.ExitCode, $"{said}{errors.Result}");
        Assert.AreEqual(percent, Now, said);
    }

    public void Dispose()
    {
        if (Now != before)
        {
            Set(before);
        }
    }

    private static string Script()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            var script = Path.Combine(folder.FullName, "tools", "display-scale.ps1");
            if (File.Exists(script))
            {
                return script;
            }
        }

        throw new AssertFailedException("tools/display-scale.ps1 is not above the checks' folder");
    }
}
