using ImageStash.Files;
using ImageStash.Seams;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;
using static ImageStash.Tests.Support.MovingStash;

namespace ImageStash.Tests.Window;

// Import stash… and the clipboard (G26, G36): emptied as the last step before the import's record while it still holds
// ImageStash's latest write of files, and the import refused, everything as it was, while it cannot be.
public sealed partial class TransferringTests
{
    private static readonly TimeSpan ImportWithin = TimeSpan.FromSeconds(30);

    [TestMethod]
    public async Task AnImportEmptiesTheClipboardOfWhicheverItemItHoldsBeforeItsRecord()
    {
        using var listed = await ListedStash.Open();
        var (cat, dog) = (await listed.Stash.ImportFixture("cat", "still.png"), await listed.Stash.ImportFixture("dog", "transparent.png"));
        await listed.Listing.ShowScope(Scope.All);
        await Copied(listed, dog);
        listed.Listing.Select([cat.Id], cat.Id);
        var page = await listed.Offered(await Archive(listed, names: ["one"]));
        var emptying = new TaskCompletionSource();
        listed.Clipboard.HoldEmpty = emptying.Task;
        var claims = new List<bool>();
        listed.Handoff.ClipboardClaimChanged += _ => claims.Add(listed.Handoff.HoldsCapture(dog.Id));
        (ImportPending? Record, bool Emptied, bool[] Claims)? atReplacing = null;
        listed.Stash.RecycleBin.BeforeEach = _ => atReplacing ??= (listed.Settings.Current.ImportPending, listed.Clipboard.Holds is null, [.. claims]);
        var store = listed.Stash.Store!;
        var before = Tree(listed.Stash.Folder.Root);

        var importing = page.ConfirmImport();
        try
        {
            await Handing.Eventually(() => listed.Clipboard.EmptiesAsked.Count == 1);
            var changed = store.AddTag([cat], "late");
            await RecordsNothingWhileItWaits(listed);
            Assert.IsFalse(changed.IsCompleted, "no change runs in between (G36)");
            Assert.AreEqual(StashImport.InProgress, listed.Listing.CannotStartReason);
            CollectionAssert.AreEqual(before, Tree(listed.Stash.Folder.Root));
            var staged = ExportedStash.Beside(listed.Stash).Single();

            emptying.SetResult();
            var imported = await importing.WaitAsync(ImportWithin);

            Assert.IsTrue(imported.Succeeded, imported.Failure?.Sentence);
            Assert.AreNotEqual("", TestStash.Failures(await changed), "the change asked meanwhile found the stash replaced");
            Assert.AreEqual(staged, Path.GetFileName(atReplacing!.Value.Record!.ExtractedFolder), "recorded: the folder staged before");
            Assert.IsTrue(atReplacing.Value.Emptied, "emptied before the stash was replaced (G26)");
            CollectionAssert.AreEqual(new[] { false }, atReplacing.Value.Claims, "a card saying it is on the clipboard is told (G16)");
        }
        finally
        {
            emptying.TrySetResult();
        }

        CollectionAssert.AreEqual(new long?[] { null }, listed.Clipboard.EmptiesAsked, "whichever items it held");
        Assert.IsNull(listed.Clipboard.Holds, "a paste gets nothing");
        Assert.AreEqual((0, 0), (listed.Clipboard.Reads, listed.Clipboard.ImageReads), "judged without reading the clipboard (N9, R5)");
        CollectionAssert.AreEqual(new[] { "one" }, (await listed.Stash.All()).Select(item => item.Name).ToList());
    }

    [TestMethod]
    [DataRow(false, DisplayName = "refused by the archive's validation")]
    [DataRow(true, DisplayName = "stopped by a leftover Move it cannot finish")]
    public async Task AnImportRefusedForAnythingElseLeavesTheClipboardsWriteStandingAndRemembered(bool leftoverMove)
    {
        using var listed = await ListedStash.Open();
        var cat = await listed.Stash.ImportFixture("cat", "still.png");
        await Copied(listed, cat);
        var holds = listed.Clipboard.Holds;
        var archive = await Archive(listed, names: ["one"]);
        if (leftoverMove)
        {
            // What a killed Move left recorded, a folder that is no stash's copy: its cleanup refuses it and the import stops there.
            var partial = Chosen(listed.Stash, "partial");
            File.WriteAllText(Path.Combine(partial, "notes.txt"), "someone's");
            listed.Settings.Change(s => s with { MoveCopyInProgress = partial });
        }
        else
        {
            // Found only as the archive is extracted: its file is not what its store names.
            var damaged = ExportedStash.Rewritten(archive, archive + ".rewritten", ("one.png", null));
            File.Move(damaged, archive, overwrite: true);
        }

        var refused = await listed.ImportStash(archive);

        Assert.IsFalse(refused.Succeeded);
        Assert.AreEqual(leftoverMove ? (StashMove.FinishAction, MoveReasons.NotAStash) : (StashImport.Action, TransferReasons.NotAnExport), (refused.Failure.Action, refused.Failure.Reason));
        Assert.IsEmpty(listed.Clipboard.EmptiesAsked, "the clipboard is asked last (State: Import stash…)");
        Assert.AreSame(holds, listed.Clipboard.Holds, "a paste still gives the copied picture");
        CollectionAssert.AreEqual(new[] { cat.Id }, listed.Clipboard.LastWritten.ToList(), "and a Save of it is still followed (G26)");
        Assert.IsEmpty(ExportedStash.Beside(listed.Stash));
    }

