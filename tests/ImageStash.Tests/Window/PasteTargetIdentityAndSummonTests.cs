using ImageStash.Seams;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// <see cref="PasteTarget"/> opaque identity stamp refresh on equal <c>(Handle, AppName)</c>, and preserving pending
/// <c>following</c> / <c>held</c> late-target resolution across <see cref="PasteTargetHolder.FromPress"/> with
/// <c>IsMine: true</c> and foreground editing or pinned summons through <see cref="WindowActivation.WithOwnActivation"/>
/// (G2, G8).
/// </summary>
[TestClass]
public sealed class PasteTargetIdentityAndSummonTests
{
    [TestMethod]
    public void PasteTargetValueEqualityIgnoresIdentityWhileSetRefreshesCurrentIdentityStamp()
    {
        var stamp1 = new object();
        var stamp2 = new object();
        var plain = new PasteTarget(42, "Slack");
        var first = new PasteTarget(42, "Slack") { Identity = stamp1 };
        var second = new PasteTarget(42, "Slack") { Identity = stamp2 };

        Assert.AreEqual(plain, first, "plain (Handle, AppName) callers keep value equality");
        Assert.AreEqual(first, second, "value equality compares (Handle, AppName) alone");
        Assert.AreEqual(plain.GetHashCode(), second.GetHashCode());

        var holder = new PasteTargetHolder();
        var changes = 0;
        holder.Changed += () => changes++;

        holder.FromPress(new ForegroundReading(false, first));
        Assert.AreSame(stamp1, holder.Current?.Identity);
        Assert.AreEqual(1, changes);

        // Reopened app reuses (Handle, AppName) with a fresh identity stamp: Current must refresh without spurious Changed.
        holder.FromPress(new ForegroundReading(false, second));
        Assert.AreSame(stamp2, holder.Current?.Identity, "PasteTargetHolder.Set refreshes current's identity stamp");
        Assert.AreEqual(1, changes, "visible (Handle, AppName) did not change");
    }

    [TestMethod]
    public void FromPressWithIsMinePreservesPendingFollowingAndHeldLateTargetResolution()
    {
        var holder = new PasteTargetHolder();
        var seam = new RecordingTarget { Before = null, InFront = new ForegroundReading(true, null) };
        holder.FromActivation(seam);
        Assert.IsNull(holder.Current);

        holder.FromPress(new ForegroundReading(true, null));
        seam.Before = RecordingTarget.App("Slack");
        seam.ReportLate();

        Assert.AreEqual(RecordingTarget.App("Slack"), holder.Current, "pending following survives FromPress(IsMine: true)");

        // Same for a notification click whose HeldBefore is still pending when the shortcut is pressed while foreground.
        var heldSeam = new RecordingTarget { BeforeHeld = null, InFront = new ForegroundReading(true, null) };
        holder.FromNotificationClick(heldSeam);
        Assert.IsNull(holder.Current);

        holder.FromPress(new ForegroundReading(true, null));
        heldSeam.BeforeHeld = RecordingTarget.App("Discord");
        heldSeam.ReportLate();

        Assert.AreEqual(RecordingTarget.App("Discord"), holder.Current, "pending held survives FromPress(IsMine: true)");
    }

    [TestMethod]
    public async Task RealEditingAndPinnedShortcutSummonsPreservePendingLateTargetThroughWithOwnActivation()
    {
        using var listed = await ListedStash.Open();
        var seam = listed.Target;
        seam.InFront = new ForegroundReading(true, null);
        seam.Before = null;

        // Simulate clicking into ImageStash while the foreground hook is lagging (>250 ms).
        listed.PasteTarget.FromActivation(seam);
        Assert.IsNull(listed.PasteTarget.Current);

        // Real foreground shortcut summon path (editing or pinned): FromPress(IsMine: true) followed by WithOwnActivation(keepTarget: false).
        var summon = new ShortcutSummon(
            seam,
            new QuietPointer(),
            () => listed.PasteTarget.Current,
            inFront => listed.PasteTarget.FromPress(inFront),
            _ => { });
        summon.Pressed();

        // Simulate WithOwnActivation(keepTarget: false) as StashWindow.SummonFromShortcut runs during edit/pinned summon.
        // Calling Keep() would have wiped following; SummonFromShortcut passes keepTarget: false so pending resolution survives.
        seam.Before = RecordingTarget.App("Teams");
        seam.ReportLate();

        Assert.AreEqual(RecordingTarget.App("Teams"), listed.PasteTarget.Current, "late hook report resolves after foreground shortcut summon");
    }

    [TestMethod]
    public void WithOwnActivationDefaultKeepStillStopsLateReportAfterPinOrCapture()
    {
        var holder = new PasteTargetHolder();
        var seam = new RecordingTarget { Before = RecordingTarget.App("Slack"), InFront = new ForegroundReading(true, null) };
        holder.FromActivation(seam);
        Assert.AreEqual(RecordingTarget.App("Slack"), holder.Current);

        holder.Keep();
        seam.Before = null;
        seam.ReportLate();

        Assert.AreEqual(RecordingTarget.App("Slack"), holder.Current, "default Keep still protects pin/capture showings");
    }

    private sealed class QuietPointer : IQuietWindows
    {
        public void ShowWithoutActivating(Avalonia.Controls.Window window) { }
        public Outcome ShowOnly(Avalonia.Controls.Window window, IReadOnlyList<Avalonia.PixelRect> parts) => Outcome.Done;
        public Outcome<IDisposable> TakeActivation(Avalonia.Controls.Window window) => Outcome<IDisposable>.Of(new MemoryStream());
        public bool BringToFront(Avalonia.Controls.Window window) => throw new NotSupportedException("The portable checks show no window.");
        public void RoundCorners(Avalonia.Controls.Window window) { }
        public Avalonia.PixelRect? TrayIconRectangle() => null;
        public Avalonia.PixelPoint? PointerPosition() => new Avalonia.PixelPoint(100, 100);
        public bool PrimaryButtonHeld() => false;
        public bool AnimationEffectsShown() => true;
        public Avalonia.PixelRect? FrontWindowRectangle() => null;
    }
}
