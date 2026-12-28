using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using ImageStash.Seams;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// A Settings shortcut field given its key events in the orders a person may press and let go of keys, a press whose
/// KeyDown never reaches it coming only as its KeyUp, as Windows withholds PrtScn's and another program's hot key takes
/// the combination it holds: whatever modifiers changed around that press, a combination another program holds is
/// refused on the spot and nothing else is bound (G32, F5), the field still recording for the retry, and a combination
/// pressed with its modifiers held first is still recorded, a modifier let go before they went down no part of it. Esc
/// alone, Tab and Shift+Tab are never read as a press, by either event, before a refusal or after one.
/// </summary>
// One at a time: a real control's first properties write Avalonia's metadata cache, which takes one writer at a time.
[DoNotParallelize]
[TestClass]
public sealed class ShortcutFieldTests
{
    private const KeyModifiers Ctrl = KeyModifiers.Control;
    private const KeyModifiers Shift = KeyModifiers.Shift;
    private const KeyModifiers Alt = KeyModifiers.Alt;
    private const string HeldCtrlF9 = "Ctrl+F9 is already used by another app. Press a different combination.";

    [TestMethod]
    public void CtrlHeldThroughTheClickIsPartOfTheHeldCombinationPressedAfterIt()
    {
        var (started, recording, field) = Recording(held: "Ctrl+F9");

        // Ctrl went down before the click; F9's KeyDown went to the program holding Ctrl+F9; Ctrl let go before F9.
        Up(field, Key.LeftCtrl, KeyModifiers.None);
        Up(field, Key.F9, KeyModifiers.None);

        Assert.AreEqual(HeldCtrlF9, recording.WarningWords, "on the spot (G32)");
        RefusedStillRecording(started, recording, field);
    }

    /// <summary>
    /// The page draws itself again four times a second while a Move, an export or an import waits: a field that replaced
    /// its caps each time failed every read a screen reader made of the page, the line naming what is waited for with it (G35).
    /// </summary>
    [TestMethod]
    public void DrawnAgainWithTheSameKeysTheFieldKeepsItsCapsAndWithOthersShowsThose()
    {
        var (_, recording, field) = Recording(held: "Ctrl+F9");
        Down(field, Key.Escape, KeyModifiers.None);
        Up(field, Key.Escape, KeyModifiers.None);
        var drawn = Caps(field);
        CollectionAssert.AreEqual(new[] { "Ctrl", "PrtScn" }, Words(drawn));

        field.Show();

        CollectionAssert.AreEqual(drawn, Caps(field), "the same caps, not others that read alike");

        Click(field);
        Down(field, Key.LeftCtrl, Ctrl);
        Down(field, Key.F8, Ctrl);
        field.Show();

        Assert.AreEqual("Ctrl+F8", recording.Text);
        CollectionAssert.AreEqual(new[] { "Ctrl", "F8" }, Words(Caps(field)));
    }

    [TestMethod]
    public void AModifierPressedUnderAHeldCombinationAfterItsOwnCameUpBindsNothing()
    {
        var (started, recording, field) = Recording(held: "Ctrl+F9");

        Down(field, Key.LeftCtrl, Ctrl);
        Up(field, Key.LeftCtrl, KeyModifiers.None);
        Down(field, Key.LeftShift, Shift);
        Up(field, Key.F9, Shift);

        Assert.AreEqual(HeldCtrlF9, recording.WarningWords, "Ctrl+F9 was pressed, never Shift+F9 (G32, F5)");
        RefusedStillRecording(started, recording, field);
    }

    [TestMethod]
    public void ASecondClickWhileRecordingForgetsNoModifierTheFieldSawHeld()
    {
        var (started, recording, field) = Recording(held: "Ctrl+F9");

        Down(field, Key.LeftCtrl, Ctrl);
        Up(field, Key.LeftCtrl, KeyModifiers.None);
        Click(field);
        Up(field, Key.F9, KeyModifiers.None);

        Assert.AreEqual(HeldCtrlF9, recording.WarningWords, "never plain F9 (G32, F5)");
        RefusedStillRecording(started, recording, field);
    }

