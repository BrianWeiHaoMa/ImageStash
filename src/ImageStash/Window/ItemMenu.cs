using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using ImageStash.Files;
using ImageStash.Media;
using ImageStash.Seams;
using ImageStash.Store;

namespace ImageStash.Window;

/// <summary>What an entry of the item menu does.</summary>
public enum ItemMenuAction
{
    Paste,
    Copy,

    /// <summary>The preview on the one item (G19).</summary>
    Preview,

    /// <summary>The editor on the one item (G20).</summary>
    Edit,

    /// <summary>Every layer of the one edited item removed at once, with a notice and Undo (G26).</summary>
    RevertToOriginal,

    /// <summary>A second item made of the one edited item, then edited (G26).</summary>
    SaveAsNewItem,
    AddToFavorites,
    RemoveFromFavorites,

    /// <summary>The preview on the one item with its name in edit (G17).</summary>
    Rename,

    /// <summary>Add tags…, as <c>Ctrl+T</c>: the tag field over the items (G17).</summary>
    AddTags,

    /// <summary>Without a tag, the Add tag ▸ submenu; with one, that submenu's entry giving the tag.</summary>
    AddTag,

    /// <summary>Without a tag, the Remove tag ▸ submenu; with one, that submenu's entry taking the tag off.</summary>
    RemoveTag,
    SaveACopy,

    /// <summary>The Open-with dialog on a copy of the one item's finished picture (G27).</summary>
    OpenWith,
    Reveal,
    Delete,
}

/// <summary>
/// An entry of the item menu as it shows: its words, its key, its icon, whether a separator comes before it, and on an
/// entry of a tag list, its tag, whether it is marked and the number of items in the stash that carry it.
/// </summary>
public sealed record ItemMenuEntry(ItemMenuAction Action, string Label, KeyGesture? Gesture, string Glyph, bool AfterSeparator = false, string? Tag = null, bool Marked = false, int? Count = null);

/// <summary>
/// The item menu a right-click on a tile opens (G8, G9, G17, G18, G19, G20, G26): the handoff first, which with a paste target is
/// Paste into that app, with Copy after it, and with none is Copy; for one item Preview and Edit; then Add to Favorites, or Remove from Favorites while
/// every item is one; for one item Rename; Add tags…, which opens the tag field as <c>Ctrl+T</c> does; Add tag ▸, while the stash holds a tag, listing every
/// tag in the stash; Remove tag ▸, the tags the
/// items carry, while they carry one (<see cref="TagLists"/>); then, for one item, Save a copy…, Open with… and Reveal
/// in File Explorer; on an edited item, after a separator, Revert to original and Save as new item; last, Delete. An entry shows only once its action works, so the rest of the menu arrives with its
/// actions and nothing is inert. Save a copy…, Open with… and Reveal are this menu's own actions; the favorites and
/// tag entries are the window's one organising entry, Delete its one Delete, Preview and Rename open its preview,
/// Rename with the name in edit, and Edit, Revert to original and Save as new item are its one editing entry's.
/// </summary>
public sealed class ItemMenu
{
    private readonly Listing listing;
    private readonly Notices notices;
    private readonly Handoff handoff;
    private readonly Organising organising;
    private readonly Deletion deletion;
    private readonly Editing editing;
    private readonly OpenWith openWith;
    private readonly IDialogsAndExplorer dialogs;
    private readonly TimeSpan heldFileRetry;
    private ContextMenu? openMenu;

    public ItemMenu(Listing listing, Notices notices, Handoff handoff, Organising organising, Deletion deletion, Editing editing, OpenWith openWith, IDialogsAndExplorer dialogs, TimeSpan heldFileRetry)
    {
        this.listing = listing;
        this.notices = notices;
        this.handoff = handoff;
        this.organising = organising;
        this.deletion = deletion;
        this.editing = editing;
        this.openWith = openWith;
        this.dialogs = dialogs;
        this.heldFileRetry = heldFileRetry;
        // An import reuses item IDs: close any open item menu when the stash is withdrawn (G36).
        listing.LetGoWhenWithdrawn(LetGo);
    }

