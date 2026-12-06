using Avalonia.Controls;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// <see cref="CaptureReturn"/>'s restored window state for a pinned window minimised during capture (G3):
/// a maximised pinned window returns maximised rather than normal.
/// </summary>
[TestClass]
public sealed class CaptureReturnTests
{
    [TestMethod]
    [DataRow(WindowState.Maximized, WindowState.Maximized, DisplayName = "Maximized pinned window stays Maximized")]
    [DataRow(WindowState.Normal, WindowState.Normal, DisplayName = "Normal pinned window stays Normal")]
    [DataRow(WindowState.Minimized, WindowState.Normal, DisplayName = "Minimized falls back to Normal")]
    public void RestoredStatePreservesMaximizedAndNormalisesOtherStates(WindowState before, WindowState expected) =>
        Assert.AreEqual(expected, CaptureReturn.RestoredStateOf(before));
}