    [TestMethod]
    public void AModifierTappedBeforeTheKeyIsNoPartOfTheHeldCombinationNamed()
    {
        var (started, recording, field) = Recording(held: "Ctrl+F9");

        Down(field, Key.LeftCtrl, Ctrl);
        Down(field, Key.LeftShift, Ctrl | Shift);
        Up(field, Key.LeftShift, Ctrl);
        Up(field, Key.LeftCtrl, KeyModifiers.None);
        Up(field, Key.F9, KeyModifiers.None);

        Assert.AreEqual(HeldCtrlF9, recording.WarningWords, "the combination pressed, held by another program, is named (G32, G35)");
        RefusedStillRecording(started, recording, field);
    }

    [TestMethod]
    public void ItsOwnShortcutAnotherProgramTookWhileItRecordsIsLeftUnregisteredUntilChangedInSettings()
    {
        var (started, recording, field) = Recording();
        var screenshot = Shortcut.Parse("Ctrl+PrtScn").Value!;

        // Released for the recording, then taken by another program, which lets it go again before the recording ends.
        Down(field, Key.LeftCtrl, Ctrl);
        Up(field, Key.LeftCtrl, KeyModifiers.None);
        started.Seam.RefuseNext(ShortcutRefusal.HeldByAnotherProgram);
        Up(field, Key.PrintScreen, KeyModifiers.None);

        var sentence = "Ctrl+PrtScn is already used by another app. Press a different combination.";
        Assert.AreEqual(sentence, recording.WarningWords, "on the spot (G32)");
        Assert.AreEqual("Ctrl+PrtScn is used by another app, so Take a screenshot has no shortcut.", started.Tray.ToolTip, "it could not be registered (G33)");
        Assert.AreEqual(ShortcutAct.Screenshot, started.Shortcuts.FirstUnavailable, "Settings opens on its row (G33)");
        CollectionAssert.DoesNotContain(started.Seam.Registered.ToList(), screenshot, "left unregistered until it is changed in Settings (G33)");
    }

    [TestMethod]
    public void PrtScnPressedAfterItsModifiersIsRecordedThoughAnotherProgramHoldsPlainPrtScn()
    {
        var (started, recording, field) = Recording(held: "PrtScn");

        Down(field, Key.LeftCtrl, Ctrl);
        Down(field, Key.LeftAlt, Ctrl | Alt);
        Up(field, Key.PrintScreen, Ctrl | Alt);

        Assert.IsNull(recording.Warning, "a screenshot tool's PrtScn is no reason to refuse Ctrl+Alt+PrtScn (F5)");
        Assert.AreEqual("Ctrl+Alt+PrtScn", started.Settings.Current.Shortcuts.Screenshot);
        CollectionAssert.Contains(started.Seam.Registered.ToList(), Shortcut.Parse("Ctrl+Alt+PrtScn").Value!);
    }

    [TestMethod]
    public void AModifierTappedBeforeAPrtScnCombinationIsNoPartOfItThoughAnotherProgramHoldsPlainPrtScn()
    {
        var (started, recording, field) = Recording(held: "PrtScn");

        // Ctrl tapped, then Shift held for PrtScn, whose KeyDown Windows withholds: Shift+PrtScn was pressed (G32).
        Down(field, Key.LeftCtrl, Ctrl);
        Up(field, Key.LeftCtrl, KeyModifiers.None);
        Down(field, Key.LeftShift, Shift);
        Up(field, Key.PrintScreen, Shift);

        Assert.IsNull(recording.Warning, "a screenshot tool's PrtScn is no reason to refuse Shift+PrtScn (G32, F5)");
        Assert.AreEqual("Shift+PrtScn", started.Settings.Current.Shortcuts.Screenshot);
        CollectionAssert.Contains(started.Seam.Registered.ToList(), Shortcut.Parse("Shift+PrtScn").Value!);
    }