    internal ContextMenu? OpenMenu => openMenu;

    /// <summary>Closes any open item menu when the stash is withdrawn for replacement (G36).</summary>
    public Task LetGo()
    {
        openMenu?.Close();
        openMenu = null;
        return Task.CompletedTask;
    }
    public const string SaveACopyAction = "Save a copy";

    /// <summary>The acts of Open with…, Reveal in File Explorer and the menu's opening, for the notices they raise (G16).</summary>
    public const string OpenWithAct = "Open with";

    /// <inheritdoc cref="OpenWithAct"/>
    public const string MenuAct = "Item menu";

    /// <inheritdoc cref="OpenWithAct"/>
    public const string RevealAct = "Reveal in File Explorer";

    // How many Save a copy… writes run, from the last refusal they passed until the file is written.
    private int savingACopy;

    private static readonly ItemMenuEntry Copy = new(ItemMenuAction.Copy, "Copy", new KeyGesture(Key.Enter), "");
    private static readonly ItemMenuEntry CopyBesidePaste = Copy with { Gesture = new KeyGesture(Key.C, KeyModifiers.Control) };
    private static readonly ItemMenuEntry PreviewEntry = new(ItemMenuAction.Preview, "Preview", new KeyGesture(Key.Space), "");
    private static readonly ItemMenuEntry EditEntry = new(ItemMenuAction.Edit, "Edit", new KeyGesture(Key.E, KeyModifiers.Control), "");
    private static readonly ItemMenuEntry RevertEntry = new(ItemMenuAction.RevertToOriginal, "Revert to original", null, "");
    private static readonly ItemMenuEntry SaveAsNewItemEntry = new(ItemMenuAction.SaveAsNewItem, "Save as new item", null, "");
    private static readonly ItemMenuEntry RenameEntry = new(ItemMenuAction.Rename, "Rename", new KeyGesture(Key.F2), "");
    private static readonly ItemMenuEntry AddTagsEntry = new(ItemMenuAction.AddTags, "Add tags…", new KeyGesture(Key.T, KeyModifiers.Control), "");
    private static readonly ItemMenuEntry SaveACopyEntry = new(ItemMenuAction.SaveACopy, "Save a copy…", null, "", AfterSeparator: true);
    private static readonly ItemMenuEntry DeleteEntry = new(ItemMenuAction.Delete, "Delete", new KeyGesture(Key.Delete), "", AfterSeparator: true);
    private static readonly ItemMenuEntry OpenWithEntry = new(ItemMenuAction.OpenWith, "Open with…", null, "");
    private static readonly ItemMenuEntry Reveal = new(ItemMenuAction.Reveal, "Reveal in File Explorer", null, "");
    private static readonly ItemMenuEntry AddToFavorites = new(ItemMenuAction.AddToFavorites, "Add to Favorites", new KeyGesture(Key.D, KeyModifiers.Control), FavoriteStar.Outlined, AfterSeparator: true);
    private static readonly ItemMenuEntry RemoveFromFavorites = new(ItemMenuAction.RemoveFromFavorites, "Remove from Favorites", new KeyGesture(Key.D, KeyModifiers.Control), FavoriteStar.Filled, AfterSeparator: true);

    private static readonly ItemMenuEntry AddTagMenu = new(ItemMenuAction.AddTag, "Add tag", null, "");
    private static readonly ItemMenuEntry RemoveTagMenu = new(ItemMenuAction.RemoveTag, "Remove tag", null, "");

