using System.Collections.Concurrent;
using System.Diagnostics;
using Avalonia.Threading;
using ImageStash.Seams;
using ImageStash.Windows.Seams;
using ImageStash.Windows.Tests.Support;

namespace ImageStash.Windows.Tests.Seams;

/// <summary>
/// F5, G33, S5, E3 on the real desktop: the open shortcut registered as a system hot key fires on the seam's own
/// thread at a real press, and not after it is released; a combination another program holds is refused as such and
/// leaves nothing registered; the layout judgement, under the layout in use, refuses a combination that types a
/// character and passes F5's.
/// </summary>
[TestClass]
public sealed class WindowsShortcutsTests
{
    private static readonly Shortcut Open = Shortcut.Parse("Ctrl+Alt+Space").Value!;
    private static readonly Shortcut ShiftA = Shortcut.Parse("Shift+A").Value!;

    [TestMethod]
    public void TheOpenShortcutFiresOnceOnTheSeamsOwnThreadWithinATenthOfASecond()
    {
        using var shortcuts = new WindowsShortcuts();
        using var pressed = new ManualResetEventSlim();
        var presses = 0;
        var onUiThread = true;
        var thread = Environment.CurrentManagedThreadId;

        var registered = shortcuts.Register(Open, () =>
        {
            Interlocked.Increment(ref presses);
            onUiThread = Dispatcher.UIThread.CheckAccess();
            thread = Environment.CurrentManagedThreadId;
            pressed.Set();
        });
        Assert.IsNull(registered, $"refused: {registered?.Kind}");
        var clock = Stopwatch.StartNew();
        TestHotKeys.Press(Open);

        Assert.IsTrue(pressed.Wait(TimeSpan.FromSeconds(5)), "the press did not fire");
        Assert.IsLessThan(100, clock.ElapsedMilliseconds, "fired within 100 ms of the press");
        Thread.Sleep(300);
        Assert.AreEqual(1, presses, "one press, one call");
        Assert.IsFalse(onUiThread);
        Assert.AreNotEqual(Environment.CurrentManagedThreadId, thread);
    }

    [TestMethod]
    public void AReleasedShortcutNoLongerFiresAndIsFreeForAnotherProgram()
    {
        using var shortcuts = new WindowsShortcuts();
        var presses = 0;
        Assert.IsNull(shortcuts.Register(Open, () => Interlocked.Increment(ref presses)));

        shortcuts.Release(Open);

        // The other program's hold proves the combination free, and it takes the press, which reaches no window.
        using var other = OtherProgramHoldingAHotKey.Start(Open);
        Assert.IsNotNull(other, "the released combination is free");
        TestHotKeys.Press(Open);
        Thread.Sleep(300);
        Assert.AreEqual(0, presses);
    }

    [TestMethod]
    public void ACombinationAnotherProgramHoldsIsRefusedAsHeldAndLeavesNothingRegistered()
    {
        using var shortcuts = new WindowsShortcuts();
        var presses = 0;
        var other = OtherProgramHoldingAHotKey.Start(Open);
        Assert.IsNotNull(other, "the check's holder took the combination");
        ShortcutRefusal? refused;
        try
        {
            refused = shortcuts.Register(Open, () => Interlocked.Increment(ref presses));
            TestHotKeys.Press(Open);
            Thread.Sleep(300);
        }
        finally
        {
            other.Dispose();
        }

        Assert.IsNotNull(refused);
        Assert.AreEqual(ShortcutRefusal.HeldByAnotherProgram, refused);
        Assert.AreEqual(0, presses);
        // Nothing of the check's process holds it: another holder can take it, and once that one ends the seam can.
        using (var again = OtherProgramHoldingAHotKey.Start(Open))
        {
            Assert.IsNotNull(again, "the refused registration left nothing registered");
        }

        Assert.IsNull(shortcuts.Register(Open, () => { }));
    }