    [TestMethod]
    public async Task AClipboardHeldPastItsRetriesRefusesTheImportByNameAndLeavesTheStashAsItWasToImportAgain()
    {
        using var listed = await ListedStash.Open();
        var cat = await listed.Stash.ImportFixture("cat", "still.png");
        await Copied(listed, cat);
        await listed.Listing.ShowScope(Scope.All);
        var holds = listed.Clipboard.Holds;
        var archive = await Archive(listed, s => s with { Theme = Theme.Dark }, "one");
        var page = await listed.Offered(archive);
        var (settings, before) = (listed.Settings.Current, Tree(listed.Stash.Folder.Root));
        var saved = File.Exists(SettingsPath(listed.Stash)) ? File.GetLastWriteTimeUtc(SettingsPath(listed.Stash)) : default;
        var retrying = new TaskCompletionSource();
        listed.Clipboard.HoldEmpty = retrying.Task;
        listed.Clipboard.FailNextEmpty = RecordingClipboard.Held;

        var importing = page.ConfirmImport();
        try
        {
            await Handing.Eventually(() => listed.Clipboard.EmptiesAsked.Count == 1);
            await RecordsNothingWhileItWaits(listed);
        }
        finally
        {
            retrying.SetResult();
        }

        var refused = await importing.WaitAsync(ImportWithin);

        Assert.AreEqual(Failure.Refusal(StashImport.Action, "export.zip", HeldClipboard.Reason), refused.Failure, "Import stash… is what is refused, and why (G35)");
        CollectionAssert.AreEqual(new[] { refused.Failure!.Sentence }, listed.Notices.Shown.Where(notice => notice.NamesAProblem).Select(notice => notice.Text).ToList(), "said once");
        Assert.AreEqual(refused.Failure.Sentence, page.WarningOf(SettingsPage.ImportTitle), "and on the row");
        Assert.AreEqual(settings, listed.Settings.Current, "the settings as they were (G36)");
        Assert.AreEqual(saved, File.Exists(SettingsPath(listed.Stash)) ? File.GetLastWriteTimeUtc(SettingsPath(listed.Stash)) : default, "no record was ever written");
        CollectionAssert.AreEqual(before, Tree(listed.Stash.Folder.Root), "the stash as it was");
        Assert.IsEmpty(ExportedStash.Beside(listed.Stash), "the extracted folder deleted");
        Assert.IsNull(listed.Listing.CannotStartReason, "changes may begin again");
        Assert.AreSame(holds, listed.Clipboard.Holds);
        CollectionAssert.AreEqual(new[] { cat.Id }, listed.Clipboard.LastWritten.ToList(), "the write still remembered");
        var stillListed = listed.Listing.Items.Single();
        Assert.AreEqual(cat.Id, stillListed.Id, "the window lists it");
        Assert.IsTrue((await listed.Handoff.Copy(null!, [stillListed])).Succeeded, "and hands it over as before");

        var imported = await listed.ImportStash(archive);

        Assert.IsTrue(imported.Succeeded, imported.Failure?.Sentence);
        Assert.IsNull(listed.Clipboard.Holds);
        Assert.AreEqual(Theme.Dark, listed.Settings.Current.Theme);
    }

