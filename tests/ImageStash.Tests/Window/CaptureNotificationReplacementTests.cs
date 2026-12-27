using Avalonia.Controls;
using Avalonia.LogicalTree;
using ImageStash.Seams;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// Capture notifications, cards, and <see cref="NotificationOpening"/> across stash replacement (G16, G36):
/// a card raised before a stash replacement with reused numeric ID 1 aborts before capturing a paste target,
/// summoning the window, renaming, undoing, switching scope/selection, or opening the editor on the new stash's item.
/// </summary>
[TestClass]
public sealed class CaptureNotificationReplacementTests
{
    [TestMethod]
    public async Task StaleCaptureCardAbortsBeforeTargetSummonRenameUndoShowOnAllAndEditAfterReplacement()
    {
        using var listed = await ListedStash.Open();
        using var replacement = new TestStash();
        await replacement.Open();
        var oldShot = await listed.Stash.ImportFixture("old shot", "still.png");
        var importedOther = await replacement.ImportFixture("imported dog", "transparent.png");
        var importedSecond = await replacement.ImportFixture("imported bird", "still.png");
        Assert.AreEqual(oldShot.Id, importedOther.Id, "replacement stash reuses ID 1");

        var targets = new RecordingTarget { BeforeHeld = RecordingTarget.App("Discord") };
        var pasteTarget = new PasteTargetHolder();
        var summons = 0;
        var previewClosed = 0;
        _ = new NotificationOpening(listed.CaptureNotification, pasteTarget, targets, (_, _) => summons++, listed.Editing, () => previewClosed++,
            _ => Task.FromResult(Outcome.Done));

        listed.CaptureNotification.Raise(oldShot, CaptureKind.Screenshot, onClipboard: true, lengthMs: null);
        var oldNotice = listed.Notifications.Shown.Single();
        CaptureCard? card = null;
        ControlThread.Run(() => card = (CaptureCard)oldNotice.Card!(oldNotice, listed.Notifications));

        var oldReplacements = listed.Listing.Replacements;
        listed.Clipboard.LastWritten = [oldShot.Id];

        await listed.Listing.Withdraw();
        listed.Listing.StashReplaced();
        await listed.Listing.StashOpened(replacement.Store!);
        await listed.Listing.ShowScope(Scope.Favorites);
        await listed.Listing.SetQuery("bird");

        // 1. Stale card body click & Edit click through NotificationOpening must abort before target capture and summon.
        listed.CaptureNotification.Open(new CaptureOpening(oldShot, null, NotificationInFront: true) { Replacements = oldReplacements });
        listed.CaptureNotification.Open(new CaptureOpening(oldShot, new CaptureEdit(oldShot, Trim: false, oldReplacements), NotificationInFront: true) { Replacements = oldReplacements });
        Assert.IsNull(pasteTarget.Current, "stale capture opening must not change the paste target");
        Assert.AreEqual(0, summons, "stale capture opening must not summon the window");
        Assert.AreEqual(0, previewClosed);
        Assert.IsFalse(listed.Editing.IsOpen, "stale capture Edit must not open the editor on the replacement item");
        Assert.AreEqual(Scope.Favorites, listed.Listing.Scope);
        Assert.AreEqual("bird", listed.Listing.Query);

        // 2. Stale ShowOnAll directly must no-op without closing preview or selecting replacement item 1.
        await listed.CaptureNotification.ShowOnAll(oldShot, () => previewClosed++, oldReplacements);
        Assert.AreEqual(0, previewClosed);
        Assert.AreEqual(Scope.Favorites, listed.Listing.Scope);
        Assert.AreEqual("bird", listed.Listing.Query);

        // 3. Stale card interaction (clicking body / Edit / renaming via deactivation) must not rename or summon.
        ControlThread.Run(() =>
        {
            card!.Field.Edit();
            card.Field.GetLogicalDescendants().OfType<TextBox>().Single().Text = "should not overwrite";
            card.WindowDeactivated();
            card.RaiseEvent(CaptureCardPresses.Body(card));
        });
        Assert.AreEqual(0, summons);

        // 4. Stale Undo must not remove replacement item 1 or empty the clipboard.
        await listed.Notifications.Undo(oldNotice);
        CollectionAssert.AreEqual(new[] { oldShot.Id }, listed.Clipboard.LastWritten!.ToList(), "stale Undo must not empty the clipboard");

        var surviving = (await replacement.All()).Single(item => item.Id == importedOther.Id);
        Assert.AreEqual("imported dog", surviving.Name, "replacement item 1 must stay untouched");
        Assert.HasCount(2, await replacement.All(), "no item in the replacement stash was removed");
    }
}