    [TestMethod]
    public void AShortcutTheLayoutInUseComesToTypeIsReleasedWithinASecondAndReported()
    {
        var types = false;
        using var reports = new BlockingCollection<(Shortcut Shortcut, ShortcutRefusal Reason)>();
        using var shortcuts = new WindowsShortcuts((_, _) => Volatile.Read(ref types) ? ShortcutRefusal.TypesACharacter("@") : null);
        shortcuts.ListenForReleases((shortcut, reason) => reports.Add((shortcut, reason)));
        Assert.IsNull(shortcuts.Register(Open, () => { }));

        // As a switch of the foreground app's layout to one where the combination types a character.
        Volatile.Write(ref types, true);
        var clock = Stopwatch.StartNew();

        Assert.IsTrue(reports.TryTake(out var report, TimeSpan.FromSeconds(3)), "the seam reported no release");
        Assert.IsLessThan(1500, clock.ElapsedMilliseconds, "judged at least once a second (G33)");
        Assert.AreEqual((Open, ShortcutRefusal.TypesACharacter("@")), report, "reported with the character the judgment found");
        using var other = OtherProgramHoldingAHotKey.Start(Open);
        Assert.IsNotNull(other, "the hot key itself was released");
    }

    [TestMethod]
    public void APressTheLayoutInUseWouldTypeIsSwallowedAndTheShortcutReleased()
    {
        var types = false;
        using var judged = new AutoResetEvent(false);
        using var reports = new BlockingCollection<(Shortcut Shortcut, ShortcutRefusal Reason)>();
        using var shortcuts = new WindowsShortcuts((_, _) =>
        {
            var answer = Volatile.Read(ref types);
            judged.Set();
            return answer ? ShortcutRefusal.TypesACharacter("@") : null;
        });
        shortcuts.ListenForReleases((shortcut, reason) => reports.Add((shortcut, reason)));
        var presses = 0;
        Assert.IsNull(shortcuts.Register(Open, () => Interlocked.Increment(ref presses)));
        judged.WaitOne(0);

        // Just after a once-a-second sample, so the press, not the next sample, is what finds it.
        Assert.IsTrue(judged.WaitOne(TimeSpan.FromSeconds(3)), "no sample came");
        Volatile.Write(ref types, true);
        TestHotKeys.Press(Open);

        Assert.IsTrue(reports.TryTake(out var report, TimeSpan.FromSeconds(3)), "the seam reported no release");
        Assert.AreEqual((Open, ShortcutRefusal.TypesACharacter("@")), report, "reported with the character the judgment found");
        Thread.Sleep(300);
        Assert.AreEqual(0, presses, "the press is swallowed, not acted on (How G33 holds)");
    }

    [TestMethod]
    public void UnderTheLayoutInUseF5sShortcutsTypeNothingAndShiftAOrATypes()
    {
        var layout = WindowsShortcuts.ForegroundLayout();

        Assert.IsFalse(WindowsShortcuts.TypesACharacter(WindowsShortcuts.CombinationOf(Open), layout));
        Assert.IsFalse(WindowsShortcuts.TypesACharacter(WindowsShortcuts.CombinationOf(Shortcut.Parse("Ctrl+PrtScn").Value!), layout));
        Assert.IsFalse(WindowsShortcuts.TypesACharacter(WindowsShortcuts.CombinationOf(Shortcut.Parse("Ctrl+Shift+PrtScn").Value!), layout));
        Assert.IsFalse(WindowsShortcuts.TypesACharacter(WindowsShortcuts.CombinationOf(Shortcut.Parse("Win+Alt+V").Value!), layout));
        Assert.IsFalse(WindowsShortcuts.TypesACharacter(WindowsShortcuts.CombinationOf(Shortcut.Parse("Ctrl+A").Value!), layout), "a control character types nothing");
        Assert.IsTrue(WindowsShortcuts.TypesACharacter(WindowsShortcuts.CombinationOf(ShiftA), layout));
        Assert.IsTrue(WindowsShortcuts.TypesACharacter(WindowsShortcuts.CombinationOf(Shortcut.Parse("A").Value!), layout));
    }