    /// <summary>
    /// The entries for a selection of <paramref name="items"/>, in order, with <paramref name="target"/> the paste target or null
    /// and <paramref name="hasTags"/> whether the stash holds any tag.
    /// </summary>
    public static IReadOnlyList<ItemMenuEntry> Entries(IReadOnlyList<StashItem> items, PasteTarget? target, bool hasTags = true)
    {
        // The handoff and Copy say how many while several are selected, as the footer's Enter does (G8).
        var copy = PasteTargetHolder.HandoffName(null, items.Count);
        IReadOnlyList<ItemMenuEntry> handoff = target is null
            ? [Copy with { Label = copy }]
            : [new ItemMenuEntry(ItemMenuAction.Paste, PasteTargetHolder.HandoffName(target, items.Count), new KeyGesture(Key.Enter), ""), CopyBesidePaste with { Label = copy }];
        // G17's mixed rule, as Ctrl+D toggles it: Remove only while every item is a favorite.
        var favorites = Organising.AllFavorites(items) ? RemoveFromFavorites : AddToFavorites;
        // Add tag ▸ only while the stash holds a tag, Remove tag ▸ only while the items carry one: nothing opens empty.
        var hasCarried = Organising.CarriedTags(items).Count > 0;
        IReadOnlyList<ItemMenuEntry> tags = (hasTags || hasCarried, hasCarried) switch
        {
            (true, true) => [AddTagMenu, RemoveTagMenu],
            (true, false) => [AddTagMenu],
            _ => [],
        };
        return items.Count == 1
            ? [.. handoff, PreviewEntry, EditEntry, favorites, RenameEntry, AddTagsEntry, .. tags, SaveACopyEntry, OpenWithEntry, Reveal, .. Edited(items[0], afterSeparator: true), DeleteEntry]
            : [.. handoff, favorites, AddTagsEntry, .. tags, DeleteEntry with { Label = $"Delete {items.Count} items" }];
    }

    /// <summary>
    /// The preview's ⋯ menu (G19): Edit, Rename and, on an edited item, after a separator, Revert to original and Save as
    /// new item; after a separator, Save a copy…, Open with… and Reveal in File Explorer; after a separator, Delete; on
    /// <paramref name="item"/>, the one item the preview shows. Its other entries arrive with their actions.
    /// </summary>
    public static IReadOnlyList<ItemMenuEntry> PreviewEntries(StashItem item) =>
        [EditEntry, RenameEntry, .. Edited(item, afterSeparator: true), SaveACopyEntry, OpenWithEntry, Reveal, DeleteEntry];

    /// <summary>Revert to original and Save as new item, on an edited item only, so neither is ever inert (G19).</summary>
    private static IReadOnlyList<ItemMenuEntry> Edited(StashItem item, bool afterSeparator) =>
        item.Edited ? [RevertEntry with { AfterSeparator = afterSeparator }, SaveAsNewItemEntry] : [];

    /// <summary>
    /// Opens <paramref name="entries"/>, drawn as this menu draws them, below <paramref name="button"/> with its right edge
    /// at the button's, each entry's click handing its action to <paramref name="chosen"/>: the preview's ⋯ menu, whose
    /// entries act on the item the preview shows. A menu inside the window, as the item menu is, not a window (F4).
    /// </summary>
    public static void ShowBelow(Control button, IReadOnlyList<ItemMenuEntry> entries, Action<ItemMenuAction> chosen, PressOnce? heldKeys = null) =>
        BuildBelow(entries, chosen, heldKeys).Open(button);

    internal static ContextMenu BuildBelow(IReadOnlyList<ItemMenuEntry> entries, Action<ItemMenuAction> chosen, PressOnce? heldKeys = null)
    {
        var menu = new ContextMenu { Placement = PlacementMode.BottomEdgeAlignedRight };
        if (heldKeys is not null)
        {
            MenuKeys.TrackWindowKeys(menu, heldKeys);
        }

        foreach (var entry in entries)
        {
            Add(menu, entry).Click += (_, _) => chosen(entry.Action);
        }

        return menu;
    }

