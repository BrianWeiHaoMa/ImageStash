using System.IO.Compression;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;
using static ImageStash.Tests.Support.MovingStash;

namespace ImageStash.Tests.Window;

public sealed partial class TransferringTests
{
    [TestMethod]
    public async Task SwappingArchiveBeforeConfirmOrDuringWithdrawWithIdenticalCountLengthAndTimestampRestoresListingAndRefreshesOffer()
    {
        using var listed = await ListedStash.Open();
        await listed.Stash.ImportFixture("existing", "still.png");
        await listed.Listing.Refresh();

        var archiveA = await ExportedStash.Of(listed.Stash.Outside("a.zip"), s => s with { Theme = Theme.Light }, "item-one");
        var archiveB = await ExportedStash.Of(listed.Stash.Outside("b.zip"), s => s with { Theme = Theme.Dark }, "item-one");
        var offeredPath = listed.Stash.Outside("offer.zip");
        var paddedA = listed.Stash.Outside("padded-a.zip");
        var altPath = listed.Stash.Outside("alt.zip");
        PadToEqualLength(archiveA, paddedA, archiveB, altPath);
        File.Copy(paddedA, offeredPath, overwrite: true);
        var mtime = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(offeredPath, mtime);
        File.SetLastWriteTimeUtc(paddedA, mtime);
        File.SetLastWriteTimeUtc(altPath, mtime);

        var fpA = StashImport.Inspect(offeredPath, TestStash.ShortRetry).Value!.Fingerprint;
        var fpB = StashImport.Inspect(altPath, TestStash.ShortRetry).Value!.Fingerprint;
        Assert.AreNotEqual(fpA, fpB);

        listed.Dialogs.OpenFileAnswer = () => Task.FromResult<string?>(offeredPath);
        var page = listed.Page();
        Assert.IsTrue((await page.Import(null!)).Succeeded);
        Assert.AreEqual(fpA, listed.Transferring.Offer!.Fingerprint);

        // 1. Swap before confirmation with identical count, length, and timestamp.
        File.Copy(altPath, offeredPath, overwrite: true);
        File.SetLastWriteTimeUtc(offeredPath, mtime);
        var firstConfirm = await page.ConfirmImport();
        Assert.IsTrue(firstConfirm.Succeeded, firstConfirm.Failure?.Sentence);
        Assert.IsNotNull(listed.Transferring.Offer, "valid changed archive refreshes Offer");
        Assert.AreEqual(fpB, listed.Transferring.Offer!.Fingerprint);
        Assert.IsEmpty(listed.Stash.RecycleBin.Asked);
        Assert.HasCount(1, listed.Listing.Items);

        // 2. Swap during Withdraw (after Recounted) back to archiveA with identical count, length, and timestamp.
        var swappedInWithdraw = false;
        listed.Listing.LetGoWhenWithdrawn(() =>
        {
            if (!swappedInWithdraw)
            {
                swappedInWithdraw = true;
                File.Copy(paddedA, offeredPath, overwrite: true);
                File.SetLastWriteTimeUtc(offeredPath, mtime);
            }

            return Task.CompletedTask;
        });

        var secondConfirm = await page.ConfirmImport();
        Assert.IsTrue(secondConfirm.Succeeded, secondConfirm.Failure?.Sentence);
        Assert.IsTrue(swappedInWithdraw);
        Assert.IsNotNull(listed.Transferring.Offer, "swap during Withdraw restores listing and refreshes Offer");
        Assert.AreEqual(fpA, listed.Transferring.Offer!.Fingerprint);
        Assert.HasCount(1, listed.Listing.Items, "listing is restored after turning away");
        Assert.IsEmpty(listed.Stash.RecycleBin.Asked);
        Assert.IsNull(page.WarningOf(SettingsPage.ImportTitle));
    }