    [TestMethod]
    public void UnderTheLayoutInUseEnterTabBackspaceAndEscTypeTheirOwnCharacterWhileCtrlsControlCodesTypeNothing()
    {
        var layout = WindowsShortcuts.ForegroundLayout();

        foreach (var text in new[] { "Enter", "Shift+Enter", "Back", "Shift+Back", "Tab", "Shift+Esc" })
        {
            Assert.IsTrue(WindowsShortcuts.TypesACharacter(WindowsShortcuts.CombinationOf(Shortcut.Parse(text).Value!), layout), $"{text} types its character in every program (G32)");
        }

        foreach (var text in new[] { "Ctrl+A", "Ctrl+Shift+A", "Ctrl+V" })
        {
            Assert.IsFalse(WindowsShortcuts.TypesACharacter(WindowsShortcuts.CombinationOf(Shortcut.Parse(text).Value!), layout), $"{text} yields the code Ctrl makes of its key");
        }
    }

    [TestMethod]
    public void UnderTheLayoutInUseTheWindowsKeyWithAltTypesNothingWhileAltOrTheWindowsKeyAloneTypes()
    {
        var layout = WindowsShortcuts.ForegroundLayout();

        foreach (var text in new[] { "Win+Alt+V", "Win+Alt+Shift+V", "Win+Alt+Enter" })
        {
            Assert.IsFalse(WindowsShortcuts.TypesACharacter(WindowsShortcuts.CombinationOf(Shortcut.Parse(text).Value!), layout), $"{text} is a system keystroke, typing no text (S5)");
        }

        foreach (var text in new[] { "Alt+V", "Alt+Enter", "Win+V" })
        {
            Assert.IsTrue(WindowsShortcuts.TypesACharacter(WindowsShortcuts.CombinationOf(Shortcut.Parse(text).Value!), layout), $"{text} types its character");
        }
    }

    [TestMethod]
    public void TheCharacterACombinationTypesCrossesTheSeamWithItsReasonAndADeadKeysNever()
    {
        // As TheWindowsKeyWithAltAndCtrlIsJudgedByItsTranslation, the translations an AltGr layout gives are supplied.
        var withCtrl = WindowsShortcuts.CombinationOf(Shortcut.Parse("Ctrl+Alt+Q").Value!).Modifiers;

        Assert.AreEqual(ShortcutRefusal.TypesACharacter("@"), WindowsShortcuts.Typing(withCtrl, 1, "@"), "the character the translation yields");
        Assert.AreEqual(ShortcutRefusal.TypesACharacter(null), WindowsShortcuts.Typing(withCtrl, -1, "^"), "a dead key types, and names no character");
        Assert.IsNull(WindowsShortcuts.Typing(withCtrl, 1, "\u0011"), "the code Ctrl makes of its key types nothing");
        var shiftA = WindowsShortcuts.Typing(WindowsShortcuts.CombinationOf(ShiftA), WindowsShortcuts.ForegroundLayout());
        Assert.AreEqual(ShortcutRefusalKind.TypesACharacter, shiftA?.Kind, "under the layout in use");
        Assert.IsFalse(string.IsNullOrWhiteSpace(shiftA!.Character), "with the letter it types");
    }

