using System.Runtime.CompilerServices;
using Avalonia;
using ImageStash.Seams;

namespace ImageStash.Window;

/// <summary>
/// Which stack a notification stands in (G16, F4), the one home every raiser asks: the tray's, for the primary display or
/// none given; else that display's own, opened the first time one is asked for and kept for the run, so a display has one
/// stack and one notifications window whoever raised into it, the paste fallback and the captures alike. Each stack opened
/// here is made by <see cref="Notices.Beside"/>, lasting as the tray's do and sharing its history of acts, so the next
/// notification of an action takes a failure's place from any stack (<see cref="SameActionStacks"/>). Used on the UI thread.
/// </summary>
public sealed class NotificationStacks
{
    private readonly List<Entry> elsewhere = [];
    private readonly List<Notices> all;
    private readonly List<Notices> retiring = [];
    private readonly ConditionalWeakTable<Notices, Notices> redirected = [];
    private readonly Func<IReadOnlyList<Display>>? liveDisplays;
    private IReadOnlyList<Display>? lastKnownDisplays;

    /// <param name="tray">The notifications above the tray.</param>
    /// <param name="liveDisplays">Live displays queried when opening a secondary stack, preventing stale snapshots of unplugged monitors from creating orphaned stacks.</param>
    public NotificationStacks(Notices tray, Func<IReadOnlyList<Display>>? liveDisplays = null)
    {
        Tray = tray;
        this.liveDisplays = liveDisplays;
        all = [tray];
        tray.Changed += RaiseChanged;
        tray.FinishAnswered += RaiseFinishAnswered;
        tray.UndoAnswered += RaiseUndoAnswered;
    }

    /// <summary>The notifications above the tray, on the primary display.</summary>
    public Notices Tray { get; }

    /// <summary>Every active stack (plus any retiring stack still draining in-flight callbacks), the tray's first.</summary>
    public IReadOnlyList<Notices> All => all;

    /// <summary>
    /// Raised, on the raising thread, with a stack just opened for a display other than the primary and that display,
    /// before anything is raised into it: drawn in a window of its own and followed by the stash window, as the tray's is.
    /// </summary>
    public event Action<Notices, Display>? Opened;

    /// <summary>Raised when a secondary display's stack is retired after its display vanished or became primary.</summary>
    public event Action<Notices>? Closed;

    /// <summary>Raised after every change of the notifications showing in any stack, one opened since included.</summary>
    public event Action? Changed;

    /// <summary>Raised once a leaving callback on any stack has answered, for a wait to read <see cref="Finishing"/> again.</summary>
    public event Action? FinishAnswered;

    /// <summary>Raised once an Undo callback on any stack has answered, for a wait to read <see cref="RunningUndo"/> again.</summary>
    public event Action? UndoAnswered;

    /// <summary>Whether any stack (including a retiring one still draining) has a leaving callback still running.</summary>
    public bool Finishing => all.Any(stack => stack.Finishing);

    /// <summary>Whether any stack (including a retiring one still draining) has an Undo callback still running.</summary>
    public bool RunningUndo => all.Any(stack => stack.RunningUndo);

    /// <summary>The tray's stack, or, when <paramref name="display"/> is another display, that display's own, found by display identity when available else bounds.</summary>
    public Notices On(Display? display)
    {
        if (display is not { IsPrimary: false } other)
        {
            return Tray;
        }

        if ((liveDisplays?.Invoke() ?? lastKnownDisplays) is { Count: > 0 } known)
        {
            if (Summon.StillShown(other, known) is not { } live)
            {
                return Tray;
            }

            other = live;
        }

        var existing = elsewhere.FirstOrDefault(entry => Summon.SameDisplay(entry.Display, other));
        if (existing is not null)
        {
            existing.Display = other;
            return existing.Stack;
        }

        var stack = Tray.Beside();
        elsewhere.Add(new Entry(stack, other));
        all.Add(stack);
        stack.Changed += RaiseChanged;
        stack.FinishAnswered += RaiseFinishAnswered;
        stack.UndoAnswered += RaiseUndoAnswered;
        Opened?.Invoke(stack, other);
        return stack;
    }

    /// <summary>The current display for <paramref name="stack"/> when it is a live secondary stack; null for <see cref="Tray"/> or a retired stack.</summary>
    public Display? DisplayOf(Notices stack) =>
        elsewhere.FirstOrDefault(entry => ReferenceEquals(entry.Stack, stack))?.Display;

    /// <summary>The surviving stack for <paramref name="stack"/>: itself while live, or the stack it was re-homed into once retired.</summary>
    public Notices Live(Notices stack)
    {
        while (redirected.TryGetValue(stack, out var target))
        {
            stack = target;
        }

        return stack;
    }

    /// <summary>
    /// Updates secondary stacks after a display topology change (rearrangement, scaling change, unplug, or primary switch):
    /// updates surviving secondary displays in place, re-homes live notices from vanished displays to <see cref="Tray"/>
    /// with deadlines and once-only callbacks intact, routes late failures to <see cref="Tray"/>, and keeps retiring stacks
    /// in wait accounting until any in-flight Undo/Finishing callbacks drain before detaching them from <see cref="SameActionStacks"/> (E1, G16).
    /// </summary>
    public void Reconcile(IReadOnlyList<Display> displays)
    {
        lastKnownDisplays = displays;
        foreach (var entry in elsewhere.ToList())
        {
            if (Summon.StillShown(entry.Display, displays) is { } current)
            {
                entry.Display = current;
                continue;
            }

            elsewhere.Remove(entry);
            var retired = entry.Stack;
            redirected.AddOrUpdate(retired, Tray);
            retired.RedirectFailuresTo(Tray);
            retired.TransferShownTo(Tray);
            Closed?.Invoke(retired);

            if (retired.Finishing || retired.RunningUndo)
            {
                retiring.Add(retired);
            }
            else
            {
                FinishRetiring(retired);
            }
        }
    }

    private void FinishRetiring(Notices retired)
    {
        retiring.Remove(retired);
        all.Remove(retired);
        retired.Changed -= RaiseChanged;
        retired.FinishAnswered -= RaiseFinishAnswered;
        retired.UndoAnswered -= RaiseUndoAnswered;
        retired.DetachFromSameAction();
    }

    private void DrainRetiring()
    {
        foreach (var stack in retiring.Where(s => !s.Finishing && !s.RunningUndo).ToList())
        {
            FinishRetiring(stack);
        }
    }

    private void RaiseChanged() => Changed?.Invoke();

    private void RaiseFinishAnswered()
    {
        DrainRetiring();
        FinishAnswered?.Invoke();
    }

    private void RaiseUndoAnswered()
    {
        DrainRetiring();
        UndoAnswered?.Invoke();
    }

    private sealed class Entry(Notices stack, Display display)
    {
        public Notices Stack { get; } = stack;

        public Display Display { get; set; } = display;
    }
}
