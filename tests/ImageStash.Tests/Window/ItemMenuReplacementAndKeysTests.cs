using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// Item menus and the + menu across stash withdrawal/replacement (G17, G36) and held-key tracking (G8, G10, G19, N3):
/// withdrawing the stash closes any open <see cref="ItemMenu"/>, stale menu and <see cref="ItemMenuTagLists"/>
/// callbacks issued before replacement never mutate an unrelated imported item that reused ID 1, and Preview ⋯ and +
/// menus track held keys through <see cref="MenuKeys.TrackWindowKeys"/> so a held Enter never repeats into a handoff.
/// </summary>
[TestClass]
public sealed class ItemMenuReplacementAndKeysTests
{
    [TestMethod]
    public async Task StashWithdrawalClosesItemMenuAndStaleMenuCallbacksIgnoreReusedIdsAfterReplacement()
    {
        using var listed = await ListedStash.Open();
        using var replacement = new TestStash();
        await replacement.Open();
        var oldItem = await listed.Stash.ImportFixture("old cat", "still.png");
        await listed.Organising.AddTag([oldItem], "cat");
        await listed.Listing.ShowScope(Scope.All);
        listed.Listing.Focus(oldItem.Id);

        var importedItem = await replacement.ImportFixture("new unrelated dog", "transparent.png");
        Assert.AreEqual(oldItem.Id, importedItem.Id, "freshly imported stash reuses numeric item ID 1");

        var previewed = 0;
        var renamed = 0;
        var edited = 0;
        var tagged = 0;
        ContextMenu? openedMenu = null;
        ItemMenuTagLists? staleLists = null;

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var anchor = new Border();
            listed.ItemMenu.Show(anchor, new Rect(0, 0, 1, 1), null!, null, new PasteHide(() => false, null), _ => { },
                _ => tagged++,
                _ => previewed++,
                _ => renamed++,
                _ => edited++);
            openedMenu = listed.ItemMenu.OpenMenu;
            Assert.IsNotNull(openedMenu, "ItemMenu.Show records the open menu");
            staleLists = new ItemMenuTagLists(listed.Listing, listed.Notices, listed.Organising, [oldItem], trackSubmenus: true);

            await listed.Listing.Withdraw();
            Assert.IsNull(listed.ItemMenu.OpenMenu, "withdrawing the stash closes and clears the open ItemMenu (G36)");

            listed.Listing.StashReplaced();
            await listed.Listing.StashOpened(replacement.Store!);
            await listed.Listing.ShowScope(Scope.All);

            Assert.IsFalse(await staleLists.Read(), "stale ItemMenuTagLists.Read must not read the replacement stash");
            var tagOutcome = await staleLists.Click(ItemMenuAction.AddTag, "cat");
            Assert.IsTrue(tagOutcome.Succeeded);

            foreach (var entry in openedMenu.Items.OfType<MenuItem>())
            {
                if (entry.Header?.ToString() is "Preview" or "Rename" or "Edit" or "Add tags…" or "Add to Favorites" or "Delete")
                {
                    entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                }
            }
        }));

        var current = (await replacement.All()).Single(item => item.Id == importedItem.Id);
        Assert.AreEqual("new unrelated dog", current.Name);
        Assert.IsFalse(current.Favorite, "stale Favorite click must not mutate the replacement item");
        Assert.IsEmpty(current.Tags, "stale tag click must not tag the replacement item");
        Assert.AreEqual(0, previewed);
        Assert.AreEqual(0, renamed);
        Assert.AreEqual(0, edited);
        Assert.AreEqual(0, tagged);
    }

    [TestMethod]
    public async Task PreviewMoreMenuTracksHeldEnterSoRepeatNeverTriggersWindowHandoff()
    {
        using var listed = await ListedStash.Open();
        var item = await listed.Stash.ImportFixture("cat", "still.png");
        var held = new PressOnce();
        var chosen = new List<ItemMenuAction>();

        ControlThread.Run(() =>
        {
            var menu = ItemMenu.BuildBelow(ItemMenu.PreviewEntries(item), chosen.Add, held);
            var firstDown = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, KeyModifiers = KeyModifiers.None };
            menu.RaiseEvent(firstDown);
            Assert.IsFalse(firstDown.Handled, "first Enter reaches the menu item");
            Assert.IsFalse(held.Pressed(Key.Enter), "Enter is now tracked as held so StashWindow will not paste on repeat (N3)");

            var repeatDown = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, KeyModifiers = KeyModifiers.None };
            menu.RaiseEvent(repeatDown);
            Assert.IsTrue(repeatDown.Handled, "held repeat Enter inside the menu is suppressed");

            menu.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Enter, KeyModifiers = KeyModifiers.None });
            Assert.IsTrue(held.Pressed(Key.Enter), "releasing Enter clears held state cleanly for the next fresh press");
        });
    }

    [TestMethod]
    public async Task AddMenuTracksHeldEnterSoRepeatNeverTriggersWindowHandoff()
    {
        using var listed = await ListedStash.Open();
        var held = new PressOnce();

        ControlThread.Run(() =>
        {
            var button = AddMenu.Button(listed.Settings, _ => false, listed.Paste, () => { }, () => { }, () => { }, held);
            var flyout = (AddMenu.TrackedMenuFlyout)button.Flyout!;
            var presenter = flyout.CreateTrackedPresenter();

            var firstDown = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, KeyModifiers = KeyModifiers.None };
            presenter.RaiseEvent(firstDown);
            Assert.IsFalse(firstDown.Handled, "first Enter reaches the + menu item");
            Assert.IsFalse(held.Pressed(Key.Enter), "Enter is tracked as held so StashWindow will not paste on repeat (N3)");

            var repeatDown = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, KeyModifiers = KeyModifiers.None };
            presenter.RaiseEvent(repeatDown);
            Assert.IsTrue(repeatDown.Handled, "held repeat Enter inside the + menu is suppressed");

            presenter.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Enter, KeyModifiers = KeyModifiers.None });
            Assert.IsTrue(held.Pressed(Key.Enter), "releasing Enter clears held state cleanly for the next fresh press");
        });
    }

    [TestMethod]
    public async Task PreviewMoreMenuClosesAndIgnoresStaleDeleteWhenPreviewMovesToAnotherItem()
    {
        using var listed = await ListedStash.Open();
        var a = await listed.Stash.ImportFixture("first", "still.png");
        var b = await listed.Stash.ImportFixture("second", "transparent.png");
        await listed.Listing.ShowScope(Scope.All);

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var host = new PreviewRunHost(listed);
            host.Preview.Open(a);
            var more = host.Preview.GetLogicalDescendants().OfType<Button>()
                .Single(button => Avalonia.Automation.AutomationProperties.GetName(button) == "More options");
            more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var menu = host.Preview.MoreMenu;
            Assert.IsNotNull(menu, "Preview More options records its open menu");

            // Preview steps to B before the user clicks Delete on the stale menu opened for A.
            host.Preview.Open(b);
            Assert.IsNull(host.Preview.MoreMenu, "moving preview to another item closes the old More options menu");

            var deleteEntry = menu.Items.OfType<MenuItem>().Single(entry => Equals(entry.Header, "Delete"));
            deleteEntry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Task.Delay(50);

            var all = await listed.Stash.All();
            Assert.HasCount(2, all, "clicking Delete on a stale Preview menu must not delete the item the preview moved to (G19)");
            Assert.IsTrue(all.Any(item => item.Id == b.Id));
        }));
    }
}