    [TestMethod]
    public async Task ChangingCurrentStashCountDuringWithdrawRestoresListingAndRefreshesOffer()
    {
        using var listed = await ListedStash.Open();
        await listed.Stash.ImportFixture("existing", "still.png");
        await listed.Listing.Refresh();
        var archive = await ExportedStash.Of(listed.Stash.Outside("one.zip"), s => s, "imported");

        listed.Dialogs.OpenFileAnswer = () => Task.FromResult<string?>(archive);
        var page = listed.Page();
        Assert.IsTrue((await page.Import(null!)).Succeeded);
        Assert.AreEqual(1, listed.Transferring.Offer!.CurrentItems);

        var addedInWithdraw = false;
        listed.Listing.LetGoWhenWithdrawn(async () =>
        {
            if (!addedInWithdraw)
            {
                addedInWithdraw = true;
                await listed.Stash.ImportFixture("late", "photo.jpg");
            }
        });

        var confirmed = await page.ConfirmImport();
        Assert.IsTrue(confirmed.Succeeded, confirmed.Failure?.Sentence);
        Assert.IsTrue(addedInWithdraw);
        Assert.IsNotNull(listed.Transferring.Offer);
        Assert.AreEqual(2, listed.Transferring.Offer!.CurrentItems, "Offer refreshes with updated current stash count");
        Assert.HasCount(2, listed.Listing.Items, "listing is restored with both items");
        Assert.IsEmpty(listed.Stash.RecycleBin.Asked);
    }

    [TestMethod]
    public async Task SwappingInvalidArchiveDuringWithdrawRefusesByNameBeforeMoveCleanupOrImportPending()
    {
        using var listed = await ListedStash.Open();
        await listed.Stash.ImportFixture("existing", "still.png");
        await listed.Listing.Refresh();

        // Set up a leftover PreviousStashFolderPendingRemoval with a file so we can prove Move cleanup does not run.
        var fakeOld = Chosen(listed.Stash, "old-pending");
        File.Copy(listed.Stash.Folder.StoreFile, Path.Combine(fakeOld, StashFolder.StoreFileName));
        var sentinel = Path.Combine(fakeOld, "keep.png");
        File.WriteAllBytes(sentinel, [1, 2, 3]);
        Assert.IsTrue((await listed.Settings.ChangeNow(s => s with { PreviousStashFolderPendingRemoval = fakeOld })).Succeeded);

        var archive = await ExportedStash.Of(listed.Stash.Outside("valid.zip"), s => s, "imported");
        listed.Dialogs.OpenFileAnswer = () => Task.FromResult<string?>(archive);
        var page = listed.Page();
        Assert.IsTrue((await page.Import(null!)).Succeeded);

        listed.Listing.LetGoWhenWithdrawn(() =>
        {
            File.WriteAllText(archive, "not a zip archive");
            return Task.CompletedTask;
        });

        var confirmed = await page.ConfirmImport();
        Assert.AreEqual(Failure.Refusal(StashImport.Action, "valid.zip", TransferReasons.NotAnExport), confirmed.Failure);
        Assert.IsNull(listed.Transferring.Offer);
        Assert.HasCount(1, listed.Listing.Items, "listing is restored");
        Assert.IsTrue(File.Exists(sentinel), "Move cleanup did not run on an invalid swapped archive");
        Assert.AreEqual(fakeOld, listed.Settings.Current.PreviousStashFolderPendingRemoval);
        Assert.IsNull(listed.Settings.Current.ImportPending);
        Assert.IsEmpty(listed.Stash.RecycleBin.Asked);
    }

    private static void PadToEqualLength(string srcA, string dstA, string srcB, string dstB)
    {
        File.Copy(srcA, dstA, overwrite: true);
        File.Copy(srcB, dstB, overwrite: true);
        var lenA = new FileInfo(dstA).Length;
        var lenB = new FileInfo(dstB).Length;
        if (lenA == lenB)
        {
            return;
        }

        var (shorter, diff) = lenA < lenB ? (dstA, (int)(lenB - lenA)) : (dstB, (int)(lenA - lenB));
        using var stream = new FileStream(shorter, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Update);
        zip.Comment = new string('p', diff);
    }
}
