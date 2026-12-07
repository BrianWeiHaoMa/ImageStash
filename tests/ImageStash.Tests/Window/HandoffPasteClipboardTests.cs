using Avalonia.Input;
using ImageStash.Seams;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// Pre-<c>SendInput</c> and fallback-exit clipboard replacement checks in <see cref="Handoff.Paste"/> (G8, G10, G35,
/// N3, R6, S14): when another program replaces the clipboard during <c>Kept</c>, before a <c>Confirm</c> refusal, or
/// during <c>ActivateAndPaste</c>, zero <c>SendInput</c> runs, zero G10 use is recorded, and a distinct notice that
/// neither says "Copied" nor "press Ctrl+V" is raised.
/// </summary>
[TestClass]
public sealed class HandoffPasteClipboardTests
{
    private static readonly ClipboardContent OtherAppClipboard = new(["C:\\other.txt"], null, null, []);

    [TestMethod]
    public async Task ClipboardReplacedDuringKeptBeforeHideRaisesNonCopiedNoticeAndRecordsNoUse()
    {
        using var handing = await Handing.Open("photo.jpg");
        handing.Clipboard.AtWrite = () =>
        {
            handing.Clipboard.AnotherProgramWrites(OtherAppClipboard);
            return Task.CompletedTask;
        };
        var hide = new PasteHide(() =>
        {
            handing.Steps.Add("hide");
            return true;
        }, handing.Keys)
        {
            RefusalBeforePaste = () => PasteFallback.EditOpen,
        };

        var pasted = await handing.Handoff.Paste(null!, handing.Items, RecordingTarget.App("Slack"), hide);

        Assert.IsFalse(pasted.Succeeded);
        Assert.AreEqual(PasteTargetReasons.ClipboardReplaced, pasted.Failure!.Reason);
        Assert.IsEmpty(handing.Target.Pasted, "zero SendInput");
        Assert.IsEmpty(handing.Uses(), "zero G10 uses recorded");
        Assert.IsEmpty(handing.Notifications.Shown, "no Copied · press Ctrl+V notification when window stayed up");
        var notice = handing.Notices.Shown.Single();
        Assert.IsNull(notice.Heading);
        Assert.DoesNotContain("Copied", notice.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Ctrl+V", notice.Text, StringComparison.OrdinalIgnoreCase);
        StringAssert.Contains(notice.Text, "Slack");
    }

    [TestMethod]
    public async Task ClipboardReplacedDuringKeptAfterHideRaisesNonCopiedNotificationAndRecordsNoUse()
    {
        using var handing = await Handing.Open("photo.jpg");
        var waitForHide = new TaskCompletionSource();
        var openedEditAfterHide = false;
        handing.Clipboard.Hold = waitForHide.Task;
        handing.Clipboard.AtWrite = () =>
        {
            handing.Clipboard.AnotherProgramWrites(OtherAppClipboard);
            openedEditAfterHide = true;
            return Task.CompletedTask;
        };
        var hide = new PasteHide(() =>
        {
            handing.Steps.Add("hide");
            waitForHide.TrySetResult();
            return true;
        }, handing.Keys)
        {
            RefusalBeforePaste = () => openedEditAfterHide ? PasteFallback.EditOpen : null,
        };

        var pasted = await handing.Handoff.Paste(null!, handing.Items, RecordingTarget.App("Slack"), hide);

        Assert.IsFalse(pasted.Succeeded);
        Assert.AreEqual(PasteTargetReasons.ClipboardReplaced, pasted.Failure!.Reason);
        Assert.IsEmpty(handing.Target.Pasted, "zero SendInput");
        Assert.IsEmpty(handing.Uses(), "zero G10 uses recorded");
        CollectionAssert.Contains(handing.Steps, "hide", "flyout hid before the after-hide Kept exit ran");
        var notification = handing.Notifications.Shown.Single();
        Assert.IsNull(notification.Heading, "never claims Copied · press Ctrl+V");
        Assert.DoesNotContain("Copied", notification.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Ctrl+V", notification.Text, StringComparison.OrdinalIgnoreCase);
    }

    [TestMethod]
    public async Task ClipboardReplacedBeforeConfirmRefusalRaisesNonCopiedNotificationAndRecordsNoUse()
    {
        using var handing = await Handing.Open("photo.jpg");
        handing.Target.Confirms = new Failure(PasteTargetReasons.Action, "Slack", PasteTargetReasons.Gone);
        handing.Clipboard.AtWrite = () =>
        {
            handing.Clipboard.AnotherProgramWrites(OtherAppClipboard);
            return Task.CompletedTask;
        };

        var pasted = await handing.Paste(handing.Items, RecordingTarget.App("Slack"));

        Assert.IsFalse(pasted.Succeeded);
        Assert.AreEqual(PasteTargetReasons.ClipboardReplaced, pasted.Failure!.Reason);
        Assert.IsEmpty(handing.Target.Pasted, "zero SendInput");
        Assert.IsEmpty(handing.Uses(), "zero G10 uses recorded");
        var notification = handing.Notifications.Shown.Single();
        Assert.IsNull(notification.Heading, "never claims Copied · press Ctrl+V");
        Assert.DoesNotContain("Copied", notification.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Ctrl+V", notification.Text, StringComparison.OrdinalIgnoreCase);
    }

    [TestMethod]
    public async Task ClipboardReplacedDuringActivateAndPasteSkipsSendInputRaisesNonCopiedNotificationAndRecordsNoUse()
    {
        using var handing = await Handing.Open("photo.jpg");
        var hold = new TaskCompletionSource();
        handing.Target.HoldPaste = hold.Task;

        var pasting = handing.Paste(handing.Items, RecordingTarget.App("Slack"));
        await Handing.Eventually(() => handing.Steps.Contains("activate and paste Slack"));
        handing.Clipboard.AnotherProgramWrites(OtherAppClipboard);
        hold.SetResult();

        var pasted = await pasting;

        Assert.IsFalse(pasted.Succeeded);
        Assert.AreEqual(PasteTargetReasons.ClipboardReplaced, pasted.Failure!.Reason);
        Assert.IsEmpty(handing.Target.Pasted, "zero SendInput when clipboard was replaced during wait");
        Assert.IsEmpty(handing.Uses(), "zero G10 uses recorded");
        var notification = handing.Notifications.Shown.Single();
        Assert.IsNull(notification.Heading, "never claims Copied · press Ctrl+V");
        Assert.DoesNotContain("Copied", notification.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Ctrl+V", notification.Text, StringComparison.OrdinalIgnoreCase);
        StringAssert.Contains(notification.Text, "Slack");
    }
}
