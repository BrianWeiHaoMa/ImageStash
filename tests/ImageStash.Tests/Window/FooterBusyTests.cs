using ImageStash.Seams;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// The stash window's one footer busy list (<see cref="WindowBusy"/>, G35, G36): Export stash… and Import stash… show
/// their busy words while waiting for what is in their way and while writing or replacing, through the same list
/// <see cref="StashWindow"/> and Move… read, and clear when the act ends in success or failure.
/// </summary>
[TestClass]
public sealed class FooterBusyTests
{
    [TestMethod]
    public async Task ExportShowsWaitingForARunningImportThenWritingInTheFooterBusyListAndClearsOnSuccessAndFailure()
    {
        using var walked = await StashWithTray.Open();
        var listed = walked.Listed;
        var seen = new List<IReadOnlyList<string>>();
        walked.FooterBusy.Follow(() => seen.Add(walked.FooterBusy.Current()));

        // Hold an import mid-batch so Export stash… waits for it before writing.
        var importReached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseImport = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        listed.Import.FinishPreview = async () =>
        {
            importReached.TrySetResult();
            await releaseImport.Task;
        };
        var source = listed.Stash.Outside("cat.png");
        File.WriteAllBytes(source, MediaFixtures.Bytes("still.png"));
        var importing = listed.Import.Drop(new DropContents([ListedStash.File(source)], false, false, []));
        await importReached.Task;

        var archive = listed.Stash.Outside("mine.zip");
        listed.Dialogs.SaveAnswer = () => Task.FromResult<string?>(archive);
        var exporting = walked.Page().Export(null!);

        await Handing.Eventually(() => walked.FooterBusy.Current().Contains("Waiting for the import before exporting your stash…"));
        Assert.IsTrue(walked.FooterBusy.Current().Contains(listed.Import.Busy!), "the import's own busy state stays alongside the waiting export");

        releaseImport.SetResult();
        await importing;
        // Close the import's Undo notice so the export can begin writing.
        listed.Notices.Close(listed.Notices.Shown.Single());
        var exported = await exporting.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.IsTrue(exported.Succeeded, exported.Failure?.Sentence);
        Assert.IsTrue(seen.Any(words => words.Any(w => w.StartsWith($"Exporting your stash to {archive}: ", StringComparison.Ordinal) && w.Contains("files written"))),
            "the footer followed the export's writing progress while Store wrote");
        Assert.IsEmpty(walked.FooterBusy.Current(), "after success the footer clears even though ExportLine keeps the outcome");
        Assert.AreEqual(Transferring.ExportedWords(archive), listed.Transferring.ExportLine);

        // A failed export (destination held open) also clears the footer.
        var locked = listed.Stash.Outside("locked.zip");
        File.WriteAllBytes(locked, [1, 2, 3]);
        listed.Dialogs.SaveAnswer = () => Task.FromResult<string?>(locked);
        Outcome failed;
        using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            failed = await walked.Page().Export(null!);
        }

        Assert.IsFalse(failed.Succeeded);
        Assert.IsEmpty(walked.FooterBusy.Current(), "after failure the footer clears back to its hints");
    }

    [TestMethod]
    public async Task ImportStashShowsWaitingAndExtractingInTheFooterBusyListAndClearsAfterReplacing()
    {
        using var walked = await StashWithTray.Open();
        var listed = walked.Listed;
        var cat = await listed.Stash.ImportFixture("cat", "still.png");
        var archive = listed.Stash.Outside("backup.zip");
        listed.Dialogs.SaveAnswer = () => Task.FromResult<string?>(archive);
        Assert.IsTrue((await walked.Page().Export(null!)).Succeeded);

        var dog = await listed.Stash.ImportFixture("dog", "photo.jpg");
        Assert.IsTrue((await listed.Deletion.Delete([dog])).Succeeded);
        var page = await listed.Offered(archive);

        var seen = new List<IReadOnlyList<string>>();
        walked.FooterBusy.Follow(() => seen.Add(walked.FooterBusy.Current()));

        var importing = page.ConfirmImport();
        await Handing.Eventually(() => walked.FooterBusy.Current().Contains("Waiting for the Undo of a notice before importing backup.zip…"));

        listed.Notices.Close(listed.Notices.Shown.Single(n => n.UndoLabel is not null));
        var outcome = await importing.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.IsTrue(outcome.Succeeded, outcome.Failure?.Sentence);
        Assert.IsTrue(seen.Any(words => words.Any(w => w.StartsWith("Importing backup.zip: ", StringComparison.Ordinal) && (w.Contains("files extracted") || w.Contains("replacing your stash")))),
            "the footer followed the import's extraction/replacement progress");
        Assert.IsEmpty(walked.FooterBusy.Current(), "after replacing the stash the footer clears even though ImportLine keeps the outcome");
        Assert.AreEqual(Transferring.ImportedWords("backup.zip"), listed.Transferring.ImportLine);
        Assert.AreEqual(cat.Name, (await listed.Stash.All()).Single().Name);
    }

    [TestMethod]
    public async Task MoveAlsoReportsThroughTheSameWindowBusyListAndClearsWhenDone()
    {
        using var walked = await StashWithTray.Open();
        var listed = walked.Listed;
        var cat = await listed.Stash.ImportFixture("cat", "still.png");
        Assert.IsTrue((await listed.Deletion.Delete([cat])).Succeeded);
        var destination = Directory.CreateDirectory(listed.Stash.Outside("moved-stash")).FullName;
        listed.Dialogs.PickFolderAnswer = () => Task.FromResult<string?>(destination);

        var seen = new List<IReadOnlyList<string>>();
        walked.FooterBusy.Follow(() => seen.Add(walked.FooterBusy.Current()));

        var moving = walked.Page().Move(null!);
        await Handing.Eventually(() => walked.FooterBusy.Current().Contains("Waiting for the Undo of a notice before moving your stash…"));

        listed.Notices.Close(listed.Notices.Shown.Single(n => n.UndoLabel is not null));
        var outcome = await moving.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.IsTrue(outcome.Succeeded, outcome.Failure?.Sentence);
        Assert.IsTrue(seen.Any(words => words.Any(w => w.StartsWith($"Moving your stash to {destination}", StringComparison.Ordinal))));
        Assert.IsEmpty(walked.FooterBusy.Current(), "Move clears the footer when it ends");
    }
}
