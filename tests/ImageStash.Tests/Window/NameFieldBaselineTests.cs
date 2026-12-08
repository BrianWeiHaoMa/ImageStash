using Avalonia.Controls;
using Avalonia.LogicalTree;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// <see cref="NameField"/> tracks its edit-start baseline and actual user edits so blurring, pressing Enter, or stepping
/// an untouched field while an external or in-flight rename completes never reverts the newer stored name (G16, G17, G19),
/// whereas actually typing a new name still commits it.
/// </summary>
[TestClass]
public sealed class NameFieldBaselineTests
{
    [TestMethod]
    public async Task CaptureCardUntouchedFieldNeverRevertsExternalRenameOnBlurOrEnterWhileTypedEditStillRenames()
    {
        using var listed = await ListedStash.Open();
        var shot = await listed.Stash.ImportFixture("old name", "still.png");

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            listed.CaptureNotification.Raise(shot, CaptureKind.Screenshot, onClipboard: false, lengthMs: null);
            var card = CaptureCardPresses.Newest(listed.Notifications);

            // 1. Focus field without typing while an external rename changes the item to "new name".
            card.Field.Edit();
            Assert.IsTrue((await listed.Renaming.Rename(shot, "new name")).Succeeded);
            var renamed = (await listed.Stash.All()).Single(item => item.Id == shot.Id);
            card.Field.Show(renamed);

            card.WindowDeactivated();
            Assert.IsFalse(card.Field.IsEditing);
            Assert.AreEqual("new name", (await listed.Stash.All()).Single(item => item.Id == shot.Id).Name,
                "blurring an untouched CaptureCard NameField must not revert an external rename");

            // 2. Same on Enter without typing.
            card.Field.Edit();
            Assert.IsTrue((await listed.Renaming.Rename(renamed, "newer name")).Succeeded);
            var newer = (await listed.Stash.All()).Single(item => item.Id == shot.Id);
            card.Field.Show(newer);

            card.Field.CommitAsEnter();
            Assert.AreEqual("newer name", (await listed.Stash.All()).Single(item => item.Id == shot.Id).Name,
                "pressing Enter on an untouched CaptureCard NameField must not revert an external rename");

            // 3. Typing and then reverting back to edit-start baseline while external rename lands must not revert.
            card.Field.Edit();
            var box = card.Field.GetLogicalDescendants().OfType<TextBox>().Single();
            box.Text = "temp";
            box.Text = "newer name";
            Assert.IsTrue((await listed.Renaming.Rename(newer, "external three")).Succeeded);
            var third = (await listed.Stash.All()).Single(item => item.Id == shot.Id);
            card.Field.Show(third);

            card.WindowDeactivated();
            Assert.AreEqual("external three", (await listed.Stash.All()).Single(item => item.Id == shot.Id).Name,
                "returning text to the edit-start baseline must not overwrite a newer external rename");

            // 4. Actually typing a new name and committing renames the item to the typed text.
            card.Field.Edit();
            box.Text = "user typed";
            card.WindowDeactivated();
            await Handing.Eventually(() => card.Field.Shown == "user typed");
            Assert.AreEqual("user typed", (await listed.Stash.All()).Single(item => item.Id == shot.Id).Name);
        }));
    }

    [TestMethod]
    public async Task PreviewUntouchedNameFieldNeverRevertsExternalRenameOnCommitDraftOrEnterWhileTypedEditStillRenames()
    {
        using var listed = await ListedStash.Open();
        var item = await listed.Stash.ImportFixture("old preview", "still.png");
        await listed.Listing.ShowScope(Scope.All);

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var host = new PreviewRunHost(listed);
            host.Preview.Open(item);

            // Start editing "old preview", then an external/in-flight rename completes to "new preview".
            host.Preview.EditName();
            Assert.IsTrue((await listed.Renaming.Rename(item, "new preview")).Succeeded);
            var updated = (await listed.Stash.All()).Single(i => i.Id == item.Id);
            host.NameField.Show(updated);

            Assert.IsFalse(host.Preview.HoldsTypedText, "untouched field does not hold user-typed text");
            Assert.IsNull(host.Preview.CommitDraft(), "CommitDraft must not issue a stale rename");
            Assert.AreEqual("new preview", (await listed.Stash.All()).Single(i => i.Id == item.Id).Name);

            // Reopen edit on "new preview", external rename sets "newer preview", press Enter without typing.
            host.Preview.EditName();
            Assert.IsTrue((await listed.Renaming.Rename(updated, "newer preview")).Succeeded);
            var newer = (await listed.Stash.All()).Single(i => i.Id == item.Id);
            host.NameField.Show(newer);

            host.NameField.CommitAsEnter();
            await Handing.Eventually(() => host.Preview.PendingCommit is null);
            Assert.AreEqual("newer preview", (await listed.Stash.All()).Single(i => i.Id == item.Id).Name,
                "Enter on an untouched Preview NameField must not revert an external rename");

            // Actually typing a change in Preview still commits it.
            host.Preview.EditName();
            host.NameBox.Text = "typed in preview";
            Assert.IsTrue(host.Preview.HoldsTypedText);
            var commit = host.Preview.CommitDraft();
            Assert.IsNotNull(commit);
            Assert.IsTrue((await commit).Succeeded);
            Assert.AreEqual("typed in preview", (await listed.Stash.All()).Single(i => i.Id == item.Id).Name);
        }));
    }

    [TestMethod]
    public async Task PreviewUntouchedNameShownCommittedAgainNeverRevertsARenameStillRunning()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.FromSeconds(5));
        var item = await listed.Stash.ImportFixture("cat", "still.png");
        await listed.Listing.ShowScope(Scope.All);

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var host = new PreviewRunHost(listed);
            host.Preview.Open(item);

            // A capture card's rename retried for a held file while Enter commits the untouched name the preview still shows.
            Task<Outcome> running;
            using (new FileStream(item.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                running = listed.Renaming.Rename(item, "card name");
                host.Preview.EditName();
                Assert.AreEqual("cat", host.NameBox.Text);
                host.NameField.CommitAsEnter();
            }

            Assert.IsTrue((await running).Succeeded);
            await Handing.Eventually(() => host.Preview.PendingCommit is null);
            var stored = (await listed.Stash.All()).Single(i => i.Id == item.Id);
            Assert.AreEqual(("card name", "card name.png"), (stored.Name, stored.FileName), "the name shown committed again never reverts a rename still running");
        }));
    }
}