    /// <summary>
    /// Opens the menu for the selection as it is now, at <paramref name="anchor"/> in <paramref name="target"/>'s
    /// coordinates, naming <paramref name="pasteTarget"/> as the footer does now; its entries act on that selection and
    /// paste into that target. <paramref name="dialogUp"/> says when Save a copy…'s picker or Open with…'s dialog is up;
    /// <paramref name="hide"/> is the paste's hide, after Enter is let go (G2, N3); <paramref name="typeATag"/> opens the tag field over the
    /// items, for Add tags…, <paramref name="preview"/> the preview on the one item, <paramref name="rename"/> the preview on it with
    /// its name in edit, and <paramref name="edit"/> the editor on it.
    /// </summary>
    public void Show(Control target, Rect anchor, TopLevel owner, PasteTarget? pasteTarget, PasteHide hide, Action<bool> dialogUp, Action<IReadOnlyList<StashItem>> typeATag,
        Action<StashItem> preview, Action<StashItem> rename, Action<StashItem> edit)
    {
        using var acting = UserAct.Begin(MenuAct);
        var items = listing.SelectedItems;
        if (items.Count == 0 || listing.Store is null)
        {
            return;
        }

        var replacements = listing.Replacements;
        bool SameStash() => TagLists.IsSameStash(listing, replacements);

        var menu = new ContextMenu(new TagListDrag()) { Placement = PlacementMode.BottomEdgeAlignedLeft, PlacementRect = anchor, Styles = { TagListHeight.ItemMenuLists(TagListHeight.For(target)) } };
        openMenu = menu;
        var pasteHide = hide;
        if (hide.HeldKeys is { } held)
        {
            MenuKeys.TrackWindowKeys(menu, held, () => pasteHide = hide.ForEnterPress());
        }

        var lists = new ShownTagLists(new ItemMenuTagLists(listing, notices, organising, items, trackSubmenus: true));
        MenuItem? addTagsEntry = null;
        foreach (var entry in Entries(items, pasteTarget, listing.Tags.Count > 0))
        {
            var item = Add(menu, entry);
            if (entry.Action == ItemMenuAction.AddTag)
            {
                lists.AddTag = item;
            }
            else if (entry.Action == ItemMenuAction.RemoveTag)
            {
                lists.RemoveTag = item;
            }
            else if (entry.Action == ItemMenuAction.Preview)
            {
                item.Click += (_, _) => { if (SameStash()) preview(items[0]); };
            }
            else if (entry.Action == ItemMenuAction.Rename)
            {
                item.Click += (_, _) => { if (SameStash()) rename(items[0]); };
            }
            else if (entry.Action == ItemMenuAction.Edit)
            {
                item.Click += (_, _) => { if (SameStash()) edit(items[0]); };
            }
            else if (entry.Action == ItemMenuAction.AddTags)
            {
                addTagsEntry = item;
                item.Click += (_, _) => { if (SameStash()) typeATag(items); };
            }
            else
            {
                item.Click += (_, _) => { if (SameStash()) _ = Act(entry.Action, owner, items, pasteTarget, pasteHide, dialogUp); };
            }
        }

        // Add tag ▸ is there, hidden, while the listing held no tag, to show if the fresh store read finds one.
        if (lists.AddTag is null && addTagsEntry is not null)
        {
            lists.AddTag = MenuEntry(AddTagMenu);
            lists.AddTag.IsVisible = false;
            menu.Items.Insert(menu.Items.IndexOf(addTagsEntry) + 1, lists.AddTag);
        }

        // Remove tag ▸ is there, hidden, while the items carry nothing, to show once a click in Add tag ▸ gives them a tag.
        if (lists.RemoveTag is null && lists.AddTag is { } addTag)
        {
            lists.RemoveTag = MenuEntry(RemoveTagMenu);
            lists.RemoveTag.IsVisible = false;
            menu.Items.Insert(menu.Items.IndexOf(addTag) + 1, lists.RemoveTag);
        }

        lists.AddTag?.Classes.Add(TagListHeight.ItemMenuList);
        lists.RemoveTag?.Classes.Add(TagListHeight.ItemMenuList);
        lists.WireSubmenus();
        lists.Show();
        var lastTags = listing.Tags;
        void RefreshTagLists()
        {
            if (!SameStash())
            {
                menu.Close();
                return;
            }

            if (!lastTags.SequenceEqual(listing.Tags))
            {
                lastTags = listing.Tags;
                _ = lists.Read();
            }
        }

        listing.Changed += RefreshTagLists;
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(openMenu, menu))
            {
                openMenu = null;
            }

