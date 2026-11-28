using Avalonia.Controls;
using Avalonia.Input;
using ImageStash.Layers;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;
using static ImageStash.Tests.Support.TagMenuControls;

namespace ImageStash.Tests.Window;

[TestClass]
public sealed class TagManagementTests
{
    [TestMethod]
    [DataRow("chip")]
    [DataRow("chip picker")]
    [DataRow("selection picker")]
    [DataRow("preview picker")]
    public async Task TheTagMenuRemovesAllCarriersAndUndoRestoresOnlyThoseCarriers(string origin)
    {
        using var listed = await ListedStash.Open();
        var carrier = await listed.Stash.Import("reaction by tag");
        var outside = await listed.Stash.Import("outside the search");
        var caption = await listed.Stash.ImportFixture("captioned", "still.png");
        var other = await listed.Stash.Import("third carrier after removal");
        var saved = await listed.Stash.SaveEdit(caption,
            new LayerList([new CaptionBarLayer("reaction shared", "Segoe UI", 12, new(0, 0, 0, 255), Outline.None)]));
        Assert.IsTrue(saved.Succeeded, saved.Failure?.Sentence);
        listed.Stash.Tag(carrier.Id, "shared");
        listed.Stash.Tag(outside.Id, "shared");
        listed.Stash.Tag(outside.Id, "keep");

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            await listed.Listing.ShowScope(Scope.All);
            await listed.Listing.SetQuery("reaction shared");
            listed.Listing.Select([carrier.Id], carrier.Id);
            var places = listed.Listing.Chips.Select(chip => chip.Tag).ToArray();
            var source = await OpenOrigin(listed, origin, carrier);
            var command = RemoveCommand(source, "Remove from all 2 items");
            Assert.AreEqual("reaction shared", listed.Listing.Query);
            CollectionAssert.AreEquivalent(new[] { carrier.Id, caption.Id }, listed.Listing.Items.Select(item => item.Id).ToArray());
            CollectionAssert.AreEqual(new[] { "shared" }, await Tags(listed, carrier));

            await listed.WaitForOrganising(() => Click(command));

            CollectionAssert.AreEqual(new[] { caption.Id }, listed.Listing.Items.Select(item => item.Id).ToArray());
            CollectionAssert.AreEqual(places, listed.Listing.Chips.Select(chip => chip.Tag).ToArray());
            Assert.AreEqual(0, listed.Listing.Chips.Single(chip => chip.Tag == "shared").Items);
            CollectionAssert.AreEqual(new[] { "keep" }, await Tags(listed, outside));
            Assert.IsEmpty(await Tags(listed, caption));
            var removal = listed.Notices.Shown.Single();
            Assert.AreEqual("Removed #shared from 2 items", removal.Text);
            Assert.IsTrue(listed.Notices.OffersUndo(removal));

            await listed.Listing.ShowScope(Scope.All);
            listed.Listing.Select([other.Id], other.Id);
            Assert.IsTrue((await listed.Organising.AddTag([other], "shared")).Succeeded);
            if (origin == "chip")
            {
                await listed.Press(Key.Z, KeyModifiers.Control, KeyPlace.Grid);
            }
            else
            {
                await listed.Notices.Undo(removal);
            }

            Assert.AreEqual(3, listed.Listing.Tags.Single(tag => tag.Tag == "shared").Items);
            CollectionAssert.AreEqual(new[] { "shared" }, await Tags(listed, carrier));
            CollectionAssert.AreEquivalent(new[] { "keep", "shared" }, await Tags(listed, outside));
            CollectionAssert.AreEqual(new[] { "shared" }, await Tags(listed, other));
            Assert.IsEmpty(await Tags(listed, caption));
            CollectionAssert.AreEqual(new[] { other.Id }, listed.Listing.SelectedItems.Select(item => item.Id).ToArray());
        }));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AGreyLiveChipOffersRemovalAndItsUndoEndsOnDismissalOrExpiry(bool expiring)
    {
        using var listed = await ListedStash.Open();
        var carrier = await listed.Stash.Import("outside");
        await listed.Stash.Import("bare");
        listed.Stash.Tag(carrier.Id, "shared");

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            await listed.Listing.ShowScope(Scope.All);
            var row = Chips(listed);
            await listed.Listing.SetUntaggedOnly(true);
            var grey = Chip(row, "shared");
            Assert.IsLessThan(1, grey.Opacity);
            Click(grey);
            Assert.AreEqual("", listed.Listing.Query);
            Assert.IsTrue(listed.Listing.UntaggedOnly);

            var remove = RemoveCommand(grey, "Remove from all 1 item");
            await listed.WaitForOrganising(() => Click(remove));

            Assert.AreSame(grey, Chip(row, "shared"));
            Assert.IsFalse(grey.IsEnabled);
            Assert.IsFalse(RequestMenu(grey).Handled);
            var notice = listed.Notices.Shown.Single();
            Assert.AreEqual("Removed #shared from 1 item", notice.Text);
            Assert.IsTrue(listed.Notices.OffersUndo(notice));
            if (expiring)
            {
                listed.Stash.Clock.Now += TimeSpan.FromSeconds(20);
                listed.Notices.Sweep();
            }
            else
            {
                listed.Notices.Dismiss(notice);
            }

            Assert.IsFalse(listed.Notices.OffersUndo(notice));
            await listed.Notices.Undo(notice);
            Assert.IsEmpty(await Tags(listed, carrier));
        }));
    }

    [TestMethod]
    public async Task AChipThatNarrowsTheMatchesOffersTheWholeStashCount()
    {
        using var listed = await ListedStash.Open();
        var first = await listed.Stash.Import("animal one");
        await listed.Stash.Import("animal two");
        var third = await listed.Stash.Import("elsewhere");
        listed.Stash.Tag(first.Id, "shared");
        listed.Stash.Tag(third.Id, "shared");

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            await listed.Listing.SetQuery("animal ");
            Assert.AreEqual(1, listed.Listing.Chips.Single().Items, "one match carries the narrowing tag");
            var remove = RemoveCommand(Chip(Chips(listed), "shared"), "Remove from all 2 items");
            await listed.WaitForOrganising(() => Click(remove));

            Assert.AreEqual("Removed #shared from 2 items", listed.Notices.Shown.Single().Text);
            Assert.IsEmpty(await Tags(listed, first));
            Assert.IsEmpty(await Tags(listed, third));
        }));
    }

    [TestMethod]
    [DataRow(Key.Enter, KeyModifiers.None, KeyAction.Handoff)]
    [DataRow(Key.Z, KeyModifiers.Control, KeyAction.UndoNotice)]
    [DataRow(Key.Z, KeyModifiers.Control, KeyAction.None)]
    [DataRow(Key.V, KeyModifiers.Control, KeyAction.Paste)]
    [DataRow(Key.Escape, KeyModifiers.None, KeyAction.Escape)]
    public async Task AKeyPressedInTheTagMenuStaysHeldWhenFocusReturnsToTheStash(
        Key key, KeyModifiers modifiers, KeyAction action)
    {
        using var listed = await ListedStash.Open();
        var carrier = await listed.Stash.Import("carrier");
        listed.Stash.Tag(carrier.Id, "shared");
        await listed.Listing.ShowScope(Scope.All);

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var keys = new PressOnce();
            var chip = Chip(new ChipRow(listed.Listing, listed.Organising, () => null, keys), "shared");
            var remove = RemoveCommand(chip, "Remove from all 1 item");

            chip.ContextMenu!.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers });
            await listed.WaitForOrganising(() => Click(remove));

            var repeat = StashKeys.WithTagListOpen(key, modifiers, keys.Acting(key, action));
            Assert.AreEqual(KeyAction.Held, repeat);
            keys.Released(key);
            Assert.AreEqual(action, keys.Acting(key, action));
        }));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(3)]
    public async Task AStaleCountChangesNothingAndRefreshesTheNextOffer(int carriersAtClick)
    {
        using var listed = await ListedStash.Open();
        var first = await listed.Stash.Import("one");
        var second = await listed.Stash.Import("two");
        var third = await listed.Stash.Import("three");
        var store = listed.Stash.Store!;
        Assert.IsTrue((await store.AddTag([first, second], "shared")).All(result => result.Succeeded));

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            await listed.Listing.ShowScope(Scope.All);
            var remove = RemoveCommand(Chip(Chips(listed), "shared"), "Remove from all 2 items");
            if (carriersAtClick == 3)
            {
                Assert.IsTrue((await store.AddTag([third], "shared")).Single().Succeeded);
            }
            else
            {
                Assert.IsTrue((await store.RemoveTag(carriersAtClick == 0 ? [first, second] : [second], "shared")).All(result => result.Succeeded));
            }

            await listed.WaitForOrganising(() => Click(remove));

            Assert.AreEqual(carriersAtClick, listed.Listing.Tags.SingleOrDefault()?.Items ?? 0);
            Assert.AreEqual(carriersAtClick, (await listed.Stash.All()).Count(item => item.Tags.Contains("shared")));
            var notice = listed.Notices.Shown.Single();
            StringAssert.Contains(notice.Text, carriersAtClick == 0 ? "no item carries this tag" : $"{carriersAtClick} item");
            Assert.IsFalse(listed.Notices.OffersUndo(notice));
            if (carriersAtClick > 0)
            {
                var fresh = RemoveCommand(Chip(Chips(listed), "shared"),
                    carriersAtClick == 1 ? "Remove from all 1 item" : "Remove from all 3 items");
                await listed.WaitForOrganising(() => Click(fresh));
                Assert.IsEmpty(listed.Listing.Tags);
            }
        }));
    }

    [TestMethod]
    public async Task ARefusedRemovalNamesTheFailureAndLeavesEveryCarrier()
    {
        using var listed = await ListedStash.Open();
        var first = await listed.Stash.Import("one");
        var second = await listed.Stash.Import("two");
        listed.Stash.Tag(first.Id, "shared");
        listed.Stash.Tag(second.Id, "shared");
        listed.Stash.SqlWhileOpen($"CREATE TRIGGER refuse_tag BEFORE DELETE ON tags WHEN OLD.item_id = {second.Id} BEGIN SELECT RAISE(ABORT, 'write refused'); END");

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            await listed.Listing.ShowScope(Scope.All);
            var remove = RemoveCommand(Chip(Chips(listed), "shared"), "Remove from all 2 items");
            await listed.WaitForOrganising(() => Click(remove));

            var notice = listed.Notices.Shown.Single();
            StringAssert.Contains(notice.Text, "Couldn't remove tag from all items");
            StringAssert.Contains(notice.Text, "#shared");
            StringAssert.Contains(notice.Text, "write refused");
            Assert.IsFalse(listed.Notices.OffersUndo(notice));
            Assert.AreEqual(2, listed.Listing.Tags.Single().Items);
            CollectionAssert.AreEqual(new[] { "shared" }, await Tags(listed, first));
            CollectionAssert.AreEqual(new[] { "shared" }, await Tags(listed, second));
        }));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ExportIncludesAnAcceptedUndoAndEndsAnUndoInAHiddenWindow(bool showing)
    {
        using var listed = await ListedStash.Open();
        using var reopened = await ListedStash.Open();
        var carrier = await listed.Stash.ImportFixture("carrier", "still.png");
        listed.Stash.Tag(carrier.Id, "shared");
        var archive = listed.Stash.Outside("tagged.zip");
        listed.Dialogs.SaveAnswer = () => Task.FromResult<string?>(archive);

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            await listed.Listing.ShowScope(Scope.All);
            var remove = RemoveCommand(Chip(Chips(listed), "shared"), "Remove from all 1 item");
            await listed.WaitForOrganising(() => Click(remove));
            var undo = listed.Notices.Shown.Single();
            Assert.IsTrue(listed.Notices.OffersUndo(undo));

            listed.WindowShowing.Seen(visible: showing, minimised: false);
            const string waitingForUndo = "Waiting for the Undo of a notice before exporting your stash…";
            var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Changed()
            {
                if (listed.Transferring.ExportLine == waitingForUndo)
                {
                    waiting.TrySetResult();
                }
            }

            listed.Transferring.Changed += Changed;
            var export = listed.Transferring.Export(null!);
            if (showing)
            {
                try
                {
                    Assert.AreSame(waiting.Task, await Task.WhenAny(waiting.Task, export));
                    Assert.IsFalse(export.IsCompleted);
                }
                finally
                {
                    await listed.Notices.Undo(undo);
                }
            }

            listed.Transferring.Changed -= Changed;
            var exported = await export;
            Assert.IsTrue(exported.Succeeded, exported.Failure?.Sentence);
            Assert.IsFalse(listed.Notices.OffersUndo(undo));
            var imported = await reopened.ImportStash(archive);
            Assert.IsTrue(imported.Succeeded, imported.Failure?.Sentence);
            var restored = (await reopened.Listing.Store!.All()).Value!.Single();
            CollectionAssert.AreEqual(showing ? new[] { "shared" } : [], restored.Tags.ToArray());
        }));
    }

    [TestMethod]
    public async Task AMenuFromThePreviousStashCannotRemoveTheReplacementTag()
    {
        using var listed = await ListedStash.Open();
        using var replacement = await ListedStash.Open();
        var before = await listed.Stash.ImportFixture("old carrier", "still.png");
        var after = await replacement.Stash.ImportFixture("replacement carrier", "still.png");
        Assert.AreEqual(before.Id, after.Id);
        listed.Stash.Tag(before.Id, "shared");
        replacement.Stash.Tag(after.Id, "shared");
        var archive = replacement.Stash.Outside("replacement.zip");
        replacement.Dialogs.SaveAnswer = () => Task.FromResult<string?>(archive);
        Assert.IsTrue((await replacement.Transferring.Export(null!)).Succeeded);

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            await listed.Listing.ShowScope(Scope.All);
            var remove = RemoveCommand(Chip(Chips(listed), "shared"), "Remove from all 1 item");
            Assert.IsTrue((await listed.ImportStash(archive)).Succeeded);

            Click(remove);
            Assert.IsFalse(listed.Organising.Changing, "the replaced stash has no live command from the old menu");
            var result = (await listed.Listing.Store!.All()).Value!.Single();

            Assert.AreEqual(after.Name, result.Name);
            CollectionAssert.AreEqual(new[] { "shared" }, result.Tags.ToArray());
            Assert.IsFalse(listed.Notices.Shown.Any(listed.Notices.OffersUndo));
        }));
    }

    [TestMethod]
    public async Task SearchAndCataloguePaintTogetherWhenARemovalCommitsBeforeTheReadReachesTheWindow()
    {
        using var listed = await ListedStash.Open();
        var carrier = await listed.Stash.Import("carrier");
        listed.Stash.Tag(carrier.Id, "shared");
        await listed.Listing.SetQuery("shared");

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            Task reading;
            Task<Outcome<TagRemoval>> removing;
            using (listed.Stash.HoldStore())
            {
                reading = listed.Listing.Refresh();
                removing = listed.Stash.Store!.RemoveTagFromAll("shared", 1);
            }

            // Hold the dispatcher here so the write can land before the completed read is painted.
            var removed = removing.GetAwaiter().GetResult();
            Assert.IsNotNull(removed.Value?.Receipt, removed.Failure?.Sentence);
            await reading;

            CollectionAssert.AreEqual(new[] { carrier.Id }, listed.Listing.Items.Select(item => item.Id).ToArray());
            CollectionAssert.AreEqual(new[] { new TagCount("shared", 1) }, listed.Listing.Tags.ToArray());
            await listed.Listing.Refresh();
            Assert.IsEmpty(listed.Listing.Items);
            Assert.IsEmpty(listed.Listing.Tags);
        }));
    }

    [TestMethod]
    [DataRow("chip")]
    [DataRow("chip picker")]
    [DataRow("selection picker")]
    [DataRow("preview picker")]
    public async Task TheTagMenuOffersPinTagAndUnpinTagLiveFromEveryOriginAndNeverBareUnpin(string origin)
    {
        using var listed = await ListedStash.Open();
        var item = await listed.Stash.Import("picture");
        var other = await listed.Stash.Import("other");
        listed.Stash.Tag(item.Id, "shared");
        listed.Stash.Tag(other.Id, "other");

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            await listed.Listing.ShowScope(Scope.All);
            listed.Listing.Select([item.Id], item.Id);
            var source = await OpenOrigin(listed, origin, item);

            Assert.IsTrue(RequestMenu(source).Handled);
            var headers = source.ContextMenu!.Items.OfType<MenuItem>().Select(i => i.Header as string).ToArray();
            CollectionAssert.AreEqual(new[] { "Pin tag", "Rename tag…", "Remove from all 1 item" }, headers);
            Assert.IsFalse(headers.Contains("Unpin"), "menu never uses bare Unpin (collides with window pin)");
            var pin = source.ContextMenu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Pin tag"));

            await listed.WaitForOrganising(() => Click(pin));
            Assert.IsTrue(listed.Listing.IsPinned("shared"));
            CollectionAssert.AreEqual(new[] { "shared" }, listed.Listing.PinnedChips.Select(c => c.Tag).ToArray());
            CollectionAssert.AreEqual(new[] { "other" }, listed.Listing.Chips.Select(c => c.Tag).ToArray());
            Assert.IsEmpty(listed.Notices.Shown, "pinning raises no notice");

            // Re-open the menu on the same tag from this origin: it now reads Unpin tag live.
            var afterPin = await OpenOrigin(listed, origin, item);
            Assert.IsTrue(RequestMenu(afterPin).Handled);
            var pinnedHeaders = afterPin.ContextMenu!.Items.OfType<MenuItem>().Select(i => i.Header as string).ToArray();
            CollectionAssert.AreEqual(new[] { "Unpin tag", "Rename tag…", "Remove from all 1 item" }, pinnedHeaders);
            Assert.IsFalse(pinnedHeaders.Contains("Unpin"), "menu never uses bare Unpin");
            var unpin = afterPin.ContextMenu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Unpin tag"));

            await listed.WaitForOrganising(() => Click(unpin));
            Assert.IsFalse(listed.Listing.IsPinned("shared"));
            Assert.IsEmpty(listed.Listing.PinnedChips);
            CollectionAssert.AreEqual(new[] { "other", "shared" }, listed.Listing.Chips.Select(c => c.Tag).ToArray());
            Assert.IsEmpty(listed.Notices.Shown, "unpinning raises no notice");
        }));
    }

    [TestMethod]
    public async Task TheTagMenuReadsPinStateWhenOpenedRatherThanWhenConstructed()
    {
        using var listed = await ListedStash.Open();
        var item = await listed.Stash.Import("picture");
        listed.Stash.Tag(item.Id, "shared");

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            await listed.Listing.ShowScope(Scope.All);
            // Build a picker row (and its TagManagementMenu) while unpinned, then pin before opening the menu.
            var unpinnedRow = await OpenOrigin(listed, "chip picker", item);
            Assert.IsTrue((await listed.Organising.PinTag(listed.Listing.Store!, "shared")).Succeeded);
            Assert.IsTrue(RequestMenu(unpinnedRow).Handled);
            Assert.AreEqual("Unpin tag", unpinnedRow.ContextMenu!.Items.OfType<MenuItem>().First().Header,
                "menu constructed before pinning reads Unpin tag when opened after pinning");

            // Build a picker row while pinned, then unpin before opening the menu.
            var pinnedRow = await OpenOrigin(listed, "chip picker", item);
            Assert.IsTrue((await listed.Organising.UnpinTag(listed.Listing.Store!, "shared")).Succeeded);
            Assert.IsTrue(RequestMenu(pinnedRow).Handled);
            Assert.AreEqual("Pin tag", pinnedRow.ContextMenu!.Items.OfType<MenuItem>().First().Header,
                "menu constructed while pinned reads Pin tag when opened after unpinning");
        }));
    }

    [TestMethod]
    public async Task AMenuOpenedBeforeImportStashPinsNothingOnTheReplacedStash()
    {
        using var listed = await ListedStash.Open();
        using var replacement = await ListedStash.Open();
        var before = await listed.Stash.ImportFixture("old carrier", "still.png");
        var after = await replacement.Stash.ImportFixture("replacement carrier", "still.png");
        listed.Stash.Tag(before.Id, "shared");
        replacement.Stash.Tag(after.Id, "shared");
        var archive = replacement.Stash.Outside("replacement.zip");
        replacement.Dialogs.SaveAnswer = () => Task.FromResult<string?>(archive);
        Assert.IsTrue((await replacement.Transferring.Export(null!)).Succeeded);

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            await listed.Listing.ShowScope(Scope.All);
            var chip = Chip(Chips(listed), "shared");
            Assert.IsTrue(RequestMenu(chip).Handled);
            var pin = chip.ContextMenu!.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Pin tag"));
            Assert.IsTrue((await listed.ImportStash(archive)).Succeeded);

            Click(pin);
            Assert.IsFalse(listed.Organising.Changing, "stale menu from replaced stash starts no pin");
            Assert.IsFalse(listed.Listing.IsPinned("shared"), "replacement stash stays unpinned");
            Assert.IsEmpty(listed.Listing.PinnedChips);
        }));
    }

    private static MenuItem RemoveCommand(Button source, string label)
    {
        Assert.IsTrue(RequestMenu(source).Handled, "the requested tag has a context menu");
        return source.ContextMenu!.Items.OfType<MenuItem>().Single(item => Equals(item.Header, label));
    }

    private static async Task<string[]> Tags(ListedStash listed, StashItem item) =>
        (await listed.Stash.All()).Single(row => row.Id == item.Id).Tags.ToArray();
}