    [TestMethod]
    public void TheWindowsKeyWithAltAndCtrlIsJudgedByItsTranslation()
    {
        // A check loads no keyboard layout of its own, the layouts being the signed-in user's: so the translations an
        // AltGr layout gives, where Ctrl with Alt types, are supplied, as the German layout's '@' for Ctrl+Alt+Q.
        var withCtrl = WindowsShortcuts.CombinationOf(Shortcut.Parse("Ctrl+Win+Alt+Q").Value!).Modifiers;
        var withoutCtrl = WindowsShortcuts.CombinationOf(Shortcut.Parse("Win+Alt+Q").Value!).Modifiers;

        Assert.IsTrue(WindowsShortcuts.TypesACharacter(withCtrl, 1, "@"), "a character");
        Assert.IsTrue(WindowsShortcuts.TypesACharacter(withCtrl, -1, "^"), "a dead key");
        Assert.IsTrue(WindowsShortcuts.TypesACharacter(WindowsShortcuts.CombinationOf(Shortcut.Parse("Ctrl+Win+Alt+Shift+Q").Value!).Modifiers, 1, "@"), "a character, Shift held too");
        Assert.IsFalse(WindowsShortcuts.TypesACharacter(withCtrl, 0, ""), "no translation");
        Assert.IsFalse(WindowsShortcuts.TypesACharacter(withCtrl, 1, "\u0011"), "the code Ctrl makes of its key");
        Assert.IsFalse(WindowsShortcuts.TypesACharacter(withoutCtrl, 1, "@"), "without Ctrl, a character");
        Assert.IsFalse(WindowsShortcuts.TypesACharacter(withoutCtrl, -1, "^"), "without Ctrl, a dead key");
        Assert.IsFalse(WindowsShortcuts.TypesACharacter(WindowsShortcuts.CombinationOf(Shortcut.Parse("Shift+F9").Value!).Modifiers, 0, "q"), "only the characters the translation counts");
    }

    [TestMethod]
    public void EnterOrBackspaceAloneIsRefusedAtRegistrationAndLeftFree()
    {
        using var shortcuts = new WindowsShortcuts();

        foreach (var shortcut in new[] { Shortcut.Parse("Enter").Value!, Shortcut.Parse("Back").Value! })
        {
            var refused = shortcuts.Register(shortcut, () => { });

            Assert.IsNotNull(refused, $"{shortcut.Text} registered as a global hot key");
            Assert.AreEqual(ShortcutRefusalKind.TypesACharacter, refused!.Kind);
            using var other = OtherProgramHoldingAHotKey.Start(shortcut);
            Assert.IsNotNull(other, $"{shortcut.Text} was left free");
        }
    }

    [TestMethod]
    public void TheScreenshotShortcutIsRegisteredAsPrintScreenWithControl()
    {
        var combination = WindowsShortcuts.CombinationOf(Shortcut.Parse("Ctrl+PrtScn").Value!);

        // VK_SNAPSHOT is the key Avalonia.Win32 maps Key.PrintScreen to.
        Assert.AreEqual((0x2u, 0x2Cu), (combination.Modifiers, combination.Key), "MOD_CONTROL and VK_SNAPSHOT (F5)");
    }

    [TestMethod]
    public void ACombinationThatTypesACharacterIsRefusedAtRegistrationAndLeftUnregistered()
    {
        using var shortcuts = new WindowsShortcuts();

        var refused = shortcuts.Register(ShiftA, () => { });

        Assert.IsNotNull(refused);
        Assert.AreEqual(ShortcutRefusalKind.TypesACharacter, refused!.Kind);
        using var other = OtherProgramHoldingAHotKey.Start(ShiftA);
        Assert.IsNotNull(other, "Shift+A was left free");
    }

    [TestMethod]
    public void AKeyWindowsHasNoCodeForIsRefusedNamingTheKey()
    {
        using var shortcuts = new WindowsShortcuts();

        var refused = shortcuts.Register(Shortcut.Parse("Ctrl+FnLeftArrow").Value!, () => { });

        Assert.IsNotNull(refused);
        Assert.AreEqual(ShortcutRefusal.NotAKey(Avalonia.Input.Key.FnLeftArrow), refused);
    }