    [TestMethod]
    [DataRow("another program's copy")]
    [DataRow("the search box's text")]
    [DataRow("no write")]
    public async Task AClipboardHoldingAnythingElseIsNeitherEmptiedNorAReasonToRefuseThoughItIsHeld(string holding)
    {
        using var listed = await ListedStash.Open();
        var cat = await listed.Stash.ImportFixture("cat", "still.png");
        var elsewhere = new ClipboardContent([listed.Stash.Outside("elsewhere.png")], null, null, []);
        if (holding != "no write")
        {
            await Copied(listed, cat);
        }

        if (holding == "another program's copy")
        {
            listed.Clipboard.AnotherProgramWrites(elsewhere);
        }
        else if (holding == "the search box's text")
        {
            Assert.IsTrue((await listed.Handoff.CopyText(null!, "Copy", "cat")).Succeeded);
        }

        listed.Clipboard.FailNextEmpty = RecordingClipboard.Held;

        var imported = await listed.ImportStash(await Archive(listed, names: ["one"]));

        Assert.IsTrue(imported.Succeeded, imported.Failure?.Sentence);
        Assert.IsNotNull(listed.Clipboard.FailNextEmpty, "the held clipboard was never opened");
        Assert.AreSame(holding == "another program's copy" ? elsewhere : null, listed.Clipboard.Holds, "the other copy is still there");
        Assert.IsEmpty(listed.Clipboard.LastWritten, "the replaced stash's write is forgotten (G36)");
    }

    [TestMethod]
    public async Task TheEmptyingWaitsForAWriteUnderWayAndJudgesWhatItLeft()
    {
        using var listed = await ListedStash.Open();
        await Copied(listed, await listed.Stash.ImportFixture("cat", "still.png"));
        var page = await listed.Offered(await Archive(listed, names: ["one"]));
        var writing = new TaskCompletionSource();
        listed.Clipboard.HoldWriteText = writing.Task;
        var copyingText = listed.Handoff.CopyText(null!, "Copy", "cat");
        var importing = page.ConfirmImport();
        try
        {
            await Handing.Eventually(() => Directory.GetDirectories(Path.GetDirectoryName(listed.Stash.Folder.Root)!, "*.importing-*")
                .Any(staged => Directory.EnumerateFiles(staged).Any(StashImportFolders.IsMarker)));
            await RecordsNothingWhileItWaits(listed);
            Assert.IsEmpty(listed.Clipboard.EmptiesAsked, "one write of ImageStash's at a time (G8)");
        }
        finally
        {
            writing.SetResult();
        }

        Assert.IsTrue((await copyingText).Succeeded);
        Assert.IsTrue((await importing.WaitAsync(ImportWithin)).Succeeded);
        CollectionAssert.AreEqual(new[] { "cat" }, listed.Clipboard.TextsWritten, "the text copied stands");
    }

    [TestMethod]
    public async Task AQuitWhileTheClipboardIsHeldEndsTheImportWithNothingRecordedThoughNoAnswerEverComes()
    {
        using var listed = await ListedStash.Open();
        await Copied(listed, await listed.Stash.ImportFixture("cat", "still.png"));
        var page = await listed.Offered(await Archive(listed, names: ["one"]));
        var never = new TaskCompletionSource();
        listed.Clipboard.HoldEmpty = never.Task;
        var before = Tree(listed.Stash.Folder.Root);
        var importing = page.ConfirmImport();
        try
        {
            await Handing.Eventually(() => listed.Clipboard.EmptiesAsked.Count == 1);

            listed.Transferring.CancelForQuit();
            // As the exit closes the store, on the thread that would have answered.
            await Task.Run(listed.Stash.Store!.Dispose).WaitAsync(ImportWithin);
            var ended = await importing.WaitAsync(ImportWithin);

            Assert.AreEqual(HeldFileRetry.CancelledReason, ended.Failure?.Reason, ended.Failure?.Sentence);
            Assert.IsNull(Saved(listed.Stash).ImportPending);
            CollectionAssert.AreEqual(before, Tree(listed.Stash.Folder.Root));
            Assert.IsEmpty(ExportedStash.Beside(listed.Stash));
        }
        finally
        {
            never.SetResult();
        }
    }

    /// <summary>
    /// The import keeps the store's thread at its last step: over several of its looks at the answer, the store still answers
    /// reads and no record is written. The moments between the reads only give a build that goes on the time to show it.
    /// </summary>
    private static async Task RecordsNothingWhileItWaits(ListedStash listed)
    {
        for (var i = 0; i < 10; i++)
        {
            Assert.IsTrue((await listed.Stash.Store!.Count().WaitAsync(ImportWithin)).Succeeded, "a read is answered meanwhile (G1)");
            Assert.IsNull(listed.Settings.Current.ImportPending, "no record while the clipboard still holds the write (State: Import stash…)");
            Assert.IsNull(Saved(listed.Stash).ImportPending);
            await Task.Delay(10);
        }
    }

    private static async Task Copied(ListedStash listed, StashItem item)
    {
        await listed.Listing.Refresh();
        var copied = await listed.Handoff.Copy(null!, [item]);
        Assert.IsTrue(copied.Succeeded, copied.Failure?.Sentence);
    }
}
