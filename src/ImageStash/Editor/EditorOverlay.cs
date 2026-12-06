using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ImageStash.Files;
using ImageStash.Layers;
using ImageStash.Seams;
using Thickness = Avalonia.Thickness;
using ImageStash.Look;

namespace ImageStash.Editor;

/// <summary>
/// The editor as the stash window shows it (F4, G20): an overlay over the whole of the window's content,
/// never a window of its own. Its head has the back arrow, the item's name with "editing", Undo, Redo, Compare, which shows the
/// original while held (the three absent until the edit holds a layer or a change), and a ⋯ menu with Save as new item, Revert to original on an edited item, and Discard changes;
/// under it, while the picture draws a font this PC lacks, a line saying so (G21); then the canvas, with the field a
/// text is typed in over it while typing; on an animated item the filmstrip (G22); the tool row; the current tool's
/// option row, which states what the mouse does and offers Delete for the selected layer; and its own footer
/// with Cancel, the output's size and estimated file size with the Shrink choice behind it (G24), and Save, which shows
/// the busy state naming the item while it runs (G35). Its keys are G25's (<see cref="EditorKeys"/>), so Enter never
/// pastes (G20). How a session ends is the window's: it asks with <see cref="SaveRequested"/>,
/// <see cref="SaveAsNewItemRequested"/> and <see cref="CancelRequested"/>.
/// </summary>
public sealed class EditorOverlay : Border
{
    public const string Editing = "editing";
    public const string SaveAsNewItem = "Save as new item";
    public const string RevertToOriginal = "Revert to original";
    public const string DiscardChanges = "Discard changes";
    public const string OutputSize = "Output size";
    internal const double PasteProgressHeight = 20;

    private static readonly IReadOnlyList<(Shrink Shrink, string Words)> Shrinks = [(Shrink.Full, "Full size"), (Shrink.ThreeQuarter, "Three-quarter size"), (Shrink.Half, "Half size")];

