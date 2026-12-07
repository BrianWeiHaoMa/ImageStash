using ImageStash.Seams;
using ImageStash.Windows.Seams;

namespace ImageStash.Windows.Tests.Seams;

/// <summary>
/// Target identity validation in <see cref="WindowsTarget.Confirm"/> and pre-<c>SendInput</c> guards in
/// <see cref="WindowsTarget.ActivateAndPaste"/> (G8, E6, N3, R6, S14): recycled HWND rejection, <c>VK_CONTROL</c> /
/// <c>VK_V</c> release waits, and zero <c>SendInput</c> when the target closes, changes identity, minimizes, loses
/// foreground (including UIPI early exit), or loses clipboard ownership during the wait.
/// </summary>
[TestClass]
public sealed class WindowsTargetPasteGuardTests
{
    private const nint TargetWindow = 0x1001;
    private const nint OtherWindow = 0x1002;
    private const int VkControl = 0x11;
    private const int VkLControl = 0xA2;
    private const int VkV = 0x56;
    private const int VkMenu = 0x12;

    [TestMethod]
    public void ConfirmRejectsRecycledHwndWhenProcessThreadOrStartTimeDiffersAndAcceptsMatchingOrUnstamped()
    {
        var current = new TargetIdentity(ProcessId: 100, ThreadId: 200, ProcessStartTime: 999_000);
        using var seam = new WindowsTarget(
            _ => 0x2000,
            new WindowsTarget.TargetProbes
            {
                IsWindow = hwnd => hwnd == TargetWindow,
                IdentityOf = hwnd => hwnd == TargetWindow ? current : null,
            },
            startHook: false);

        var matching = new PasteTarget(TargetWindow, "Slack") { Identity = new TargetIdentity(100, 200, 999_000) };
        var wrongPid = new PasteTarget(TargetWindow, "Slack") { Identity = new TargetIdentity(101, 200, 999_000) };
        var wrongTid = new PasteTarget(TargetWindow, "Slack") { Identity = new TargetIdentity(100, 201, 999_000) };
        var wrongStart = new PasteTarget(TargetWindow, "Slack") { Identity = new TargetIdentity(100, 200, 888_000) };
        var unstamped = new PasteTarget(TargetWindow, "Slack");

        Assert.IsTrue(seam.Confirm(matching).Succeeded);
        Assert.IsTrue(seam.Confirm(unstamped).Succeeded, "plain new PasteTarget(handle, appName) callers stay compatible");
        Assert.AreEqual(PasteTargetReasons.Gone, seam.Confirm(wrongPid).Failure?.Reason);
        Assert.AreEqual(PasteTargetReasons.Gone, seam.Confirm(wrongTid).Failure?.Reason);
        Assert.AreEqual(PasteTargetReasons.Gone, seam.Confirm(wrongStart).Failure?.Reason);
    }

    [TestMethod]
    public async Task ActivateAndPasteWaitsForHeldLeftCtrlAndVAndRefusesPastBoundWithZeroSendInput()
    {
        foreach (var heldKey in new[] { VkControl, VkLControl, VkV })
        {
            var sent = 0;
            using var seam = new WindowsTarget(
                _ => 0x2000,
                new WindowsTarget.TargetProbes
                {
                    IsWindow = _ => true,
                    IsIconic = _ => false,
                    GetForegroundWindow = () => TargetWindow,
                    SetForegroundWindow = _ => true,
                    IsKeyDown = key => key == heldKey,
                    IdentityOf = _ => new TargetIdentity(100, 200, 999_000),
                    SendPasteCount = count => { sent += count; return (uint)count; },
                },
                startHook: false);

            var target = new PasteTarget(TargetWindow, "Slack") { Identity = new TargetIdentity(100, 200, 999_000) };
            var outcome = await seam.ActivateAndPaste(target, TimeSpan.FromMilliseconds(80));

            Assert.AreEqual(PasteTargetReasons.KeyHeld, outcome.Failure?.Reason, $"held key 0x{heldKey:X}");
            Assert.AreEqual(0, sent, $"zero SendInput while key 0x{heldKey:X} is held");
        }
    }

    [TestMethod]
    public async Task ActivateAndPasteAbortsWithZeroSendInputWhenTargetClosesMinimizesLosesFocusChangesIdentityOrClipboardReplaced()
    {
        var scenarios = new (string Name, string ExpectedReason, Action<GuardState> Mutate)[]
        {
            ("closed", PasteTargetReasons.Gone, s => s.WindowExists = false),
            ("identity-changed", PasteTargetReasons.Gone, s => s.Identity = new TargetIdentity(999, 200, 999_000)),
            ("minimized", PasteTargetReasons.NotBroughtToFront, s => s.Iconic = true),
            ("focus-lost-and-uipi-keys-up", PasteTargetReasons.NotBroughtToFront, s => { s.Foreground = OtherWindow; s.AltHeld = false; }),
            ("clipboard-replaced", PasteTargetReasons.ClipboardReplaced, s => s.ClipboardHeld = false),
        };

        foreach (var (name, expectedReason, mutate) in scenarios)
        {
            var state = new GuardState();
            var polls = 0;
            using var seam = new WindowsTarget(
                _ => 0x2000,
                new WindowsTarget.TargetProbes
                {
                    IsWindow = _ => state.WindowExists,
                    IsIconic = _ => state.Iconic,
                    GetForegroundWindow = () => state.Foreground,
                    SetForegroundWindow = _ => true,
                    IsKeyDown = key =>
                    {
                        if (key == VkMenu && polls++ == 1)
                        {
                            mutate(state);
                        }

                        return key == VkMenu && state.AltHeld;
                    },
                    IdentityOf = _ => state.Identity,
                    SendPasteCount = count => { state.Sent += count; return (uint)count; },
                },
                startHook: false);

            var target = new PasteTarget(TargetWindow, "Slack") { Identity = new TargetIdentity(100, 200, 999_000) };
            var outcome = await seam.ActivateAndPaste(target, TimeSpan.FromMilliseconds(300), () => state.ClipboardHeld);

            Assert.AreEqual(expectedReason, outcome.Failure?.Reason, name);
            Assert.AreEqual(0, state.Sent, $"zero SendInput for {name}");
        }
    }

    private sealed class GuardState
    {
        public bool WindowExists { get; set; } = true;
        public bool Iconic { get; set; }
        public nint Foreground { get; set; } = TargetWindow;
        public bool AltHeld { get; set; } = true;
        public bool ClipboardHeld { get; set; } = true;
        public TargetIdentity Identity { get; set; } = new(100, 200, 999_000);
        public int Sent { get; set; }
    }
}
