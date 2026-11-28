using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// The stage's assembled run for Untagged and the tagging chore, driven through the window's own entry points over
/// <see cref="ListedStash"/> and <see cref="PreviewRunHost"/>: Every tag opening on "Untagged · 3" before "reaction",
/// filtering to the three with a lit "Untagged" chip and disabled tag chips, opening the preview on the first, Tab
/// taking the suggestion without tagging yet, PageDown committing and stepping through the run while keeping focus in
/// the tag box, PageDown at the end changing nothing, Esc leaving the field and the preview to show two still untagged
/// and "Untagged · 2" with no "rea" tag, closing the list, and Esc on the empty search turning Untagged off and
/// restoring the scope's five pictures.
/// </summary>
[TestClass]
public sealed class TaggingUntaggedRunTests
{
    [TestMethod]
    public async Task UntaggedFilterTabSuggestionPageDownSteppingAndEscapeClearHoldTogetherEndToEnd()
    {
        using var listed = await ListedStash.Open();
        var tagged1 = await listed.Stash.ImportFixture("tagged one", "still.png");
        var tagged2 = await listed.Stash.ImportFixture("tagged two", "transparent.png");
        var untagged1 = await listed.Stash.ImportFixture("untagged one", "photo.jpg");
        var untagged2 = await listed.Stash.ImportFixture("untagged two", "animated.gif");
        var untagged3 = await listed.Stash.ImportFixture("untagged three", "long.gif");
        Assert.IsTrue((await listed.Organising.AddTag([tagged1, tagged2], "reaction")).Succeeded);
        await listed.Summon();
        await listed.Listing.ShowScope(Scope.All);
        Assert.HasCount(5, listed.Listing.Items);

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var host = new PreviewRunHost(listed);
            try
            {
                var row = host.ChipRow;
                Layout(row);

                // 1. Open Every tag: "Untagged · 3" stands first before "reaction".
                var everyTag = EveryTagButton(row);
                Assert.IsTrue(everyTag.IsVisible, "Every tag is reachable when untagged and tagged items coexist");
                Click(everyTag);
                await WaitUntil(() => row.Picker.IsOpen);
                var header = UntaggedHeaderButton(row.Picker);
                Assert.AreEqual("Untagged · 3", AutomationProperties.GetName(header));
                CollectionAssert.AreEqual(new[] { "reaction" }, row.Picker.Entries.Select(e => e.Tag).ToList());

                // 2. Click "Untagged · 3": lists the 3 untagged pictures, stands lit "Untagged" chip at head, no tag chip able to filter.
                Click(header);
                await listed.Listing.Settle();
                var untaggedListed = listed.Listing.Items;
                Assert.HasCount(3, untaggedListed);
                CollectionAssert.AreEquivalent(new[] { untagged1.Id, untagged2.Id, untagged3.Id }, untaggedListed.Select(i => i.Id).ToList());
                var chipButtons = TagChipButtons(row);
                Assert.AreEqual("Untagged", AutomationProperties.GetName(chipButtons[0]), "lit Untagged chip at head of tag chips");
                Assert.IsTrue(chipButtons[0].Classes.Contains("accent"), "Untagged chip is lit");
                Assert.IsFalse(listed.Listing.CanFilterTag("reaction", listed.Listing.ShowingSearch, lit: false), "no tag chip can filter while Untagged is on");
                row.Picker.Close();

                // 3. Open preview on the first untagged picture, focus tag box, type "rea" and press Tab.
                await host.OpenPreview(untaggedListed[0]);
                await host.Press(Key.T, KeyModifiers.Control);
                Assert.AreEqual(KeyPlace.PreviewTags, host.Place);

                host.TagBox.Text = "rea";
                CollectionAssert.AreEqual(new[] { "reaction" }, host.Preview.TagField.Suggestions.ToList());
                await host.Press(Key.Tab);
                Assert.AreEqual("reaction ", host.TagBox.Text, "Tab takes the suggestion with a trailing space");
                Assert.IsEmpty((await listed.Stash.All()).Single(i => i.Id == untaggedListed[0].Id).Tags, "no tag committed until Enter or PageDown");

                // 4. PageDown commits "reaction" to the first, shows the second, leaves the tag box in focus.
                Assert.AreEqual(KeyAction.StepOn, await host.Press(Key.PageDown));
                CollectionAssert.AreEqual(new[] { "reaction" }, (await listed.Stash.All()).Single(i => i.Id == untaggedListed[0].Id).Tags.ToList());
                Assert.AreEqual(untaggedListed[1].Id, host.Preview.Item?.Id, "shows the picture that stood second");
                Assert.AreEqual(PreviewField.Tags, host.LastRestoredField);
                Assert.AreEqual(KeyPlace.PreviewTags, host.Place);

                // 5. PageDown again with nothing typed shows the last; once more at the end changes nothing.
                Assert.AreEqual("", host.TagBox.Text);
                Assert.AreEqual(KeyAction.StepOn, await host.Press(Key.PageDown));
                Assert.AreEqual(untaggedListed[2].Id, host.Preview.Item?.Id, "shows the last untagged picture");
                Assert.AreEqual(KeyPlace.PreviewTags, host.Place);

                Assert.AreEqual(KeyAction.StepOn, await host.Press(Key.PageDown));
                Assert.AreEqual(untaggedListed[2].Id, host.Preview.Item?.Id, "PageDown at the end changes nothing");
                Assert.AreEqual(KeyPlace.PreviewTags, host.Place);

                // 6. Esc out of the tag field, then Esc out of the preview.
                await host.Press(Key.Escape);
                Assert.AreEqual(KeyPlace.Preview, host.Place, "first Esc leaves the tag field");
                Assert.IsTrue(host.Preview.IsOpen);

                await host.Press(Key.Escape);
                Assert.IsFalse(host.Preview.IsOpen, "second Esc closes the preview");
                Assert.AreEqual(KeyPlace.Grid, host.Place);

                // Grid lists the 2 still untagged; no tag "rea" exists; Every tag reads "Untagged · 2".
                Assert.HasCount(2, listed.Listing.Items);
                CollectionAssert.AreEquivalent(new[] { untaggedListed[1].Id, untaggedListed[2].Id }, listed.Listing.Items.Select(i => i.Id).ToList());
                Assert.IsFalse(listed.Listing.Tags.Any(t => t.Tag.Equals("rea", StringComparison.OrdinalIgnoreCase)), "no junk prefix tag rea exists");

                Layout(row);
                Click(EveryTagButton(row));
                await WaitUntil(() => row.Picker.IsOpen);
                Assert.AreEqual("Untagged · 2", AutomationProperties.GetName(UntaggedHeaderButton(row.Picker)));

                // 7. Close the list by Esc, then Esc on empty search turns Untagged off and restores all 5 pictures of All.
                await host.Press(Key.Escape);
                Assert.IsFalse(row.Picker.IsOpen, "Esc closes Every tag first");
                Assert.IsTrue(listed.Listing.UntaggedOnly, "Untagged stays on until next Esc");

                await host.Press(Key.Escape);
                Assert.IsFalse(listed.Listing.UntaggedOnly, "Esc on empty search turns Untagged off");
                Assert.AreEqual(Scope.All, listed.Listing.Scope, "returns to the scope it was in");
                Assert.HasCount(5, listed.Listing.Items, "every picture of All listed again");
                Assert.IsFalse(host.Hid, "window stayed open");
            }
            finally
            {
                await host.LetGo();
            }
        }));
    }

    private static void Layout(ChipRow row)
    {
        var size = new Size(460, 40);
        row.Measure(size);
        row.Arrange(new Rect(size));
    }

    private static Button EveryTagButton(ChipRow row) =>
        row.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Every tag");

    private static Button UntaggedHeaderButton(TagPicker picker) =>
        ((Control)picker.Child!).GetVisualDescendants().OfType<Button>()
            .Single(b => (AutomationProperties.GetName(b) ?? "").StartsWith("Untagged · ", StringComparison.Ordinal));

    private static List<Button> TagChipButtons(ChipRow row) =>
        row.GetVisualDescendants().OfType<Button>()
            .Where(b => b.IsVisible && AutomationProperties.GetName(b) is string name
                && name is not ("Hot" or "Recent" or "Favorites" or "All" or "Every tag"))
            .ToList();

    private static void Click(Button button) =>
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));

    private static async Task WaitUntil(Func<bool> ready)
    {
        for (var i = 0; i < 100 && !ready(); i++)
        {
            await Task.Delay(15);
        }

        Assert.IsTrue(ready(), "condition did not settle in time");
    }
}
