using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;
using static ImageStash.Tests.Support.ControlThread;

namespace ImageStash.Tests.Window;

/// <summary>
/// The Untagged entry at the head of the chip row's list of every tag (G4, G5, G17): set apart by a separator, first
/// whatever its count, distinct from a real tag named "untagged", and held in place while open through clicks, tag
/// changes, zero count and stale reads.
/// </summary>
[TestClass]
public sealed class TagPickerUntaggedTests
{
    [TestMethod]
    public async Task UntaggedEntryIsFirstSetApartBySeparatorWithoutHashAndDistinctFromARealTagNamedUntagged()
    {
        using var listed = await ListedStash.Open();
        var popularItems = new List<StashItem>();
        for (var i = 0; i < 4; i++)
        {
            popularItems.Add(await listed.Stash.Import($"popular {i}"));
        }

        var realTagItems = new[] { await listed.Stash.Import("real 1"), await listed.Stash.Import("real 2") };
        await listed.Stash.Import("bare");
        await listed.Organising.AddTag(popularItems, "popular");
        await listed.Organising.AddTag(realTagItems, "untagged");
        await listed.Listing.ShowScope(Scope.All);

        ControlThread.Run(() =>
        {
            var row = new ChipRow(listed.Listing, listed.Organising, () => null);
            Click(TagMenuControls.EveryTag(row));
            Assert.IsTrue(row.Picker.IsOpen);

            Assert.AreEqual(new TagPickerHeader("Untagged · 1", Marked: false), row.Picker.Header,
                "N=1 is smaller than every tag's count, yet Untagged is first with no # (G4)");
            var headerButton = row.Picker.HeaderButton!;
            Assert.AreEqual("Untagged · 1", AutomationProperties.GetName(headerButton));
            Assert.IsNull(headerButton.ContextMenu, "Untagged entry has no tag menu (G5, G17)");

            var dock = ((Border)row.Picker.Child!).Child as DockPanel;
            Assert.IsNotNull(dock, "the card holds the pinned Untagged header above the scrolling tag list");
            Assert.AreSame(headerButton, dock.Children[0]);
            var separator = dock.Children[1] as Border;
            Assert.IsNotNull(separator, "set apart from the tags by a separator (G4)");
            Assert.IsTrue(separator.IsVisible);
            Assert.IsInstanceOfType<ScrollViewer>(dock.Children[2]);

            CollectionAssert.AreEqual(
                new[] { new TagPickerEntry("popular", 4, false), new TagPickerEntry("untagged", 2, false) },
                row.Picker.Entries.ToArray(),
                "the real tag 'untagged' has its own entry with its own count (G4)");
            var realRow = TagMenuControls.PickerRow(row.Picker, "untagged");
            Assert.IsNotNull(realRow.ContextMenu, "the real tag 'untagged' keeps its tag menu (G17)");
            Assert.IsTrue(TagMenuControls.RequestMenu(realRow).Handled);
        });
    }

    [TestMethod]
    public async Task OpenListKeepsUntaggedEntryAndTagOrderInPlaceThroughClicksTaggingZeroCountAndFailedRead()
    {
        using var listed = await ListedStash.Open();
        var a = await listed.Stash.Import("a");
        var b = await listed.Stash.Import("b");
        var bare1 = await listed.Stash.Import("bare 1");
        var bare2 = await listed.Stash.Import("bare 2");
        await listed.Organising.AddTag([a], "alpha");
        await listed.Organising.AddTag([b], "beta");
        await listed.Listing.ShowScope(Scope.All);

        ControlThread.Run(() => FinishOnDispatcher(async () =>
        {
            var row = new ChipRow(listed.Listing, listed.Organising, () => null);
            Click(TagMenuControls.EveryTag(row));
            Assert.IsTrue(row.Picker.IsOpen);

            var headerButton = row.Picker.HeaderButton!;
            Assert.AreEqual(new TagPickerHeader("Untagged · 2", Marked: false), row.Picker.Header);
            CollectionAssert.AreEqual(new[] { "alpha", "beta" }, row.Picker.Entries.Select(entry => entry.Tag).ToArray());

            Click(headerButton);
            await listed.Listing.Settle();
            Assert.IsTrue(row.Picker.IsOpen, "clicking Untagged keeps the list open");
            Assert.AreSame(headerButton, row.Picker.HeaderButton, "the entry keeps its place and button");
            Assert.AreEqual(new TagPickerHeader("Untagged · 2", Marked: true), row.Picker.Header);
            CollectionAssert.AreEqual(new[] { "alpha", "beta" }, row.Picker.Entries.Select(entry => entry.Tag).ToArray());

            // Tagging a picture lowers N in place and keeps the tag order held even though beta now outnumbers alpha.
            Assert.IsTrue((await listed.Organising.AddTag([bare1], "beta")).Succeeded);
            Assert.AreEqual(new TagPickerHeader("Untagged · 1", Marked: true), row.Picker.Header);
            Assert.AreEqual("Untagged · 1", AutomationProperties.GetName(headerButton));
            CollectionAssert.AreEqual(new[] { ("alpha", 1), ("beta", 2) },
                row.Picker.Entries.Select(entry => (entry.Tag, entry.Count)).ToArray());

            // Tagging the last untagged picture brings N to 0: entry stays and stays clickable.
            Assert.IsTrue((await listed.Organising.AddTag([bare2], "beta")).Succeeded);
            Assert.AreEqual(new TagPickerHeader("Untagged · 0", Marked: true), row.Picker.Header);
            Assert.IsTrue(headerButton.IsEnabled);

            // A failed read while Untagged is on keeps the entry in place so it can still turn Untagged off.
            Assert.IsTrue((await listed.Stash.Store!.RemoveTag([bare2], "beta")).Single().Succeeded);
            using (listed.Stash.HoldStore())
            {
                await listed.Listing.Refresh();
                Assert.IsTrue(row.Picker.IsOpen, "while Untagged is on, a failed read keeps the entry reachable");
                Assert.AreEqual(new TagPickerHeader("Untagged · 0", Marked: true), row.Picker.Header);
                Assert.IsTrue(headerButton.IsEnabled);

                Click(headerButton);
                Assert.IsFalse(listed.Listing.UntaggedOnly, "even with N stale, clicking turns Untagged off");
            }

            await listed.Listing.Refresh();
            Assert.AreEqual(1, listed.Listing.UntaggedCount);
        }));
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
}
