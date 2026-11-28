using ImageStash.Seams;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// Which arrivals Recent lists while unused (G4, F9): a picture pasted into the window, a drop or paste of at most
/// three files and no folder, and every capture or Stash clipboard image; never a larger drop or paste, a folder drop
/// or paste, or Import files…, all decided by <see cref="RecentArrival.ListedUntilUsed"/> on what the act brings before
/// any file is judged.
/// </summary>
[TestClass]
public sealed class ImportRecentArrivalTests
{
    [TestMethod]
    public async Task SmallDropAndSmallFilePasteEnterRecentUnusedWhileBulkFolderAndImportFilesDoNot()
    {
        using var listed = await ListedStash.Open(SetClock.Ahead);
        // Drop of 3 files -> all 3 in Recent unused.
        var drop3 = await listed.Import.Drop(ListedStash.Contents([
            listed.Stash.Source("d1.png", MediaFixtures.DistinctPng(1)),
            listed.Stash.Source("d2.png", MediaFixtures.DistinctPng(2)),
            listed.Stash.Source("d3.png", MediaFixtures.DistinctPng(3)),
        ]));
        Assert.IsTrue(drop3.All(f => f.Result == ImportResultKind.Added));

        // Drop of 4 files -> none in Recent unused.
        var drop4 = await listed.Import.Drop(ListedStash.Contents([
            listed.Stash.Source("b1.png", MediaFixtures.DistinctPng(4)),
            listed.Stash.Source("b2.png", MediaFixtures.DistinctPng(5)),
            listed.Stash.Source("b3.png", MediaFixtures.DistinctPng(6)),
            listed.Stash.Source("b4.png", MediaFixtures.DistinctPng(7)),
        ]));
        Assert.IsTrue(drop4.All(f => f.Result == ImportResultKind.Added));

        // Drop of a folder holding 2 files -> none in Recent unused.
        var folderOnly = listed.Stash.Outside("folder-two");
        Directory.CreateDirectory(folderOnly);
        File.WriteAllBytes(Path.Combine(folderOnly, "f1.png"), MediaFixtures.DistinctPng(8));
        File.WriteAllBytes(Path.Combine(folderOnly, "f2.png"), MediaFixtures.DistinctPng(9));
        var dropFolder = await listed.Import.Drop(new([new DroppedItem("folder-two", folderOnly, null, IsFolder: true)], false, false, []));
        Assert.HasCount(2, dropFolder);

        // Drop of a folder beside 1 file -> none in Recent unused.
        var folderBeside = listed.Stash.Outside("folder-one");
        Directory.CreateDirectory(folderBeside);
        File.WriteAllBytes(Path.Combine(folderBeside, "fb1.png"), MediaFixtures.DistinctPng(10));
        var singleBeside = listed.Stash.Source("beside.png", MediaFixtures.DistinctPng(11));
        var dropMixed = await listed.Import.Drop(new([
            new DroppedItem("folder-one", folderBeside, null, IsFolder: true),
            ListedStash.File(singleBeside),
        ], false, false, []));
        Assert.HasCount(2, dropMixed);

        // Import files… of 1 file -> none in Recent unused.
        var pickedFile = listed.Stash.Source("picked.png", MediaFixtures.DistinctPng(12));
        var picked = await listed.Import.Pick(_ => Task.FromResult<IReadOnlyList<string>?>([pickedFile]), _ => { });
        Assert.HasCount(1, picked);

        // Paste of 2 files -> both in Recent unused.
        listed.Clipboard.Reading = Outcome<ClipboardReading>.Of(new ClipboardReading([
            ListedStash.File(listed.Stash.Source("p1.png", MediaFixtures.DistinctPng(13))),
            ListedStash.File(listed.Stash.Source("p2.png", MediaFixtures.DistinctPng(14))),
        ], null, null, false));
        await listed.Paste.Paste();

        // Paste of 4 files -> none in Recent unused.
        listed.Clipboard.Reading = Outcome<ClipboardReading>.Of(new ClipboardReading([
            ListedStash.File(listed.Stash.Source("p4_1.png", MediaFixtures.DistinctPng(15))),
            ListedStash.File(listed.Stash.Source("p4_2.png", MediaFixtures.DistinctPng(16))),
            ListedStash.File(listed.Stash.Source("p4_3.png", MediaFixtures.DistinctPng(17))),
            ListedStash.File(listed.Stash.Source("p4_4.png", MediaFixtures.DistinctPng(18))),
        ], null, null, false));
        await listed.Paste.Paste();

        // Paste of a copied folder -> none in Recent unused.
        var pastedFolder = listed.Stash.Outside("pasted-folder");
        Directory.CreateDirectory(pastedFolder);
        File.WriteAllBytes(Path.Combine(pastedFolder, "pf1.png"), MediaFixtures.DistinctPng(19));
        listed.Clipboard.Reading = Outcome<ClipboardReading>.Of(new ClipboardReading([
            new DroppedItem("pasted-folder", pastedFolder, null, IsFolder: true),
        ], null, null, false));
        await listed.Paste.Paste();

        await listed.Listing.ShowScope(Scope.Recent);
        var recentNames = listed.Listing.Items.Select(item => item.Name).ToList();
        CollectionAssert.AreEquivalent(new[] { "d1", "d2", "d3", "p1", "p2" }, recentNames,
            "only the drop of 3 and the paste of 2 are listed in Recent unused");

        await listed.Listing.ShowScope(Scope.Hot);
        Assert.IsEmpty(listed.Listing.Items, "an arrival is no use, so Hot is untouched (G10)");
    }