            listing.Changed -= RefreshTagLists;
        };
        _ = lists.Read();
        menu.Open(target);
    }

    /// <summary>What an entry does, on the items the menu was opened on, pasting into the target it named.</summary>
    public Task<Outcome> Act(ItemMenuAction action, TopLevel owner, IReadOnlyList<StashItem> items, PasteTarget? pasteTarget, PasteHide hide, Action<bool> dialogUp) => action switch
    {
        ItemMenuAction.Paste => handoff.HandOver(owner, items, pasteTarget, hide),
        ItemMenuAction.Copy => handoff.Copy(owner, items),
        ItemMenuAction.AddToFavorites => organising.SetFavorite(items, true),
        ItemMenuAction.RemoveFromFavorites => organising.SetFavorite(items, false),
        ItemMenuAction.SaveACopy => SaveACopy(owner, items[0], dialogUp),
        ItemMenuAction.OpenWith => OpenWith(owner, items[0], dialogUp),
        ItemMenuAction.Delete => deletion.Delete(items),
        ItemMenuAction.RevertToOriginal or ItemMenuAction.SaveAsNewItem => OnEdited(action, items[0], EditOrigin.Grid),
        _ => RevealInExplorer(items[0]),
    };

    /// <summary>
    /// Revert to original or Save as new item on <paramref name="item"/>, from this menu or the preview's ⋯
    /// (<paramref name="from"/>), through the window's one editing entry (G26).
    /// </summary>
    public Task<Outcome> OnEdited(ItemMenuAction action, StashItem item, EditOrigin from) =>
        action == ItemMenuAction.RevertToOriginal ? editing.RevertToOriginal(item) : editing.SaveAsNewItem(item, from);

    /// <summary>
    /// Save a copy… (G9): the standard save picker, up while <paramref name="dialogUp"/> says so, so the flyout stays
    /// (G2, F4), suggesting the item's file name and offering its format alone, and asking before an existing file is
    /// replaced (S16); then the finished picture's bytes as they are, written there off the UI thread with a held file
    /// retried (G35). A path inside the stash folder is refused before anything is written, because only Store creates,
    /// renames or removes files there (G29). A cancelled picker changes and says nothing; a failure is named.
    /// </summary>
    /// <summary>Raised whenever <see cref="SavingACopy"/> changes.</summary>
    public event Action? Changed;

    /// <summary>A Save a copy… writes its file, which a Move waits for (State: Move).</summary>
    public bool SavingACopy => Volatile.Read(ref savingACopy) > 0;

    public async Task<Outcome> SaveACopy(TopLevel owner, StashItem item, Action<bool> dialogUp)
    {
        using var acting = UserAct.Begin(SaveACopyAction);
        // From a Move's asking nothing but a handoff, a copy or a drag out starts: this would write beside a stash in
        // motion, perhaps into the folder it is copied to (State: Move); asked again once the picker has answered.
        if (listing.CannotStartReason is { } refused)
        {
            return Named(Failure.Refusal(SaveACopyAction, ItemQueries.Named(item.Name, item.FileName), refused));
        }

        SavedFileChoice? picked;
        // An import while the picker is up gives this item's identity to another item, whose picture this would copy.
        var replacements = listing.Replacements;
        dialogUp(true);
        try
        {
            picked = await dialogs.SaveFileWithConfirmation(owner, SaveACopyAction, item.FileName, FileType(item.FileName));
        }
        catch (Exception e)
        {
            // The platform's dialog failing is a failure to name, not a crash (G35).
            return Named(new Failure(SaveACopyAction, "the file picker", Failure.PlatformSaid("it did not open", e.Message)));
        }
        finally
        {
            dialogUp(false);
        }

        if (picked is null)
        {
            return Outcome.Done;
        }

        var chosen = picked.Path;
        var confirmed = picked.OverwriteConfirmed;

        if (listing.Replacements != replacements)
        {
            return Named(Failure.Refusal(SaveACopyAction, ItemQueries.Named(item.Name, item.FileName), Listing.ReplacedSinceReason));
        }

        if (listing.Store is not { } store)
        {
            return Named(Failure.Refusal(SaveACopyAction, Path.GetFileName(chosen), listing.NotOpenReason!));
        }

        // Confirmed again by its identity: while the picker was up a Move may have carried the stash elsewhere, or a rename
        // moved the file, so the picture copied is the finished picture where it is now (G9, G30); its file name stays in
        // hand until the copy is written, so a rename never puts another item's picture where a held file's retry reads.
        using var inHand = await store.Confirm([item], SaveACopyAction);
        if (listing.CannotStartReason is { } refusedSince)
        {
            return Named(Failure.Refusal(SaveACopyAction, Path.GetFileName(chosen), refusedSince));
        }

        if (inHand.Items[0] is not { Succeeded: true, Value: { } current })
        {
            return Named(inHand.Items[0].Failure!);
        }

        if (InsideStash(chosen))
        {
            return Named(Failure.Refusal(SaveACopyAction, Path.GetFileName(chosen), "it would be inside the stash folder, which holds only ImageStash's own files"));
        }

        // In the turn of the refusal it passed, so a Move asked from now on waits until the file is written.
        Interlocked.Increment(ref savingACopy);
        Changed?.Invoke();
        Outcome copied;
        try
        {
            copied = await Task.Run(() => HeldFileRetry.Run(SaveACopyAction, chosen, heldFileRetry, () => File.Copy(current.FilePath, chosen, overwrite: confirmed)));
        }
        finally
        {
            Interlocked.Decrement(ref savingACopy);
            Changed?.Invoke();
        }

        return copied.Succeeded ? copied : Named(copied.Failure);
    }

    /// <summary>
    /// Open with… (G27, G9): the Open-with dialog on the copy of the finished picture Store keeps outside the stash folder,
    /// up while <paramref name="dialogUp"/> says so, so the flyout stays (G2, F4), the copy watched from before it opens;
    /// a refusal to begin, or the dialog's own failure, is named here, and what follows above the tray (G35).
    /// </summary>
    public async Task<Outcome> OpenWith(TopLevel owner, StashItem item, Action<bool> dialogUp)
    {
        using var acting = UserAct.Begin(OpenWithAct);
        var opened = await openWith.Begin(owner, item, dialogUp);
        return opened.Succeeded ? opened : Named(opened.Failure);
    }

    /// <summary>Reveal in File Explorer (G9): the stash folder with the finished picture's live file selected; a refusal or failure is named.</summary>
    public async Task<Outcome> RevealInExplorer(StashItem item)
    {
        using var acting = UserAct.Begin(RevealAct);
        var replacements = listing.Replacements;
        var subject = ItemQueries.Named(item.Name, item.FileName);
        if (listing.CannotStartReason is { } refusedBefore)
        {
            return Named(Failure.Refusal(RevealAct, subject, refusedBefore));
        }

        StashItem? current = null;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (listing.Replacements != replacements)
            {
                return Named(Failure.Refusal(RevealAct, subject, Listing.ReplacedSinceReason));
            }

            if (listing.Store is not { } store)
            {
                return Named(Failure.Refusal(RevealAct, subject, listing.NotOpenReason!));
            }

            Outcome<StashItem?> read;
            try
            {
                read = await store.Item(item.Id);
            }
            catch (InvalidOperationException e)
            {
                read = new Failure(RevealAct, subject, Failure.PlatformSaid("the stash could not be read", e.Message));
            }

            if (listing.Replacements != replacements)
            {
                return Named(Failure.Refusal(RevealAct, subject, Listing.ReplacedSinceReason));
            }

            if (listing.Store is not { } currentStore)
            {
                return Named(Failure.Refusal(RevealAct, subject, listing.NotOpenReason!));
            }

            if (!ReferenceEquals(currentStore, store))
            {
                // Move… swaps listing.Store without incrementing Replacements: re-read once from the moved store.
                if (attempt == 0)
                {
                    continue;
                }

                return Named(Failure.Refusal(RevealAct, subject, "the stash moved before it could be revealed"));
            }

            if (listing.CannotStartReason is { } refusedAfter)
            {
                return Named(Failure.Refusal(RevealAct, subject, refusedAfter));
            }

            if (!read.Succeeded)
            {
                return Named(new Failure(RevealAct, subject, read.Failure.Reason));
            }

            current = read.Value;
            break;
        }

        if (current is null)
        {
            return Named(Failure.Refusal(RevealAct, subject, ItemFactChange.NotInStash));
        }

        var revealed = dialogs.Reveal(current.FilePath);
        return revealed.Succeeded ? revealed : Named(revealed.Failure);
    }

    /// <summary>The save picker's one file type: the finished picture's format by its file's name, with that format's extensions.</summary>
    public static PickerFilter FileType(string fileName)
    {
        var format = FormatByName.Judge(fileName).Format;
        var words = format switch
        {
            ImageFormat.Png => "PNG",
            ImageFormat.Jpeg => "JPG",
            ImageFormat.Gif => "GIF",
            ImageFormat.WebP => "WebP",
            _ => Path.GetExtension(fileName).TrimStart('.').ToUpperInvariant(),
        };
        var patterns = format is { } known ? ImageFormatExtensions.Of(known).Select(extension => "*" + extension).ToList() : ["*" + Path.GetExtension(fileName)];
        return new PickerFilter($"{words} picture", patterns);
    }

    /// <summary>
    /// Whether <paramref name="path"/> lies in the stash folder or below it, compared as Windows compares paths, ignoring
    /// case, once every link along either (a junction or a symbolic link) is followed, so no other spelling reaches it.
    /// </summary>
    private bool InsideStash(string path)
    {
        var resolvedPath = Resolved(path);
        var resolvedRoot = Resolved(listing.Store!.Folder.Root);
        return MoveFolders.Same(resolvedPath, resolvedRoot) || MoveFolders.Inside(resolvedPath, resolvedRoot);
    }

    /// <summary>The full path, each folder or file along it that is a link replaced by its final target; a link that cannot be followed is kept as spelled.</summary>
    private static string Resolved(string path)
    {
        var full = Path.GetFullPath(path);
        var resolved = Path.GetPathRoot(full)!;
        foreach (var part in full[resolved.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            resolved = Path.Combine(resolved, part);
            try
            {
                FileSystemInfo entry = Directory.Exists(resolved) ? new DirectoryInfo(resolved) : new FileInfo(resolved);
                if (entry.LinkTarget is not null && entry.ResolveLinkTarget(returnFinalTarget: true) is { } target)
                {
                    resolved = target.FullName;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }

        return resolved;
    }

    private static MenuItem MenuEntry(ItemMenuEntry entry)
    {
        var item = new MenuItem
        {
            Header = HeaderOf(entry),
            InputGesture = entry.Gesture,
            Icon = new TextBlock { Text = entry.Glyph, FontFamily = new FontFamily("Segoe Fluent Icons"), FontSize = 16, VerticalAlignment = VerticalAlignment.Center },
            // A tag list's entry shows its mark and leaves the menu open for the next (G17); every other entry closes it.
            ToggleType = entry.Tag is null ? MenuItemToggleType.None : MenuItemToggleType.CheckBox,
            IsChecked = entry.Marked,
            StaysOpenOnClick = entry.Tag is not null,
        };
        if (entry.Count is not null)
        {
            // Found by its words alone, as scripts find a tag's entry, its number aside.
            AutomationProperties.SetName(item, entry.Label);
        }

        return item;
    }

    /// <summary>An entry's header, made anew for each entry it shows on: a tag's words with its count beside them, or the entry's words.</summary>
    private static object HeaderOf(ItemMenuEntry entry) =>
        // A header's underscore marks an access key; doubled, it shows as typed, as a tag or an app's name may hold one.
        entry.Count is null ? entry.Label.Replace("_", "__") : TagCountText.Beside(entry.Label, entry.Count.Value);

    /// <summary>Adds <paramref name="entry"/> to <paramref name="menu"/>, after a separator when it comes after one; the entry it shows as.</summary>
    private static MenuItem Add(ItemsControl menu, ItemMenuEntry entry)
    {
        if (entry.AfterSeparator)
        {
            menu.Items.Add(new Separator());
        }

        var item = MenuEntry(entry);
        menu.Items.Add(item);
        return item;
    }

    private Outcome Named(Failure failure)
    {
        notices.Raise(failure);
        return failure;
    }

    /// <summary>
    /// One open menu's Add tag ▸ and Remove tag ▸ as menu entries, showing what <see cref="ItemMenuTagLists"/> holds:
    /// a list whose entries keep their tags is brought up to date in place, so no entry under the pointer is replaced,
    /// and Remove tag ▸ shows while it has an entry.
    /// </summary>
    private sealed class ShownTagLists(ItemMenuTagLists lists)
    {
        private bool readOnce;

        public MenuItem? AddTag { get; set; }

        public MenuItem? RemoveTag { get; set; }

        /// <summary>Snapshots each tag submenu when it opens and clears its held state when it closes (G17).</summary>
        public void WireSubmenus()
        {
            WireSubmenu(AddTag, ItemMenuAction.AddTag);
            WireSubmenu(RemoveTag, ItemMenuAction.RemoveTag);
        }

        private void WireSubmenu(MenuItem? item, ItemMenuAction action)
        {
            if (item is null)
            {
                return;
            }

            item.PropertyChanged += (_, e) =>
            {
                if (e.Property != MenuItem.IsSubMenuOpenProperty)
                {
                    return;
                }

                if (item.IsSubMenuOpen)
                {
                    lists.OpenSubmenu(action);
                }
                else
                {
                    lists.CloseSubmenu(action);
                }

                Show();
            };
        }

        /// <summary>Shows what the lists hold now.</summary>
        public void Show()
        {
            if (AddTag is not null)
            {
                Show(AddTag, lists.AddTag);
                if (readOnce)
                {
                    AddTag.IsVisible = lists.AddTag.Count > 0;
                }
            }

            if (RemoveTag is not null)
            {
                Show(RemoveTag, lists.RemoveTag);
                RemoveTag.IsVisible = lists.RemoveTag.Count > 0;
            }
        }

        /// <summary>Reads the stash's tags and the items as the store holds them now, and shows them.</summary>
        public async Task Read()
        {
            if (await lists.Read())
            {
                readOnce = true;
                Show();
            }
        }

        private static IEnumerable<ItemMenuEntry> Shown(MenuItem list) => list.Items.OfType<MenuItem>().Select(item => item.Tag).OfType<ItemMenuEntry>();

        private void Show(MenuItem? list, IReadOnlyList<ItemMenuEntry> entries)
        {
            if (list is null)
            {
                return;
            }

            var shown = Shown(list).ToList();
            if (shown.Count > entries.Count || !shown.Select(entry => entry.Tag).SequenceEqual(entries.Take(shown.Count).Select(entry => entry.Tag), StringComparer.OrdinalIgnoreCase))
            {
                list.Items.Clear();
                shown.Clear();
            }

            var places = list.Items.OfType<MenuItem>().ToList();
            for (var i = 0; i < shown.Count; i++)
            {
                if (shown[i] != entries[i])
                {
                    var item = places[i];
                    item.Tag = entries[i];
                    item.IsChecked = entries[i].Marked;
                    item.Header = HeaderOf(entries[i]);
                    AutomationProperties.SetName(item, entries[i].Count is null ? null : entries[i].Label);
                }
            }

            foreach (var entry in entries.Skip(shown.Count))
            {
                var item = Add(list, entry);
                item.Tag = entry;
                item.Click += (_, _) =>
                {
                    var clicked = (ItemMenuEntry)item.Tag!;
                    // The menu flips a checkable entry's mark itself before this; the mark waits for the store's answer instead.
                    item.IsChecked = clicked.Marked;
                    _ = ClickThenShow(clicked.Action, clicked.Tag!);
                };
            }
        }

        private async Task ClickThenShow(ItemMenuAction list, string tag)
        {
            await lists.Click(list, tag);
            Show();
        }
    }
}
