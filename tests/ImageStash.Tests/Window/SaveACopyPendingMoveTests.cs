using System.Runtime.Versioning;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;
using static ImageStash.Tests.Support.MovingStash;

namespace ImageStash.Tests.Window;

/// <summary>
/// Pending-Move destination guards for <see cref="ItemMenu.SaveACopy"/> (G9, G29, G30, G35, State: Move): refuses
/// destinations equal to or under <see cref="Settings.PreviousStashFolderPendingRemoval"/> or
/// <see cref="Settings.MoveCopyInProgress"/> directly, in subdirectories, via junctions/aliases, or with <c>\\?\</c>
/// prefixes, rechecking after the picker while preserving <see cref="Moving"/>'s <see cref="ItemMenu.SavingACopy"/>
/// wait and allowing ordinary sibling destinations.
/// </summary>
[TestClass]
[SupportedOSPlatform("windows")]
public sealed class SaveACopyPendingMoveTests
{
    [TestMethod]
    public async Task SaveACopyRefusesPreviousStashFolderPendingRemovalDirectlySubdirJunctionAndExtendedPrefixWhileSiblingSucceeds()
    {
        using var listed = await ListedStash.Open();
        var cat = await listed.Stash.ImportFixture("cat", "photo.jpg");
        await listed.Listing.ShowScope(Scope.All);

        var oldRoot = listed.Stash.Folder.Root;
        var movedTo = Chosen(listed.Stash, "moved");
        listed.Dialogs.PickFolderAnswer = () => Task.FromResult<string?>(movedTo);

        // Hold cat.jpg with FileShare.Read so Move copies and switches, leaving oldRoot pending removal.
        using (new FileStream(cat.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var moved = await listed.Moving.MoveTo(null!).WaitAsync(TimeSpan.FromSeconds(20));
            Assert.IsFalse(moved.Succeeded, "removal should fail while cat.jpg is held");
        }

        Assert.AreEqual(movedTo, Saved(listed.Stash).StashFolder);
        Assert.AreEqual(oldRoot, Saved(listed.Stash).PreviousStashFolderPendingRemoval);

        var liveCat = (await listed.Listing.Store!.All()).Value!.Single(item => item.Id == cat.Id);
        var junction = listed.Stash.Outside("old-stash-link");
        using var link = await Junction(junction, oldRoot);

        var unsafeTargets = new[]
        {
            Path.Combine(oldRoot, "keep.jpg"),
            Path.Combine(oldRoot, "originals", "keep-orig.jpg"),
            Path.Combine(oldRoot, "nested", "keep-sub.jpg"),
            Path.Combine(junction, "via-link.jpg"),
            Path.Combine(junction, "nonexistent-sub", "via-link-sub.jpg"),
            @"\\?\" + Path.Combine(oldRoot, "extended.jpg"),
        };

        foreach (var target in unsafeTargets)
        {
            listed.Dialogs.SaveAnswer = () => Task.FromResult<string?>(target);
            var saved = await listed.ItemMenu.SaveACopy(null!, liveCat, _ => { });
            Assert.IsFalse(saved.Succeeded, $"expected refusal for {target}");
            Assert.IsTrue(saved.Failure!.Refused, saved.Failure.Sentence);
            Assert.AreEqual(ItemMenu.SaveACopyAction, saved.Failure.Action);
            Assert.AreEqual(Path.GetFileName(target), saved.Failure.Subject);
            Assert.AreEqual(MoveReasons.InsidePendingMove, saved.Failure.Reason, saved.Failure.Sentence);
            Assert.IsFalse(File.Exists(target), $"nothing written to {target}");
        }

        // An ordinary sibling outside both the live stash and the pending-Move folder still succeeds.
        var sibling = listed.Stash.Outside("safe-sibling.jpg");
        listed.Dialogs.SaveAnswer = () => Task.FromResult<string?>(sibling);
        var allowed = await listed.ItemMenu.SaveACopy(null!, liveCat, _ => { });
        Assert.IsTrue(allowed.Succeeded, allowed.Failure?.Sentence);
        CollectionAssert.AreEqual(File.ReadAllBytes(liveCat.FilePath), File.ReadAllBytes(sibling));
    }

    [TestMethod]
    public async Task SaveACopyRefusesMoveCopyInProgressDirectlySubdirJunctionAndExtendedPrefixWhileSiblingSucceeds()
    {
        using var listed = await ListedStash.Open();
        var cat = await listed.Stash.ImportFixture("cat", "still.png");
        await listed.Listing.ShowScope(Scope.All);

        var partial = Chosen(listed.Stash, "partial-copy");
        Assert.IsTrue((await listed.Settings.ChangeNow(s => s with { MoveCopyInProgress = partial })).Succeeded);

        var junction = listed.Stash.Outside("partial-link");
        using var link = await Junction(junction, partial);

        var unsafeTargets = new[]
        {
            Path.Combine(partial, "copy.png"),
            Path.Combine(partial, "sub", "copy.png"),
            Path.Combine(junction, "via-link.png"),
            Path.Combine(junction, "missing-sub", "via-link.png"),
            @"\\?\" + Path.Combine(partial, "extended.png"),
        };

        foreach (var target in unsafeTargets)
        {
            listed.Dialogs.SaveAnswer = () => Task.FromResult<string?>(target);
            var saved = await listed.ItemMenu.SaveACopy(null!, cat, _ => { });
            Assert.IsFalse(saved.Succeeded, $"expected refusal for {target}");
            Assert.IsTrue(saved.Failure!.Refused, saved.Failure.Sentence);
            Assert.AreEqual(MoveReasons.InsidePendingMove, saved.Failure.Reason, saved.Failure.Sentence);
            Assert.IsFalse(File.Exists(target), $"nothing written to {target}");
        }

        var sibling = listed.Stash.Outside("safe-copy.png");
        listed.Dialogs.SaveAnswer = () => Task.FromResult<string?>(sibling);
        var allowed = await listed.ItemMenu.SaveACopy(null!, cat, _ => { });
        Assert.IsTrue(allowed.Succeeded, allowed.Failure?.Sentence);
        CollectionAssert.AreEqual(File.ReadAllBytes(cat.FilePath), File.ReadAllBytes(sibling));
    }

    [TestMethod]
    public async Task SaveACopyRechecksDestinationAfterPickerReturnsWhenMoveSwitchedAndLeftOldFolderPendingRemoval()
    {
        using var listed = await ListedStash.Open();
        var cat = await listed.Stash.ImportFixture("cat", "photo.jpg");
        await listed.Listing.ShowScope(Scope.All);

        var oldRoot = listed.Stash.Folder.Root;
        var answer = new TaskCompletionSource<string?>();
        listed.Dialogs.SaveAnswer = () => answer.Task;

        // Open Save a copy… picker BEFORE Move runs.
        var saving = listed.ItemMenu.SaveACopy(null!, cat, _ => { });

        // Move switches to a new folder while the picker is up, leaving oldRoot in PreviousStashFolderPendingRemoval.
        var movedTo = Chosen(listed.Stash, "moved-during-picker");
        listed.Dialogs.PickFolderAnswer = () => Task.FromResult<string?>(movedTo);
        using (new FileStream(cat.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var moved = await listed.Moving.MoveTo(null!).WaitAsync(TimeSpan.FromSeconds(20));
            Assert.IsFalse(moved.Succeeded);
        }

        Assert.AreEqual(oldRoot, Saved(listed.Stash).PreviousStashFolderPendingRemoval);

        // Now the picker returns a path inside oldRoot; Save a copy… must recheck and refuse it.
        var targetInOld = Path.Combine(oldRoot, "picked-after-move.jpg");
        answer.SetResult(targetInOld);
        var saved = await saving;

        Assert.IsFalse(saved.Succeeded, "must recheck pending Move folders after picker returns (G9)");
        Assert.IsTrue(saved.Failure!.Refused, saved.Failure.Sentence);
        Assert.AreEqual(MoveReasons.InsidePendingMove, saved.Failure.Reason, saved.Failure.Sentence);
        Assert.IsFalse(File.Exists(targetInOld));
    }

    [TestMethod]
    public async Task SaveACopyToExternalFolderPointedToByOutwardJunctionInsidePendingMoveFolderSucceeds()
    {
        using var listed = await ListedStash.Open();
        var cat = await listed.Stash.ImportFixture("cat", "photo.jpg");
        await listed.Listing.ShowScope(Scope.All);

        var oldRoot = listed.Stash.Folder.Root;
        var movedTo = Chosen(listed.Stash, "moved");
        listed.Dialogs.PickFolderAnswer = () => Task.FromResult<string?>(movedTo);

        using (new FileStream(cat.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.IsFalse((await listed.Moving.MoveTo(null!).WaitAsync(TimeSpan.FromSeconds(20))).Succeeded);
        }

        // An outward junction from oldRoot to an ordinary external directory must NOT falsely block saves there.
        var externalDownloads = Directory.CreateDirectory(listed.Stash.Outside("downloads")).FullName;
        using var outward = await Junction(Path.Combine(oldRoot, "downloads-link"), externalDownloads);

        var liveCat = (await listed.Listing.Store!.All()).Value!.Single(item => item.Id == cat.Id);
        var destination = Path.Combine(externalDownloads, "cat-copy.jpg");
        listed.Dialogs.SaveAnswer = () => Task.FromResult<string?>(destination);
        var saved = await listed.ItemMenu.SaveACopy(null!, liveCat, _ => { });

        Assert.IsTrue(saved.Succeeded, saved.Failure?.Sentence);
        CollectionAssert.AreEqual(File.ReadAllBytes(liveCat.FilePath), File.ReadAllBytes(destination));
    }
}