    [TestMethod]
    public void AModifierPressedWhilePrtScnIsHeldIsPartOfItsReadingThoughAnotherProgramHoldsTheCombinationWithoutIt()
    {
        var (started, recording, field) = Recording(held: "Alt+PrtScn");

        // Alt down, PrtScn down (withheld), Ctrl down, PrtScn up: held from Ctrl's press until PrtScn came up, Ctrl+Alt (G32).
        Down(field, Key.LeftAlt, Alt);
        Down(field, Key.LeftCtrl, Ctrl | Alt);
        Up(field, Key.PrintScreen, Ctrl | Alt);

        Assert.IsNull(recording.Warning, "Alt+PrtScn, which another program holds, is not the combination read (G32)");
        Assert.AreEqual("Ctrl+Alt+PrtScn", started.Settings.Current.Shortcuts.Screenshot);
        CollectionAssert.Contains(started.Seam.Registered.ToList(), Shortcut.Parse("Ctrl+Alt+PrtScn").Value!);
    }

    [TestMethod]
    public void EscAloneEndsTheRecordingReadAsNoPress()
    {
        var (started, recording, field) = Recording();

        Down(field, Key.Escape, KeyModifiers.None);
        Up(field, Key.Escape, KeyModifiers.None);

        Assert.IsNull(recording.Warning, "no refusal: Esc asked for no registration (G32, G35)");
        Unchanged(started, recording);
        Assert.IsFalse(started.Seam.Asked.Any(shortcut => shortcut.Text.Contains("Esc")), "never asked of the seam");
    }

    [TestMethod]
    public void TabWithOrWithoutShiftIsLeftToMoveOnReadAsNoPress()
    {
        var (started, recording, field) = Recording();

        foreach (var modifiers in new[] { KeyModifiers.None, Shift })
        {
            var tab = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Tab, KeyModifiers = modifiers };
            field.RaiseEvent(tab);
            Assert.IsFalse(tab.Handled, "left to the page, which moves the focus on, and so ends the recording (G32)");
            Up(field, Key.Tab, modifiers);
        }