    [TestMethod]
    public void ForegroundLayoutResolvesFocusedChildThenHostedCoreWindowThenForegroundThread()
    {
        const nint frame = 0x1000, child = 0x2000, unrelated = 0x3000;
        const uint frameTid = 101, childTid = 202, hostedTid = 303;
        const nint frameLayout = 0x04090409, childLayout = 0x04070407, hostedLayout = 0x040C040C;

        // 1. GetGUIThreadInfo(0) focused child within foreground wins.
        var focusedChildProbes = new WindowsShortcuts.LayoutProbes
        {
            GetForegroundWindow = () => frame,
            GetWindowThreadProcessId = w => w == child ? childTid : w == frame ? frameTid : 0u,
            GetFocusedWindow = () => child,
            GetRootAncestor = w => w == child ? frame : w,
            FindHostedWindow = _ => new HostedWindow(0x4000, hostedTid, 900),
            GetKeyboardLayout = tid => tid == childTid ? childLayout : tid == hostedTid ? hostedLayout : frameLayout,
        };
        Assert.AreEqual(childLayout, WindowsShortcuts.SampleForegroundLayout(focusedChildProbes));

        // 2. When focus is the host frame itself (or null/outside foreground), ApplicationFrameHost's hosted CoreWindow wins.
        foreach (var focus in new nint?[] { frame, null, unrelated })
        {
            var hostedProbes = new WindowsShortcuts.LayoutProbes
            {
                GetForegroundWindow = () => frame,
                GetWindowThreadProcessId = w => w == frame ? frameTid : 0u,
                GetFocusedWindow = () => focus,
                GetRootAncestor = w => w,
                FindHostedWindow = w => w == frame ? new HostedWindow(0x4000, hostedTid, 900) : null,
                GetKeyboardLayout = tid => tid == hostedTid ? hostedLayout : frameLayout,
            };
            Assert.AreEqual(hostedLayout, WindowsShortcuts.SampleForegroundLayout(hostedProbes));
        }

        // 3. When no hosted CoreWindow exists, falls back to the foreground window's own thread.
        var fallbackProbes = new WindowsShortcuts.LayoutProbes
        {
            GetForegroundWindow = () => frame,
            GetWindowThreadProcessId = w => w == frame ? frameTid : 0u,
            GetFocusedWindow = () => null,
            FindHostedWindow = _ => null,
            GetKeyboardLayout = tid => tid == frameTid ? frameLayout : 0,
        };
        Assert.AreEqual(frameLayout, WindowsShortcuts.SampleForegroundLayout(fallbackProbes));
    }

    [TestMethod]
    public void TransientNullForegroundSkipsJudgeAllSwallowsFireAndJudgesRegisterAgainstDefaultLayout()
    {
        const nint defaultHkl = 0x04090409, typingHkl = 0x04070407, threadFallbackHkl = 0x04100410, validWindow = 0x1000;
        const uint validTid = 101;
        nint foreground = 0, activeHkl = defaultHkl;
        uint tid = 0;
        var seenLayouts = new List<nint>();
        var releases = new List<(Shortcut Shortcut, ShortcutRefusal Reason)>();
        var presses = 0;

        // When SPI_GETDEFAULTINPUTLANG returns 0, DefaultLayout falls back to GetKeyboardLayout(0).
        Assert.AreEqual(threadFallbackHkl, WindowsShortcuts.DefaultLayout(new WindowsShortcuts.LayoutProbes
        {
            GetDefaultInputLang = () => 0,
            GetKeyboardLayout = t => t == 0 ? threadFallbackHkl : 0,
        }));

        var probes = new WindowsShortcuts.LayoutProbes
        {
            GetForegroundWindow = () => Volatile.Read(ref foreground),
            GetWindowThreadProcessId = _ => Volatile.Read(ref tid),
            GetFocusedWindow = () => null,
            FindHostedWindow = _ => null,
            GetKeyboardLayout = t => t == 0 ? threadFallbackHkl : Volatile.Read(ref activeHkl),
            GetDefaultInputLang = () => defaultHkl,
            CapsLockOn = () => false,
            Typing = (_, layout, _) =>
            {
                seenLayouts.Add(layout);
                return layout == typingHkl ? ShortcutRefusal.TypesACharacter("@") : null;
            },
            RegisterHotKey = (_, _, _) => (true, 0),
            UnregisterHotKey = _ => { },
            DisableTimer = true,
        };

        using var shortcuts = new WindowsShortcuts(probes);
        shortcuts.ListenForReleases((shortcut, reason) => releases.Add((shortcut, reason)));

        // Register during null-foreground transition judges synchronously against SPI_GETDEFAULTINPUTLANG.
        Assert.IsNull(shortcuts.Register(Open, () => Interlocked.Increment(ref presses)));
        CollectionAssert.AreEqual(new[] { defaultHkl }, seenLayouts);

        // JudgeAll during null-foreground (hwnd == 0) and dead-window (tid == 0) skips unregistration.
        seenLayouts.Clear();
        shortcuts.JudgeAllNow();
        Volatile.Write(ref foreground, validWindow);
        Volatile.Write(ref tid, 0u);
        shortcuts.JudgeAllNow();
        Assert.IsEmpty(seenLayouts, "indeterminate samples never judge or release");
        Assert.IsEmpty(releases);

        // Fire during null-foreground swallows the press once without firing Pressed() or releasing.
        Volatile.Write(ref foreground, 0);
        shortcuts.FireNow(Open);
        Assert.AreEqual(0, presses, "swallowed once during indeterminate focus transition (G33)");
        Assert.IsEmpty(releases, "not released on indeterminate sample");

        // Recovery on valid sample: fires when non-typing, then releases when layout comes to type.
        Volatile.Write(ref foreground, validWindow);
        Volatile.Write(ref tid, validTid);
        shortcuts.FireNow(Open);
        Assert.AreEqual(1, presses, "fires normally once foreground layout is valid");
        Volatile.Write(ref activeHkl, typingHkl);
        shortcuts.JudgeAllNow();
        Assert.HasCount(1, releases);
        Assert.AreEqual((Open, ShortcutRefusal.TypesACharacter("@")), releases[0]);
    }