    [TestMethod]
    public async Task RecentEligibilityIsCountedOnWhatTheActBringsNotOnWhatWasAdded()
    {
        using var listed = await ListedStash.Open(SetClock.Ahead);
        // Drop of 3 of which 1 is a video -> the 2 added pictures ARE in Recent unused.
        await listed.Import.Drop(ListedStash.Contents([
            listed.Stash.Source("small1.png", MediaFixtures.DistinctPng(21)),
            listed.Stash.Source("small2.png", MediaFixtures.DistinctPng(22)),
            listed.Stash.Source("clip1.mp4", TestStash.Bytes(1)),
        ]));

        // Drop of 4 of which 2 are videos -> NONE of the 2 added pictures is in Recent unused.
        await listed.Import.Drop(ListedStash.Contents([
            listed.Stash.Source("big1.png", MediaFixtures.DistinctPng(23)),
            listed.Stash.Source("big2.png", MediaFixtures.DistinctPng(24)),
            listed.Stash.Source("clip2.mp4", TestStash.Bytes(2)),
            listed.Stash.Source("clip3.mp4", TestStash.Bytes(3)),
        ]));

        await listed.Listing.ShowScope(Scope.Recent);
        CollectionAssert.AreEquivalent(new[] { "small1", "small2" }, listed.Listing.Items.Select(item => item.Name).ToList());
    }

    [TestMethod]
    public async Task ReDroppingAnAlreadyImportedUnusedFileAloneDoesNotPutItInRecent()
    {
        using var listed = await ListedStash.Open(SetClock.Ahead);
        var file = listed.Stash.Source("already.png", MediaFixtures.DistinctPng(30));
        await listed.Import.Pick(_ => Task.FromResult<IReadOnlyList<string>?>([file]), _ => { });
        await listed.Listing.ShowScope(Scope.Recent);
        Assert.IsEmpty(listed.Listing.Items, "Import files… does not list in Recent");

        var redrop = await listed.Import.Drop(ListedStash.Contents([file]));
        Assert.AreEqual(ImportResultKind.AlreadyInStash, redrop.Single().Result);

        await listed.Listing.ShowScope(Scope.Recent);
        Assert.IsEmpty(listed.Listing.Items, "re-dropping an existing unused item does not mark it into Recent");
    }

    [TestMethod]
    public async Task SmallArrivalsTakeLitChipTagsAndNoneUnderUntagged()
    {
        using var listed = await ListedStash.Open(SetClock.Ahead);
        var tagged = await listed.Stash.ImportFixture("tagged", "still.png");
        listed.Stash.Tag(tagged.Id, "reaction");
        await listed.Listing.ShowScope(Scope.All);
        await listed.Listing.ChooseTag("reaction");

        var dropped = await listed.Import.Drop(ListedStash.Contents([listed.Stash.Source("lit.png", MediaFixtures.DistinctPng(40))]));
        CollectionAssert.AreEqual(new[] { "reaction" }, dropped.Single().Item!.Tags.ToList(), "lit chip tag applied (G11)");

        await listed.Listing.SetUntaggedOnly(true);
        listed.Clipboard.Reading = Outcome<ClipboardReading>.Of(new ClipboardReading([], MediaFixtures.Bytes("transparent.png"), null, false));
        await listed.Paste.Paste();
        var pasted = (await listed.Stash.All()).Single(item => item.Name.StartsWith("Pasted ", StringComparison.Ordinal));
        Assert.IsEmpty(pasted.Tags, "no tag given under Untagged (G5, G11)");
    }

    [TestMethod]
    public void EveryArrivalPathTakesTheRecentMarkFromOneDefinition()
    {
        var callers = ProductCalls.Methods()
            .Where(method => ProductCalls.CalledMethods(method).Any(called => called.DeclaringType == typeof(RecentArrival) && called.Name == nameof(RecentArrival.ListedUntilUsed)))
            .Select(method => ProductCalls.Outermost(method.DeclaringType!).FullName)
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();

        CollectionAssert.AreEqual(new[] { "ImageStash.Window.Import", "ImageStash.Window.PictureImport" }, callers);
    }
}