        Assert.IsNull(recording.Warning, "no refusal (G32, G35)");
        Assert.AreEqual("Ctrl+PrtScn", recording.Text, "nothing bound");
        Assert.IsFalse(started.Seam.Asked.Any(shortcut => shortcut.Text.Contains("Tab")), "never asked of the seam");
    }

    [TestMethod]
    public void EscOrTabWhoseKeyDownAnotherProgramTookIsReadAsNoPressEscStillEndingTheRecording()
    {
        var (escStarted, escRecording, escField) = Recording(held: "Esc");
        Up(escField, Key.Escape, KeyModifiers.None);

        Assert.IsNull(escRecording.Warning, "Esc alone is no press, held or not (G32)");
        Unchanged(escStarted, escRecording);

        var (tabStarted, tabRecording, tabField) = Recording(held: "Tab");
        Up(tabField, Key.Tab, KeyModifiers.None);

        Assert.IsNull(tabRecording.Warning, "Tab is no press, held or not (G32)");
        Assert.AreEqual("Ctrl+PrtScn", tabRecording.Text, "nothing bound");
        Assert.IsFalse(tabStarted.Seam.Asked.Any(shortcut => shortcut.Text.Contains("Tab")), "never asked of the seam");
    }

    [TestMethod]
    public void AfterARefusalAPrtScnSeenOnlyComingUpIsTheRetryAndIsTaken()
    {
        var (started, recording, field) = Recording(held: "Ctrl+F9");
        Down(field, Key.LeftCtrl, Ctrl);
        Up(field, Key.F9, Ctrl);
        Up(field, Key.LeftCtrl, KeyModifiers.None);
        Assert.AreEqual(HeldCtrlF9, recording.WarningWords);

        Down(field, Key.LeftShift, Shift);
        Up(field, Key.PrintScreen, Shift);

        Assert.IsFalse(recording.IsRecording, "a combination taken ends the recording (G32)");
        Assert.IsNull(recording.WarningWords, "and clears the row's warning");
        Assert.AreEqual("Shift+PrtScn", started.Settings.Current.Shortcuts.Screenshot, "PrtScn read with the modifiers held from the last modifier's press until it came up (G32)");
        CollectionAssert.AreEquivalent(
            new[] { "Ctrl+Alt+Space", "Shift+PrtScn", "Ctrl+Shift+PrtScn", "Win+Alt+V" }.Select(text => Shortcut.Parse(text).Value!).ToList(),
            started.Seam.Registered.ToList(), "every shortcut due registered again, the new one among them");
    }

    [TestMethod]
    public void AKeyHeldDownAfterARefusalRepeatsNoPress()
    {
        var (started, recording, field) = Recording();

        Down(field, Key.LeftCtrl, Ctrl);
        Down(field, Key.LeftAlt, Ctrl | Alt);
        Down(field, Key.Space, Ctrl | Alt);
        Up(field, Key.LeftAlt, Ctrl);
        Up(field, Key.LeftCtrl, KeyModifiers.None);
        // Space still held: Windows repeats its KeyDown, now with no modifier.
        Down(field, Key.Space, KeyModifiers.None);
        Down(field, Key.Space, KeyModifiers.None);

        Assert.AreEqual("Open ImageStash already uses Ctrl+Alt+Space.", recording.WarningWords, "the next press is the retry, and a repeat is none (G32)");
        Assert.IsFalse(started.Seam.Asked.Any(shortcut => shortcut.Text == "Space"), "plain Space never judged");
        Up(field, Key.Space, KeyModifiers.None);
        RefusedStillRecording(started, recording, field);
    }

    [TestMethod]
    public void AfterARefusalTabAndShiftTabAreStillLeftToMoveOnAndNeverRead()
    {
        var (started, recording, field) = Recording(held: "Ctrl+F9");
        Up(field, Key.F9, Ctrl);
        Assert.IsTrue(recording.IsRecording);

        foreach (var modifiers in new[] { KeyModifiers.None, Shift })
        {
            var tab = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Tab, KeyModifiers = modifiers };
            field.RaiseEvent(tab);
            Assert.IsFalse(tab.Handled, "left to the page, which moves the focus on, and so ends the recording (G32)");
            Up(field, Key.Tab, modifiers);
        }

        Assert.IsFalse(started.Seam.Asked.Any(shortcut => shortcut.Text.Contains("Tab")), "never asked of the seam");
        Assert.AreEqual("Ctrl+PrtScn", recording.Text, "nothing bound");
    }

    [TestMethod]
    public void TheStopButtonShownAsAGlyphAloneNamesItsActionInItsTip()
    {
        var (_, _, field) = Recording();

        var stop = field.GetLogicalDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Stop recording a shortcut");

        Assert.AreEqual("Stop recording a shortcut", ToolTip.GetTip(stop), "a control shown as a glyph alone carries a tip naming its action");
    }

    [TestMethod]
    public void PlainPrtScnBindsCleanlyAfterARefusedChordAttempt()
    {
        var (started, recording, field) = Recording();

        // Attempt Ctrl+V (refused), release both keys, then release plain PrtScn (KeyUp only).
        Down(field, Key.LeftCtrl, Ctrl);
        Down(field, Key.V, Ctrl);
        Up(field, Key.V, Ctrl);
        Up(field, Key.LeftCtrl, KeyModifiers.None);
        Assert.IsTrue(recording.IsRecording, "still recording after refusal (G32)");
        Assert.IsNotNull(recording.WarningWords);

        Up(field, Key.PrintScreen, KeyModifiers.None);

        Assert.IsFalse(recording.IsRecording, "plain PrtScn binds cleanly after a refused chord (G32)");
        Assert.IsNull(recording.WarningWords);
        Assert.AreEqual("PrtScn", started.Settings.Current.Shortcuts.Screenshot);
        CollectionAssert.Contains(started.Seam.Registered.ToList(), Shortcut.Parse("PrtScn").Value!);
    }

    [TestMethod]
    public void PlainPrtScnBindsCleanlyAfterARefusedKeyUpAttemptAndWhenModifierReleasedBeforeKey()
    {
        var (started, recording, field) = Recording(held: "Ctrl+F9");

        // Refused KeyUp-only attempt followed by modifier release, then plain PrtScn.
        Down(field, Key.LeftCtrl, Ctrl);
        Up(field, Key.F9, Ctrl);
        Up(field, Key.LeftCtrl, KeyModifiers.None);
        Assert.AreEqual(HeldCtrlF9, recording.WarningWords);

        Up(field, Key.PrintScreen, KeyModifiers.None);

        Assert.IsFalse(recording.IsRecording);
        Assert.AreEqual("PrtScn", started.Settings.Current.Shortcuts.Screenshot);

        // Refused KeyDown attempt where modifier releases before the non-modifier key, then plain PrtScn.
        var (started2, recording2, field2) = Recording();
        Down(field2, Key.LeftCtrl, Ctrl);
        Down(field2, Key.V, Ctrl);
        Up(field2, Key.LeftCtrl, KeyModifiers.None);
        Up(field2, Key.V, KeyModifiers.None);
        Assert.IsTrue(recording2.IsRecording);

        Up(field2, Key.PrintScreen, KeyModifiers.None);

        Assert.IsFalse(recording2.IsRecording);
        Assert.AreEqual("PrtScn", started2.Settings.Current.Shortcuts.Screenshot);
    }

    [TestMethod]
    public void ModifiersLetGoBeforePrtScnWithoutAnInterveningAttemptStillJudgeTheChord()
    {
        var (started, recording, field) = Recording();

        Down(field, Key.LeftCtrl, Ctrl);
        Up(field, Key.LeftCtrl, KeyModifiers.None);
        Up(field, Key.PrintScreen, KeyModifiers.None);

        // Ctrl+PrtScn is the screenshot field's own shortcut (G32); with Alt instead it is refused as let go first.
        Assert.IsFalse(recording.IsRecording);
        Assert.AreEqual("Ctrl+PrtScn", started.Settings.Current.Shortcuts.Screenshot);

        var (started2, recording2, field2) = Recording();
        Down(field2, Key.LeftAlt, Alt);
        Up(field2, Key.LeftAlt, KeyModifiers.None);
        Up(field2, Key.PrintScreen, KeyModifiers.None);

        Assert.AreEqual("Alt+PrtScn wasn't recorded because a modifier came up first. Hold Ctrl, Alt or Shift until the key is up.", recording2.WarningWords);
        RefusedStillRecording(started2, recording2, field2);
    }

    [TestMethod]
    public void UnpressedNonPrtScnKeyUpStaysRecordingWhenFreeAndWarnsWhenExternallyHeld()
    {
        var (freeStarted, freeRecording, freeField) = Recording();

        // F8 was pressed before recording began; no external program holds Ctrl+F8.
        Up(freeField, Key.F8, Ctrl);

        Assert.IsTrue(freeRecording.IsRecording, "must not end recording or bind a key pressed before recording (G32)");
        Assert.IsNull(freeRecording.WarningWords);
        Assert.AreEqual("Ctrl+PrtScn", freeStarted.Settings.Current.Shortcuts.Screenshot);
        Assert.IsEmpty(freeStarted.Seam.Registered, "still suspended while recording");

        // When another program holds Ctrl+F8, the same KeyUp surfaces the conflict warning and stays recording.
        var (heldStarted, heldRecording, heldField) = Recording(held: "Ctrl+F8");
        Up(heldField, Key.F8, Ctrl);

        Assert.AreEqual("Ctrl+F8 is already used by another app. Press a different combination.", heldRecording.WarningWords);
        RefusedStillRecording(heldStarted, heldRecording, heldField);
    }

    [TestMethod]
    public void HeldEscapeCancelsRecordingAndSwallowsRepeatsUntilReleased()
    {
        var (started, recording, field) = Recording();

        var first = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, KeyModifiers = KeyModifiers.None };
        field.RaiseEvent(first);
        Assert.IsTrue(first.Handled, "initial Esc cancels recording and is handled (G32)");
        Assert.IsFalse(recording.IsRecording);

        var repeat1 = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, KeyModifiers = KeyModifiers.None };
        var repeat2 = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, KeyModifiers = KeyModifiers.None };
        field.RaiseEvent(repeat1);
        field.RaiseEvent(repeat2);
        Assert.IsTrue(repeat1.Handled, "held Esc repeat must not bubble to close SettingsWindow");
        Assert.IsTrue(repeat2.Handled, "subsequent held Esc repeats stay handled until KeyUp");
        Assert.IsFalse(recording.IsRecording);

        var up = new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Escape, KeyModifiers = KeyModifiers.None };
        field.RaiseEvent(up);
        Assert.IsTrue(up.Handled);

        // Once released, a fresh Esc press while idle bubbles normally so SettingsWindow can close.
        var fresh = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, KeyModifiers = KeyModifiers.None };
        field.RaiseEvent(fresh);
        Assert.IsFalse(fresh.Handled, "fresh Esc while idle bubbles to SettingsWindow");
        Unchanged(started, recording);
    }

    [TestMethod]
    public void HeldBindingKeyRepeatAfterRecordingEndsIsSwallowedWithoutRestartingRecording()
    {
        var (started, recording, field) = Recording();

        Down(field, Key.LeftCtrl, Ctrl);
        var bind = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space, KeyModifiers = Ctrl };
        field.RaiseEvent(bind);
        Assert.IsTrue(bind.Handled);
        Assert.IsFalse(recording.IsRecording);
        Assert.AreEqual("Ctrl+Space", started.Settings.Current.Shortcuts.Screenshot);

        Up(field, Key.LeftCtrl, KeyModifiers.None);
        // Space still held after Ctrl released: OS repeat must stay handled and never re-click the Button.
        var repeat = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space, KeyModifiers = KeyModifiers.None };
        field.RaiseEvent(repeat);
        Assert.IsTrue(repeat.Handled, "held binding key repeat is swallowed");
        Assert.IsFalse(recording.IsRecording, "must not restart recording");

        var up = new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Space, KeyModifiers = KeyModifiers.None };
        field.RaiseEvent(up);
        Assert.IsTrue(up.Handled);
        Assert.IsFalse(recording.IsRecording);
    }

    /// <summary>The screenshot field, recording after a click, over the default shortcuts with <paramref name="held"/> another program's.</summary>
    private static (StartedShortcuts Started, ShortcutRecording Recording, ShortcutField Field) Recording(string? held = null)
    {
        var started = held is null ? StartedShortcuts.Start() : StartedShortcuts.Start(held: Shortcut.Parse(held).Value!);
        var recording = started.Page().ShortcutField(ShortcutAct.Screenshot);
        var field = new ShortcutField(recording);
        Click(field);
        Assert.IsTrue(recording.IsRecording);
        return (started, recording, field);
    }

    /// <summary>
    /// After a refusal: the field still records, nothing is registered meanwhile, nothing bound or written; Esc then ends
    /// the recording with nothing changed, the four registered again and the refusal no longer said (G32).
    /// </summary>
    private static void RefusedStillRecording(StartedShortcuts started, ShortcutRecording recording, ShortcutField field)
    {
        Assert.IsTrue(recording.IsRecording, "the field still records: the next press is the retry (G32)");
        Assert.IsEmpty(started.Seam.Registered, "the four still released, so a retry of one of their combinations is refused, not run");
        Assert.AreEqual("Ctrl+PrtScn", started.Settings.Current.Shortcuts.Screenshot, "nothing written");

        Down(field, Key.Escape, KeyModifiers.None);
        Up(field, Key.Escape, KeyModifiers.None);

        Unchanged(started, recording);
        Assert.IsNull(recording.WarningWords, "the row says only what is still true");
    }

    private static void Unchanged(StartedShortcuts started, ShortcutRecording recording)
    {
        Assert.IsFalse(recording.IsRecording);
        Assert.AreEqual("Ctrl+PrtScn", recording.Text, "nothing bound");
        Assert.AreEqual("Ctrl+PrtScn", started.Settings.Current.Shortcuts.Screenshot, "nothing written");
        CollectionAssert.AreEquivalent(
            new[] { "Ctrl+Alt+Space", "Ctrl+PrtScn", "Ctrl+Shift+PrtScn", "Win+Alt+V" }.Select(text => Shortcut.Parse(text).Value!).ToList(),
            started.Seam.Registered.ToList(), "the four registered again, nothing else");
    }

    private static List<Border> Caps(ShortcutField field) =>
        field.GetLogicalDescendants().OfType<Border>().Where(cap => cap.Child is TextBlock && cap.Parent is StackPanel).ToList();

    private static List<string?> Words(List<Border> caps) => caps.Select(cap => ((TextBlock)cap.Child!).Text).ToList();

    private static void Click(ShortcutField field) => field.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Down(ShortcutField field, Key key, KeyModifiers modifiers) =>
        field.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers });

    private static void Up(ShortcutField field, Key key, KeyModifiers modifiers) =>
        field.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = key, KeyModifiers = modifiers });
}