    private readonly EditorCanvas canvas;
    private readonly Filmstrip filmstrip;
    private readonly TextField field;
    private readonly FontFallbackNote note = new();
    private readonly TextBlock pasteProgress = new() { IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
    private readonly IFonts fonts;
    private readonly EditorPane pane = new();
    private readonly TextBlock name;
    private readonly Button compare;
    private readonly Button more;
    private readonly StackPanel tools;
    private readonly EditorLayerActions layerActions;
    private readonly EditorOptions options;
    private readonly Button cancel;
    private readonly Button size;
    private readonly TextBlock sizeText;
    private readonly DockPanel busy;
    private readonly TextBlock busyText;
    private readonly Button save;
    private EditorSession? session;
    private readonly EditorEscape escape = new();
    private (EditorTool? Tool, int? Index, Layer? Layer, int Count, int HistoryRevision) refreshedFor;
    private IInputElement? focusLeft;
    private bool focusByKeys;
    private bool spaceTaken;

    /// <param name="failed">Told of a picture the screen could not draw (G35).</param>
    /// <param name="fonts">The installed fonts, which the Text tool's font menu lists (F8, F13).</param>
    public EditorOverlay(Action<Failure> failed, IFonts fonts)
    {
        this.fonts = fonts;
        compare = EditorButtons.Labelled("", "Compare");
        layerActions = new EditorLayerActions(compare);
        options = new EditorOptions(layerActions.SelectedLayer);
        canvas = new EditorCanvas(failed) { Margin = new Thickness(10, 0) };
        field = new TextField(canvas) { Margin = canvas.Margin };
        filmstrip = new Filmstrip(failed) { Margin = new Thickness(10, 8, 10, 0) };
        canvas.FallbacksChanged += () => note.Show(canvas.Fallbacks);
        name = new TextBlock { FontSize = 16, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        more = EditorButtons.Icon("\ue712", "More options");
        tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(10, 8, 10, 0) };
        cancel = EditorButtons.Labelled(null, "Cancel", "Esc");
        busyText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis };
        var progress = new ProgressBar { IsIndeterminate = true, Width = 48, MinWidth = 48, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        DockPanel.SetDock(progress, Dock.Left);
        busy = new DockPanel { IsVisible = false, Margin = new Thickness(0, 0, 0, 8), Children = { progress, busyText } };
        sizeText = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        size = new Button
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { sizeText, EditorButtons.Glyph("\ue70d", 10) } },
            Height = 34,
        };
        save = EditorButtons.Labelled("\ue74e", "Save", "Ctrl S", accent: true);

        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto,Auto,Auto,Auto,Auto") };
        var (head, foot) = (Head(), Foot());
        Grid.SetRow(note, 1);
        // The field lies over the canvas, in its place, so the two share the canvas's units; the pane may stand beside them.
        var picture = pane.Beside(canvas, field);
        Grid.SetRow(picture, 2);
        Grid.SetRow(filmstrip, 3);
        Grid.SetRow(tools, 4);
        Grid.SetRow(options, 5);
        Grid.SetRow(pane.BelowSlot, 6);
        Grid.SetRow(foot, 7);
        layout.Children.AddRange([head, note, picture, filmstrip, tools, options, pane.BelowSlot, foot]);
        pane.StateChanged += OnPaneStateChanged;
        // Below the floating picker and notices. Reserve its height so a clipboard answer cannot move the canvas mid-gesture.
        var pasteLine = new Border { Height = PasteProgressHeight, Padding = new Thickness(12, 0), Child = pasteProgress };
        DockPanel.SetDock(pasteLine, Dock.Bottom);
        Child = new DockPanel { Children = { pasteLine, new Panel { Children = { layout, pane } } } };
        // Tab goes round the editor's own controls and never reaches what it covers (G7).
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
        this.Bind(BackgroundProperty, this.GetResourceObservable(LookKeys.Surface));
        IsVisible = false;
        WireInput();
    }

    /// <summary>Save, <c>Ctrl+S</c>: the window saves the session (G26).</summary>
    public event Action? SaveRequested;

    /// <summary>The ⋯ menu's Save as new item (G26).</summary>
    public event Action? SaveAsNewItemRequested;

    /// <summary>Cancel, the back arrow, Esc with nothing selected and Discard changes: the window leaves the item as it was (G20).</summary>
    public event Action? CancelRequested;

    /// <summary>The head's right end, where the window puts its pin while the editor is in sight (G2).</summary>
    public Decorator PinSlot { get; } = new();

    /// <summary>The session shown, or null while the editor is closed.</summary>
    public EditorSession? Session => session;

    /// <summary>The layer's open text when <paramref name="focused"/>, where focus is, lies in it.</summary>
    public IOpenLayerText? OpenTextAt(object? focused) => field.Holds(focused) ? field : null;

    /// <summary>The text input for the focused hex box, valid until its picker opening ends.</summary>
    internal Func<string, bool>? HexPasteAt(object? focused)
    {
        if (pane.Shown is not ColorPicker picker || picker.HexPasteAt(focused) is not { } intoHex)
        {
            return null;
        }

        var opening = pane.Opening;
        return words =>
        {
            if (!ReferenceEquals(pane.Opening, opening))
            {
                return false;
            }

            intoHex(words);
            return true;
        };
    }

    public EditorCanvas Canvas => canvas;

    public Filmstrip Filmstrip => filmstrip;

    /// <summary>Shows the window's paste progress while the editor covers the window footer.</summary>
    internal void ShowPasteProgress(string? action)
    {
        pasteProgress.Text = action;
        pasteProgress.IsVisible = action is not null;
    }

    /// <summary>Shows <paramref name="next"/> with focus on the canvas when it is a new one; null closes the overlay.</summary>
    public void Show(EditorSession? next)
    {
        if (session is not null)
        {
            session.Changed -= OnSessionChanged;
        }

        var fresh = !ReferenceEquals(session, next);
        session = next;
        if (fresh)
        {
            // The Esc that left the last edit is let go where this view cannot see it.
            escape.Released();
        }

        pane.Hide();
        canvas.Show(next);
        filmstrip.Show(next);
        field.Show(next);
        IsVisible = next is not null;
        if (next is null)
        {
            layerActions.Show(null);
            options.Row = null;
            tools.Children.Clear();
            focusLeft = null;
            return;
        }

        next.Changed += OnSessionChanged;
        if (fresh)
        {
            focusLeft = null;
            ShowTools(next);
        }

        Refresh();
    }

    /// <summary>The head: Back, the item's name with "editing", Undo, Redo and Compare held, the ⋯ menu and the window's pin (G20, G2).</summary>
    private Grid Head()
    {
        var back = EditorButtons.Icon("\ue72b", "Back", "Back (Esc)");
        back.Click += (_, _) => CancelRequested?.Invoke();
        var editing = new TextBlock { Text = Editing, Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        // A star column, unlike a horizontal StackPanel, bounds the name, so a long one trims; aligned left, the column is
        // only as wide as a short name, with "editing" beside it (G20, G21).
        var title = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(4, 0), Children = { name, editing } };
        Grid.SetColumn(editing, 1);
        ToolTipRule.Set(compare, "Hold to see the original (C)");
        // Held, not clicked: the original shows while the button is down (G20).
        compare.AddHandler(PointerPressedEvent, (_, _) => SetCompare(true), RoutingStrategies.Tunnel, handledEventsToo: true);
        compare.AddHandler(PointerReleasedEvent, (_, _) => SetCompare(false), RoutingStrategies.Tunnel, handledEventsToo: true);
        compare.AddHandler(PointerCaptureLostEvent, (_, _) => SetCompare(false), RoutingStrategies.Bubble, handledEventsToo: true);
        more.Click += (_, _) => ShowMenu();
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto"), Margin = new Thickness(10, 10, 10, 8) };
        Grid.SetColumn(title, 1);
        Grid.SetColumn(layerActions.History, 2);
        Grid.SetColumn(more, 3);
        Grid.SetColumn(PinSlot, 4);
        more.Margin = new Thickness(6, 0, 0, 0);
        head.Children.AddRange([back, title, layerActions.History, more, PinSlot]);
        return head;
    }

    /// <summary>The footer: the busy state on a line of its own while it runs; Cancel, the output's size with the Shrink choice behind it, and Save (G24, G35).</summary>
    private Grid Foot()
    {
        cancel.Click += (_, _) => CancelRequested?.Invoke();
        size.Click += (_, _) => ShowShrinkMenu();
        AutomationProperties.SetName(size, OutputSize);
        ToolTipRule.Set(size, "The saved picture's size; Shrink it here");
        save.Click += (_, _) => SaveRequested?.Invoke();
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { size, save } };
        var foot = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto"), Margin = new Thickness(12, 10, 12, 0) };
        // On a line of its own: words as long as an item's name, beside the size and Save, would push them past the
        // window's edge at its minimum width (G20, G35).
        Grid.SetColumnSpan(busy, 2);
        Grid.SetRow(cancel, 1);
        Grid.SetRow(right, 1);
        Grid.SetColumn(right, 1);
        foot.Children.AddRange([busy, cancel, right]);
        return foot;
    }

    /// <summary>The editor's keys, where focus was left in it, Compare's end, and the pane's light dismiss.</summary>
    private void WireInput()
    {
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        // A press of the pointer is another input: it ends the row's asking (G20).
        AddHandler(PointerPressedEvent, (_, _) => session?.EndAsking(), RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyUpEvent, (_, e) =>
        {
            if (e.Key == Key.C)
            {
                SetCompare(false);
            }
            else if (e.Key == Key.Escape)
            {
                escape.Released();
            }
            else if (e.Key == Key.Space && spaceTaken)
            {
                // A button clicks on Space's release even when its press was handled: the play took this Space.
                spaceTaken = false;
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(GotFocusEvent, (_, e) =>
        {
            focusLeft = e.Source as IInputElement;
            // How the user last moved focus, by Tab or the arrows or else by the pointer; the code's own moves say nothing of it.
            if (e.NavigationMethod != NavigationMethod.Unspecified)
            {
                focusByKeys = e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional;
            }

            // Focus moving to another of the editor's controls ends the typing; the window losing the foreground does not,
            // nor focus moving to Text's options while the field's layer holds no letter, which ending it would take away.
            if (session is { Typing: true } open && !field.Holds(e.Source) && !(open.OptionsKeepField && AmongTheOptions(e.Source)))
            {
                open.EndTyping();
            }
        }, RoutingStrategies.Bubble);
        // A C or an Esc let go in another app is never seen here: Compare ends, and Esc counts as let go, when the window
        // loses the foreground.
        AttachedToVisualTree += (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is WindowBase window)
            {
                window.Deactivated += (_, _) =>
                {
                    SetCompare(false);
                    escape.Released();
                };
            }
        };
        // A press anywhere else closes what the pane shows, as a flyout's light dismiss does, and does nothing more.
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (pane.IsOpen && !pane.Holds(e.Source))
            {
                pane.Hide();
                TypingGoesOn(paneClosed: true);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>Whether <paramref name="source"/>, where focus went, is among the current tool's options: its row, the pane, or the canvas while it picks a colour for them.</summary>
    private bool AmongTheOptions(object? source) =>
        source is Visual visual && (options.IsVisualAncestorOf(visual) || pane.Holds(visual) || (canvas.Picking && ReferenceEquals(visual, canvas)));

    /// <summary>
    /// Gives a field still open, after its layer's options were chosen among (<see cref="EditorSession.OptionsKeepField"/>),
    /// the focus back from the editor's control that holds it, so what is typed next lands in its layer; false while none
    /// is open. Until the pane has just closed (<paramref name="paneClosed"/>), a button still pressed keeps it, as its
    /// press would end if focus left it, and so does the picker's hex, which is typed in, and so does a control the user
    /// reached by Tab or the arrows: a choice made there by key, or any other change of the session's, leaves focus there,
    /// as a key's choice does in Windows. Focus outside the editor (a menu open, another window) is never taken.
    /// </summary>
    private bool TypingGoesOn(bool paneClosed = false)
    {
        if (session is not { Typing: true })
        {
            return false;
        }

        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        if (!field.Holds(focused) && (paneClosed || (focused is Visual inside && this.IsVisualAncestorOf(inside) && !focusByKeys && focused is not (Button { IsPressed: true } or TextBox))))
        {
            field.TakeFocus();
        }

        return true;
    }

    private void ClosePane(bool returnFocus)
    {
        pane.Hide();
        if (returnFocus && !TypingGoesOn(paneClosed: true))
        {
            canvas.Focus();
        }
    }

    private void OnPaneStateChanged()
    {
        tools.IsVisible = options.IsVisible = !pane.IsDockedBelow;
        canvas.SetCardOpen(pane.IsOpen);
        if (session is { IsOpen: true } && !FocusIsHere() && !TypingGoesOn())
        {
            canvas.Focus();
        }
    }

    /// <summary>Focus where it was left in the editor, as a summon gives it back (G1), else on the canvas.</summary>
    public void FocusAsLeft()
    {
        if (focusLeft is Visual { IsEffectivelyVisible: true } left && this.IsVisualAncestorOf(left) && left is IInputElement { IsEffectivelyEnabled: true })
        {
            focusLeft.Focus();
        }
        else
        {
            canvas.Focus();
        }
    }

    /// <summary>
    /// The ⋯ menu's entries for the session: Revert to original only on an edited item, one whose picture on disk the
    /// store records as rendered from layers (G20, <see cref="Store.StashItem.Edited"/>).
    /// </summary>
    private IReadOnlyList<string> MenuEntries() =>
        session is { Edit.RenderedLayers.IsEmpty: false } ? [SaveAsNewItem, RevertToOriginal, DiscardChanges] : [SaveAsNewItem, DiscardChanges];

    private void ShowMenu()
    {
        if (session is null)
        {
            return;
        }

        var menu = Menu(PlacementMode.BottomEdgeAlignedRight);
        foreach (var entry in MenuEntries())
        {
            if (entry == DiscardChanges)
            {
                menu.Items.Add(new Separator());
            }

            var item = new MenuItem { Header = entry };
            item.Click += (_, _) => FromMenu(entry);
            menu.Items.Add(item);
        }

        menu.Open(more);
    }

    /// <summary>The Shrink choice behind the size chip (G24): full, three-quarter or half size, the one in effect marked.</summary>
    private void ShowShrinkMenu()
    {
        if (session is not { } shown)
        {
            return;
        }

        var menu = Menu(PlacementMode.TopEdgeAlignedRight);
        foreach (var (shrink, words) in Shrinks)
        {
            var item = new MenuItem { Header = words, ToggleType = MenuItemToggleType.Radio, GroupName = "Shrink", IsChecked = shrink == shown.Shrink };
            item.Click += (_, _) => ChooseShrink(shrink);
            menu.Items.Add(item);
        }

        menu.Open(size);
    }

    /// <summary>
    /// A menu of the editor's. It is a popup, whose keys never reach the editor, so it hands them the editor's own keys:
    /// <c>Ctrl+Z</c>, <c>Ctrl+Y</c> and <c>Ctrl+S</c> act while it is open (G25), every other key is the menu's.
    /// </summary>
    private ContextMenu Menu(PlacementMode placement)
    {
        var menu = new ContextMenu { Placement = placement };
        menu.AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        menu.AddHandler(KeyUpEvent, (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                escape.Released();
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        // A field still open as the menu closes (the font menu opened before a letter was typed) takes the focus back from
        // the button the menu returns it to, once the menu has.
        menu.Closed += (_, _) => Dispatcher.UIThread.Post(() => TypingGoesOn());
        return menu;
    }

    private void FromMenu(string entry)
    {
        switch (entry)
        {
            case SaveAsNewItem:
                SaveAsNewItemRequested?.Invoke();
                break;
            case RevertToOriginal:
                // Inside the editor it empties the list, and the item changes only at Save (G26).
                session?.RevertToOriginal();
                break;
            default:
                CancelRequested?.Invoke();
                break;
        }
    }

    private void ShowTools(EditorSession shown)
    {
        tools.Children.Clear();
        foreach (var tool in shown.Tools)
        {
            var glyph = tool switch
            {
                TextTool => "",
                CropTool => "",
                TrimTool => "",
                HideTool => "",
                _ => "",
            };
            var choice = EditorButtons.Choice(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { EditorButtons.Glyph(glyph, 14), new TextBlock { Text = tool.Name } } }, tool.Name, () =>
            {
                if (session is { } open)
                {
                    open.Tool = tool;
                }
            });
            choice.Tag = tool;
            tools.Children.Add(choice);
        }
    }

    private void OnSessionChanged()
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            Refresh();
        }
        else
        {
            Dispatcher.UIThread.Post(Refresh);
        }
    }

    /// <summary>Shows the session as it is now: its name, the current tool and its options, the output's size, the busy state.</summary>
    private void Refresh()
    {
        if (session is not { } shown)
        {
            return;
        }

        var focusWasHere = FocusIsHere();
        var target = (Tool: shown.Tool, Index: shown.Selected, Layer: shown.SelectedLayer, Count: shown.Layers.Layers.Count, shown.HistoryRevision);
        // An edit replaces a layer in its slot. Undoing an addition or removal can put a different layer in that same slot.
        var layerReplaced = !ReferenceEquals(refreshedFor.Layer, target.Layer);
        var layerChanged = layerReplaced && (refreshedFor.Index != target.Index || refreshedFor.Count != target.Count);
        var historyStepped = refreshedFor.HistoryRevision != target.HistoryRevision;
        var toolChanged = !ReferenceEquals(refreshedFor.Tool, target.Tool);
        refreshedFor = target;
        if (toolChanged || layerChanged)
        {
            canvas.StopPicking();
            if (pane.Shown is ColorPicker)
            {
                var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
                var inReplacedRow = toolChanged && focused is Visual inside && options.IsVisualAncestorOf(inside);
                ClosePane(returnFocus: pane.Holds(focused) || inReplacedRow);
            }
        }
        else if (historyStepped && pane.Shown is ColorPicker picker)
        {
            picker.RestoreAfterHistory(layerReplaced);
        }

        name.Text = shown.Subject;
        ToolTipRule.ShowWhole(name, shown.Subject);
        foreach (var choice in tools.Children.OfType<ToggleButton>())
        {
            choice.IsChecked = ReferenceEquals(choice.Tag, shown.Tool);
        }

        if (options.Row is IOptionRow row && ReferenceEquals(row.Tool, shown.Tool))
        {
            row.Refresh();
        }
        else
        {
            pane.Hide();
            options.Row = OptionRows.For(shown.Tool, shown, canvas, pane, Menu, fonts);
        }

        // G20, G21: the asking words stand in for what the mouse does while they show, and typing words while typing.
        options.Hint = shown.OptionHint;
        // A button can disable itself on its last step, or go absent (Delete, Reset), or leave with a replaced row or a
        // closed pane, which leaves focus nowhere. Keep the editor's keys and Tab loop on the canvas.
        if ((layerActions.Show(shown) || focusWasHere && !FocusIsHere()) && shown.IsOpen)
        {
            canvas.Focus();
        }

        // Focus the pointer left among the options, choosing one while the field stays open, goes back to the field (G21).
        TypingGoesOn();

        // G24: the size for the live layers; the estimate only once it is known for them, never a stale one as certain.
        var output = shown.OutputSize;
        sizeText.Text = $"{output.Width} × {output.Height}" + (shown.EstimatedBytes is { } bytes ? " · " + FileSize.Words(bytes) : shown.Estimating ? " · …" : "");
        // G35: the running Save named, and nothing else asked of the session meanwhile.
        busy.IsVisible = shown.Busy is not null;
        busyText.Text = shown.Busy ?? "";
        save.IsEnabled = cancel.IsEnabled = size.IsEnabled = more.IsEnabled = shown.Busy is null && shown.IsOpen;
    }

    /// <summary>Whether keyboard focus is in the editor, on one of its controls that shows, or in its pane.</summary>
    private bool FocusIsHere() =>
        TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Visual { IsEffectivelyVisible: true } focused && (this.IsVisualAncestorOf(focused) || pane.Holds(focused));

    private void ChooseShrink(Shrink shrink)
    {
        if (session is { } open)
        {
            open.Shrink = shrink;
        }

        Refresh();
    }

    private void SetCompare(bool held)
    {
        if (session is { IsOpen: true } open)
        {
            open.Compare = held;
        }
    }

    /// <summary>G25's keys, before the focused control: <c>Ctrl+Z</c>, <c>Ctrl+Y</c> and <c>Ctrl+S</c> from anywhere in the editor, the rest outside the hex.</summary>
    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space)
        {
            spaceTaken = false;
        }

        if (session is not { IsOpen: true } open || e.Handled)
        {
            return;
        }

        // A menu or the picker open over the editor keeps every key but Ctrl+Z, Ctrl+Y and Ctrl+S, as a text field does.
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        var inField = sender is ContextMenu || focused is TextBox || focused is not Visual inside || !this.IsVisualAncestorOf(inside);
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            switch (escape.Pressed(open, canvas.Picking || pane.IsOpen, inField, sender is ContextMenu))
            {
                case EscapeAct.None:
                    return;
                case EscapeAct.ClosePicker:
                    // Esc closes the picker, its hex included, or ends the colour being picked, before it reaches the layers; a
                    // field still open keeps its layer, and the focus.
                    canvas.StopPicking();
                    ClosePane(returnFocus: true);
                    e.Handled = true;
                    return;
                case EscapeAct.LeftText:
                    canvas.Focus();
                    break;
                case EscapeAct.Leave:
                    CancelRequested?.Invoke();
                    break;
            }

            e.Handled = true;
            (sender as ContextMenu)?.Close();
            return;
        }

        // Any other key ends the row's asking: a later Esc asks again first (G20).
        open.EndAsking();
        var action = EditorKeys.Route(e.Key, e.KeyModifiers, inField, open.Selected is not null, e.KeySymbol);
        switch (action)
        {
            case EditorKeyAction.Undo:
                open.Undo();
                break;
            case EditorKeyAction.Redo:
                open.Redo();
                break;
            case EditorKeyAction.Save:
                SaveRequested?.Invoke();
                break;
            case EditorKeyAction.DeleteSelected:
                open.DeleteSelected();
                break;
            case EditorKeyAction.Compare:
                open.Compare = true;
                break;
            // Ctrl+Enter in a menu opened while a field stays open (the font menu before a letter is typed) is the menu's, never the field's.
            case EditorKeyAction.LeaveText when open.Typing && !(sender is ContextMenu):
                open.EndTyping();
                canvas.Focus();
                break;
            // On a still there is nothing to play, and the key is the focused control's.
            case EditorKeyAction.PlayPause when open.Animated:
                open.TogglePlaying();
                spaceTaken = true;
                break;
            case EditorKeyAction.StepForward when open.Animated:
                open.Step(1);
                break;
            case EditorKeyAction.StepBack when open.Animated:
                open.Step(-1);
                break;
            case EditorKeyAction.TrimStartHere or EditorKeyAction.TrimEndHere when open.Tool is TrimTool trim:
                trim.EndAtPlayhead(action == EditorKeyAction.TrimStartHere ? RangeEnd.First : RangeEnd.Last);
                break;
            case EditorKeyAction.TrimStartHere or EditorKeyAction.TrimEndHere when open.SelectedRange is not null:
                open.SetRangeEndAtPlayhead(action == EditorKeyAction.TrimStartHere ? RangeEnd.First : RangeEnd.Last);
                break;
            default:
                return;
        }

        e.Handled = true;
        // A menu that handed the key over has done its part.
        (sender as ContextMenu)?.Close();
    }
}
