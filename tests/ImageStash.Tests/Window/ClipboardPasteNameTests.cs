using Avalonia.Input;
using ImageStash.Media;
using ImageStash.Seams;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// A clipboard image pasted into the window opens its name in edit through the preview (G13, G17): selected so typing
/// replaces it, Enter confirms and Esc keeps it, keys afterward belonging to the preview (G7, G19); clicking the paste
/// notice's Undo while the name stands open removes the item and closes the preview without renaming or failing; and
/// the name opens only where the import's end hands focus to the grid (<see cref="ImportEnd.ApplyBatchShown"/>, G12).
/// </summary>
[TestClass]
public sealed class ClipboardPasteNameTests
{
    [TestMethod]
    public async Task APastedImageOpensItsNameInEditSelectedSoTypingAndEnterRenamesAndEscKeepsIt()
    {
        using var pasting = await ListedStash.Open(SetClock.Ahead);
        await pasting.Stash.ImportFixture("older", "still.png");
        await pasting.Summon();
        pasting.Clipboard.Reading = Picture(MediaFixtures.Bytes("transparent.png"), null);

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var host = new PreviewRunHost(pasting);
            try
            {
                await host.Press(Key.V, KeyModifiers.Control);
                await pasting.Listing.Settle();
                await host.Preview.Refresh();

                var pasted = (await pasting.Stash.All()).Single(item => item.Name.StartsWith("Pasted ", StringComparison.Ordinal));
                Assert.AreEqual((Scope.All, ""), (pasting.Listing.Scope, pasting.Listing.Query), "All behind the preview");
                CollectionAssert.AreEqual(new[] { pasted.Id }, pasting.Listing.Selection.ToList(), "pasted item selected behind the preview");
                Assert.IsTrue(host.Preview.IsOpen, "the paste's end opened the preview");
                Assert.AreEqual(pasted.Id, host.Preview.Item?.Id);
                Assert.IsTrue(host.Preview.EditingName, "with its name in edit");
                Assert.AreEqual(KeyPlace.PreviewName, host.Place);
                Assert.AreEqual(pasted.Name, host.NameBox.Text);
                Assert.AreEqual(pasted.Name, host.NameBox.SelectedText, "its text selected so typing replaces it");
                Assert.AreEqual(0, pasting.GridFocusRequests, "focus went to the name, not the grid");

                host.NameBox.Text = "my reaction";
                await host.Press(Key.Enter);
                await Handing.Eventually(() => pasting.Renaming.Busy is null && host.Preview.Item?.Name == "my reaction");
                Assert.AreEqual("my reaction", (await pasting.Stash.Store!.Item(pasted.Id)).Value!.Name, "Enter confirmed the new name");
                Assert.IsFalse(host.Preview.EditingName);
                Assert.AreEqual(KeyPlace.Preview, host.Place, "focus returned to the preview on that item");

                // A second paste: Esc keeps the auto name and leaves the preview on that item.
                pasting.Stash.Clock.Now += TimeSpan.FromSeconds(1);
                host.SetPlace(KeyPlace.SearchBox);
                await host.Press(Key.V, KeyModifiers.Control);
                await pasting.Listing.Settle();
                await host.Preview.Refresh();

                var second = (await pasting.Stash.All()).Single(item => item.Name.StartsWith("Pasted ", StringComparison.Ordinal));
                Assert.IsTrue(host.Preview.EditingName);
                host.NameBox.Text = "abandoned";
                await host.Press(Key.Escape);
                Assert.IsFalse(host.Preview.EditingName);
                Assert.AreEqual(second.Name, (await pasting.Stash.Store!.Item(second.Id)).Value!.Name, "Esc kept the auto name");
                Assert.AreEqual(KeyPlace.Preview, host.Place);
                Assert.AreEqual(second.Id, host.Preview.Item?.Id);
            }
            finally
            {
                await host.LetGo();
            }
        }));
    }

    [TestMethod]
    public async Task AfterEnterOrEscInThePastedNameKeysAreThePreviewsForCtrlZEnterAndEsc()
    {
        using var pasting = await ListedStash.Open(SetClock.Ahead);
        await pasting.Stash.ImportFixture("older", "still.png");
        await pasting.Summon();
        pasting.Clipboard.Reading = Picture(MediaFixtures.Bytes("transparent.png"), null);

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var host = new PreviewRunHost(pasting);
            try
            {
                await host.Press(Key.V, KeyModifiers.Control);
                await pasting.Listing.Settle();
                await host.Preview.Refresh();
                var first = host.Preview.Item!;
                await host.Press(Key.Escape);
                Assert.AreEqual(KeyPlace.Preview, host.Place);

                // Enter hands the item over.
                Assert.AreEqual(KeyAction.Handoff, await host.Press(Key.Enter));
                Assert.HasCount(1, pasting.Clipboard.Written, "Enter in the preview handed the pasted item over");

                // Esc closes the preview with the pasted item selected in the grid.
                Assert.AreEqual(KeyAction.Escape, await host.Press(Key.Escape));
                Assert.IsFalse(host.Preview.IsOpen);
                Assert.AreEqual(KeyPlace.Grid, host.Place);
                CollectionAssert.AreEqual(new[] { first.Id }, pasting.Listing.Selection.ToList());

                // Second paste: Enter in the name, then Ctrl+Z runs the paste notice's Undo.
                pasting.Stash.Clock.Now += TimeSpan.FromSeconds(1);
                await host.Press(Key.V, KeyModifiers.Control);
                await pasting.Listing.Settle();
                await host.Preview.Refresh();
                var second = host.Preview.Item!;
                await host.Press(Key.Enter);
                await Handing.Eventually(() => pasting.Renaming.Busy is null);
                Assert.AreEqual(KeyPlace.Preview, host.Place);

                Assert.AreEqual(KeyAction.UndoNotice, await host.Press(Key.Z, KeyModifiers.Control));
                await host.Preview.Refresh();
                Assert.IsFalse((await pasting.Stash.All()).Any(item => item.Id == second.Id), "Ctrl+Z ran the paste notice's Undo");
                Assert.IsFalse(host.Preview.IsOpen, "removing the item closed the preview");
            }
            finally
            {
                await host.LetGo();
            }
        }));
    }

    [TestMethod]
    public async Task ClickingPasteUndoWhileThePastedNameStandsOpenRemovesTheItemClosesPreviewAndFailsNothing()
    {
        using var pasting = await ListedStash.Open(SetClock.Ahead);
        await pasting.Stash.ImportFixture("older", "still.png");
        await pasting.Summon();
        pasting.Clipboard.Reading = Picture(MediaFixtures.Bytes("transparent.png"), null);

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var host = new PreviewRunHost(pasting);
            try
            {
                await host.Press(Key.V, KeyModifiers.Control);
                await pasting.Listing.Settle();
                await host.Preview.Refresh();
                var pasted = host.Preview.Item!;
                Assert.IsTrue(host.Preview.EditingName);
                host.NameBox.Text = "half typed";

                var notice = pasting.Notices.Shown.Single();
                await pasting.Notices.Undo(notice);
                await Handing.Eventually(() => !host.Preview.IsOpen);

                Assert.IsFalse((await pasting.Stash.All()).Any(item => item.Id == pasted.Id), "the pasted item is removed");
                Assert.IsFalse(host.Preview.IsOpen, "the preview closed");
                Assert.IsFalse(host.Preview.EditingName, "no dangling name field");
                Assert.IsEmpty(pasting.Notices.Shown, "nothing said to have failed");
                Assert.IsEmpty(pasting.Failures);
            }
            finally
            {
                await host.LetGo();
            }
        }));
    }

    [TestMethod]
    public async Task TheNameDoesNotOpenWhenMovedOnWhenAFieldOrEditorHoldsFocusAfterFilesAfterFailureOrOnShow()
    {
        using var pasting = await ListedStash.Open(SetClock.Ahead);
        var older = await pasting.Stash.ImportFixture("older", "still.png");
        await pasting.Summon();

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var host = new PreviewRunHost(pasting);
            try
            {
                // 1. Pasting a file does not open the name; focus goes to the grid.
                pasting.Clipboard.Reading = Files(MediaFixtures.Path("photo.jpg"));
                await host.Press(Key.V, KeyModifiers.Control);
                await pasting.Listing.Settle();
                Assert.IsFalse(host.Preview.IsOpen, "a file paste does not open the name");
                Assert.AreEqual(KeyPlace.Grid, host.Place);

                // 2. Refused / unreadable paste does not open the name.
                host.SetPlace(KeyPlace.SearchBox);
                pasting.Clipboard.Reading = Picture([0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4], null);
                await host.Press(Key.V, KeyModifiers.Control);
                Assert.IsFalse(host.Preview.IsOpen, "an unreadable paste does not open the name");

                // 3. Another field ("Tags of …") holding focus keeps it and does not open the name.
                host.SetPlace(KeyPlace.Field);
                pasting.Clipboard.Reading = Picture(MediaFixtures.Bytes("transparent.png"), null);
                await pasting.Paste.Paste();
                Assert.IsFalse(host.Preview.IsOpen, "a field holding focus keeps it");
                Assert.AreEqual(KeyPlace.Field, host.Place);

                // 4. Open editor keeps focus and does not open the name.
                host.SetPlace(KeyPlace.SearchBox);
                await pasting.Editing.Open(older, EditOrigin.Grid);
                await pasting.Paste.Paste();
                Assert.IsFalse(host.Preview.IsOpen, "the open editor keeps focus");
                pasting.Editing.Cancel();

                // 5. Person moved on while paste was queued -> notice offers Show, name does not open; clicking Show focuses grid, not name.
                var held = new HeldBackFile(MediaFixtures.Path("animated.gif"));
                var runningDrop = pasting.Import.Drop(held.Drop);
                var queuedPaste = pasting.Paste.Paste();
                await pasting.Listing.SetQuery("older");
                held.Release();
                await Task.WhenAll(runningDrop, queuedPaste);
                Assert.IsFalse(host.Preview.IsOpen, "person moved on: name does not open");
                var pasteNotice = pasting.Notices.Shown.Last(n => n.Button?.Label == ImportEnd.Show);
                await NoticeButton.Press(pasting.Notices, pasteNotice);
                Assert.IsFalse(host.Preview.IsOpen, "Show selects the batch in the grid without opening the name");
                Assert.AreEqual(KeyPlace.Grid, host.Place);

                // 6. Paste queued behind a running drop with nothing touched is judged at its own end and opens the name.
                host.SetPlace(KeyPlace.SearchBox);
                var held2 = new HeldBackFile(MediaFixtures.Path("animated.webp"));
                var drop2 = pasting.Import.Drop(held2.Drop);
                var paste2 = pasting.Paste.Paste();
                held2.Release();
                await Task.WhenAll(drop2, paste2);
                await host.Preview.Refresh();
                Assert.IsTrue(host.Preview.IsOpen && host.Preview.EditingName, "queued paste judged at its own end opens the name");
            }
            finally
            {
                await host.LetGo();
            }
        }));
    }

    [TestMethod]
    public async Task CtrlVFromThePreviewOrItsFieldsClosesItAndOpensThePastedImagesAutoNameInEdit()
    {
        // The import's end closes the preview onto the grid, so its end hands the grid focus and the name opens (G12, G13).
        using var pasting = await ListedStash.Open(SetClock.Ahead);
        var older = await pasting.Stash.ImportFixture("older", "still.png");
        await pasting.Summon();

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var host = new PreviewRunHost(pasting);
            try
            {
                foreach (var startPlace in new[] { KeyPlace.Preview, KeyPlace.PreviewName, KeyPlace.PreviewTags })
                {
                    host.Preview.Open(older);
                    await host.Preview.Refresh();
                    host.SetPlace(startPlace);

                    pasting.Stash.Clock.Now += TimeSpan.FromSeconds(1);
                    var expectedName = AutoName.Pasted(pasting.Stash.Clock.GetLocalNow());
                    pasting.Clipboard.Reading = Picture(MediaFixtures.Bytes("transparent.png"), null);
                    await host.Press(Key.V, KeyModifiers.Control);
                    await pasting.Listing.Settle();
                    await host.Preview.Refresh();

                    var pasted = (await pasting.Stash.All()).Single(item => item.Name == expectedName);
                    CollectionAssert.AreEqual(new[] { pasted.Id }, pasting.Listing.Selection.ToList(), $"{startPlace}: the pasted item selected");
                    Assert.IsTrue(host.Preview.IsOpen, $"{startPlace}: the preview open again");
                    Assert.AreEqual(pasted.Id, host.Preview.Item?.Id, $"{startPlace}: on the pasted item, not the one it showed");
                    Assert.IsTrue(host.Preview.EditingName, $"{startPlace}: with its name in edit (G13)");
                    Assert.AreEqual(KeyPlace.PreviewName, host.Place);
                    Assert.AreEqual(expectedName, host.NameBox.SelectedText, $"{startPlace}: its F12 auto name, selected");

                    await host.Press(Key.Escape);
                    Assert.AreEqual(expectedName, (await pasting.Stash.Store!.Item(pasted.Id)).Value!.Name, $"{startPlace}: Esc keeps the auto name");
                    await host.Press(Key.Escape);
                    Assert.IsFalse(host.Preview.IsOpen);
                }
            }
            finally
            {
                await host.LetGo();
            }
        }));
    }

    private static Outcome<ClipboardReading> Picture(byte[]? png, MediaFrame? image) =>
        Outcome<ClipboardReading>.Of(new ClipboardReading([], png, image, false));

    private static Outcome<ClipboardReading> Files(params string[] paths) =>
        Outcome<ClipboardReading>.Of(new ClipboardReading(paths.Select(ListedStash.File).ToList(), null, null, false));
}