    [TestMethod]
    public void ConsoleZeroHklThreadResolvesNonZeroDefaultLayoutInRegisterJudgeAndFire()
    {
        const nint consoleWindow = 0x5000, systemDefaultHkl = 0x04070407;
        const uint consoleTid = 505;
        var seenLayouts = new List<nint>();
        var typesOnDefault = false;
        var presses = 0;
        var releases = new List<Shortcut>();

        var probes = new WindowsShortcuts.LayoutProbes
        {
            GetForegroundWindow = () => consoleWindow,
            GetWindowThreadProcessId = w => w == consoleWindow ? consoleTid : 0u,
            GetFocusedWindow = () => null,
            FindHostedWindow = _ => null,
            GetKeyboardLayout = t => t == consoleTid ? 0 : 0x04090409,
            GetDefaultInputLang = () => systemDefaultHkl,
            CapsLockOn = () => false,
            Typing = (_, layout, _) =>
            {
                seenLayouts.Add(layout);
                return Volatile.Read(ref typesOnDefault) ? ShortcutRefusal.TypesACharacter("@") : null;
            },
            RegisterHotKey = (_, _, _) => (true, 0),
            UnregisterHotKey = _ => { },
            DisableTimer = true,
        };

        Assert.AreEqual(systemDefaultHkl, WindowsShortcuts.SampleForegroundLayout(probes), "console 0 HKL resolves SPI_GETDEFAULTINPUTLANG");
        using var shortcuts = new WindowsShortcuts(probes);
        shortcuts.ListenForReleases((shortcut, _) => releases.Add(shortcut));

        Assert.IsNull(shortcuts.Register(Open, () => Interlocked.Increment(ref presses)));
        shortcuts.FireNow(Open);
        Assert.AreEqual(1, presses);
        Volatile.Write(ref typesOnDefault, true);
        shortcuts.FireNow(Open);
        Assert.AreEqual(1, presses, "swallowed when default layout types");
        Assert.HasCount(1, releases);
        Assert.IsTrue(seenLayouts.All(layout => layout == systemDefaultHkl), "never passed 0 HKL to typing judgment");
    }

    [TestMethod]
    public void CtrlEnterIsRefusedAsTypingWhileCtrlACtrlVCtrlJAndWinAltEnterStayNonTyping()
    {
        var layout = WindowsShortcuts.ForegroundLayout();
        var ctrlEnter = WindowsShortcuts.CombinationOf(Shortcut.Parse("Ctrl+Enter").Value!);
        Assert.IsTrue(WindowsShortcuts.TypesACharacter(ctrlEnter, layout), "Ctrl+Enter types a newline in edit controls (G32, G33)");
        Assert.AreEqual(ShortcutRefusalKind.TypesACharacter, WindowsShortcuts.Typing(ctrlEnter, layout)?.Kind);
        foreach (var text in new[] { "Ctrl+A", "Ctrl+V", "Ctrl+J", "Ctrl+M", "Win+Alt+Enter" })
        {
            Assert.IsFalse(WindowsShortcuts.TypesACharacter(WindowsShortcuts.CombinationOf(Shortcut.Parse(text).Value!), layout), $"{text} must remain non-typing");
        }
    }

    [TestMethod]
    public void CapsLockToggleChangesTypingJudgmentAcrossRegisterJudgeAllAndFireAtTheSameLayout()
    {
        // Real Win32 ToUnicodeEx check: VK_CAPITAL toggle bit (state[0x14] = 0x01) flips Shift+A between "A" and "a".
        var liveLayout = WindowsShortcuts.ForegroundLayout();
        var shiftACombo = WindowsShortcuts.CombinationOf(ShiftA);
        var withoutCaps = WindowsShortcuts.Typing(shiftACombo, liveLayout, capsLock: false);
        var withCaps = WindowsShortcuts.Typing(shiftACombo, liveLayout, capsLock: true);
        Assert.AreEqual(ShortcutRefusalKind.TypesACharacter, withoutCaps?.Kind);
        Assert.AreEqual(ShortcutRefusalKind.TypesACharacter, withCaps?.Kind);
        Assert.AreNotEqual(withoutCaps!.Character, withCaps!.Character, "VK_CAPITAL toggle bit reaches ToUnicodeEx");

        // Seam lifecycle at a constant HKL: toggling Caps Lock changes Register, JudgeAll, and Fire.
        const nint sameHkl = 0x04090409;
        var capsOn = true;
        var presses = 0;
        var releases = new List<(Shortcut Shortcut, ShortcutRefusal Reason)>();
        var probes = new WindowsShortcuts.LayoutProbes
        {
            GetForegroundWindow = () => 0x1000,
            GetWindowThreadProcessId = _ => 101u,
            GetFocusedWindow = () => null,
            FindHostedWindow = _ => null,
            GetKeyboardLayout = _ => sameHkl,
            CapsLockOn = () => Volatile.Read(ref capsOn),
            Typing = (_, _, caps) => caps ? ShortcutRefusal.TypesACharacter("£") : null,
            RegisterHotKey = (_, _, _) => (true, 0),
            UnregisterHotKey = _ => { },
            DisableTimer = true,
        };

        using var shortcuts = new WindowsShortcuts(probes);
        shortcuts.ListenForReleases((shortcut, reason) => releases.Add((shortcut, reason)));
        Assert.AreEqual(ShortcutRefusal.TypesACharacter("£"), shortcuts.Register(Open, () => Interlocked.Increment(ref presses)));

        Volatile.Write(ref capsOn, false);
        Assert.IsNull(shortcuts.Register(Open, () => Interlocked.Increment(ref presses)));
        Volatile.Write(ref capsOn, true);
        shortcuts.JudgeAllNow();
        Assert.HasCount(1, releases);
        Assert.AreEqual((Open, ShortcutRefusal.TypesACharacter("£")), releases[0]);

        Volatile.Write(ref capsOn, false);
        Assert.IsNull(shortcuts.Register(Open, () => Interlocked.Increment(ref presses)));
        Volatile.Write(ref capsOn, true);
        shortcuts.FireNow(Open);
        Assert.AreEqual(0, presses, "Fire checks VK_CAPITAL before acting");
        Assert.HasCount(2, releases);
    }
}
