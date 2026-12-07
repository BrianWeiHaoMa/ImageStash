using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Threading;
using ImageStash.Seams;
using ImageStash.Look;

namespace ImageStash.Window;

/// <summary>
/// The notifications above the tray (G16, F4): ImageStash's own small window, shown through the Quiet-windows seam so
/// it never takes focus, topmost and without a taskbar button, above the tray icon on the primary display, or above
/// that display's bottom-right corner, wholly on screen and sized to its cards; or, made for the notifications that
/// stand <paramref name="on"/> another display (G8's paste that could not be made), the same window above that
/// display's bottom-right working-area corner. Each card is a notice of
/// <paramref name="notifications"/>, drawn as the card it carries (a capture's) or as the notice card, arriving and leaving
/// with the stack's motion (<see cref="NoticeStack"/>), unless the system's animation effects are off; the notices keep
/// their time by their words, the hover and a field's focus (Notice.cs), whether or not the stash window shows, the pointer
/// anywhere on the window holding every card, and a refusal or a failure stays until its × or the next notification of its
/// action; the window is sized to its cards as they take or give up their room, never while one
/// fades, and closes once the last has left and faded, made afresh for the next, each window, and each
/// popup it opens (a tooltip, a field's menu), left out of every capture before it is first shown (G15, S4), a refused
/// mark named through <paramref name="named"/> and the window shown anyway (G35). Its caption is the newest notice's
/// first line, so another program finds it by what it says.
/// </summary>
public sealed class Notification : IDisposable
{
    private static readonly List<Notification> ActiveNotifications = [];
    private static int popupHandlerRegistrations;

    private readonly Notices notifications;
    private readonly IQuietWindows quietWindows;
    private readonly IScreen screen;
    private readonly Action<Failure> named;
    private readonly NotificationPlaces places;
    private readonly NotificationPlaces.Placed placing;
    private readonly Func<IReadOnlyList<Display>>? displays;
    private readonly Func<bool>? isRecording;
    private readonly DispatcherTimer sweep;
    private readonly NoticeStack stack;
    private readonly List<Action> unfollowWindows = [];
    private Avalonia.Controls.Window? window;
    private ScrollViewer? scroller;
    private bool disposed;

    /// <param name="on">The display its notifications stand on, read at each placing; null, or none given, for above the tray.</param>
    /// <param name="places">
    /// Where every notifications window stands, told where the stash window stands; none given, one of its own, which
    /// knows no stash window.
    /// </param>
    /// <param name="displays">Live display list with stable identity when available; falls back to Avalonia's window screens. Desktop checks give a display of their own.</param>
    /// <param name="isRecording">Whether a screen recording is currently active: if <see cref="IScreen.ExcludeFromCapture"/> refuses then, the notification window is not shown (G15).</param>
    public Notification(Notices notifications, IQuietWindows quietWindows, IScreen screen, Action<Failure> named, Func<Display?>? on = null, NotificationPlaces? places = null,
        Func<IReadOnlyList<Display>>? displays = null, Func<bool>? isRecording = null)
    {
        this.notifications = notifications;
        this.quietWindows = quietWindows;
        this.screen = screen;
        this.named = named;
        this.places = places ?? new NotificationPlaces();
        this.displays = displays;
        this.isRecording = isRecording;
        placing = this.places.Track(() => window is { } shown ? Room(shown) : null, on, MoveTo);
        stack = new NoticeStack(notifications, notice => (notice.Card ?? NoticeCard.For)(notice, notifications), quietWindows.AnimationEffectsShown, inWindow: false);
        stack.View.Margin = new Thickness(NoticeStack.Gap);
        stack.RoomChanged += RoomChanged;
        // The sweep steps the motion too, should a frame not come.
        sweep = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) =>
        {
            notifications.Sweep();
            stack.Step();
            if (window is null && notifications.Shown.Count == 0)
            {
                sweep?.Stop();
            }
        });
        notifications.Changed += Show;
        RegisterPopupExclusionOnce();
        ActiveNotifications.Add(this);
    }

    internal static int PopupHandlerRegistrations => Volatile.Read(ref popupHandlerRegistrations);

    private static void RegisterPopupExclusionOnce()
    {
        if (Interlocked.CompareExchange(ref popupHandlerRegistrations, 1, 0) != 0)
        {
            return;
        }

        // One static class handler for the process lifetime so creating/retiring secondary Notification instances never leaks handlers.
        TemplatedControl.TemplateAppliedEvent.AddClassHandler<PopupRoot>((popup, _) =>
        {
            foreach (var active in ActiveNotifications.ToList())
            {
                if (active.window is not null && Opens(active.window, popup))
                {
                    if (ShouldAbortShow(active.Exclude(popup), active.isRecording?.Invoke() == true))
                    {
                        popup.Hide();
                    }

                    break;
                }
            }
        });
    }

    /// <summary>The window while a notification shows, or a card still fades out; null while none does.</summary>
    public Avalonia.Controls.Window? Shown => window;

    /// <summary>The cards, as the window holds them.</summary>
    public NoticeStack Stack => stack;

    /// <summary>
    /// Raised when the window loses the activation, which a click into a card's field gave it (G16), so the stash
    /// window judges again whether focus has gone to another app (G2).
    /// </summary>
    public event Action? Deactivated;

    /// <summary>
    /// Keeps the notifications above <paramref name="other"/>, the stash window, whose topmost flyout stands above the tray
    /// where they do (G1): each time it shows or comes forward, another card's Edit opening it included, the notifications'
    /// window is put back on top of it, still without the activation, so a card stays in sight and takes its clicks (G16).
    /// </summary>
    public void StayAbove(Avalonia.Controls.Window other)
    {
        void OnActivated(object? sender, EventArgs e) => RaiseAfterwards(other);
        void OnPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == Visual.IsVisibleProperty && other.IsVisible)
            {
                RaiseAfterwards(other);
            }
        }

        other.Activated += OnActivated;
        other.PropertyChanged += OnPropertyChanged;
        unfollowWindows.Add(() =>
        {
            other.Activated -= OnActivated;
            other.PropertyChanged -= OnPropertyChanged;
        });
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        Close();
        notifications.Changed -= Show;
        stack.RoomChanged -= RoomChanged;
        places.Untrack(placing);
        foreach (var unfollow in unfollowWindows)
        {
            unfollow();
        }

        unfollowWindows.Clear();
        ActiveNotifications.Remove(this);
    }

    /// <summary>
    /// Once the showing or activation under way has placed <paramref name="other"/>, puts the notifications' window on top
    /// of every topmost one, while <paramref name="other"/> is still on the screen: a window hidden or minimised since, as a
    /// capture's start does, leaves the capture's overlay above the notifications (G14).
    /// </summary>
    private void RaiseAfterwards(Avalonia.Controls.Window other) => Dispatcher.UIThread.Post(() =>
    {
        if (window is { IsVisible: true } shown && other is { IsVisible: true, WindowState: not WindowState.Minimized })
        {
            // Avalonia applies a change of Topmost through SetWindowPos without activating, and set again, the window goes
            // to the top of the topmost windows; a value set unchanged does nothing.
            shown.Topmost = false;
            shown.Topmost = true;
        }
    }, DispatcherPriority.Background);

    private void Show()
    {
        if (disposed || (window is null && notifications.Shown.Count == 0))
        {
            return;
        }

        if (window is null || scroller is null)
        {
            (window, scroller) = Create(stack.View);
            window.Deactivated += (_, _) => Deactivated?.Invoke();
            window.PointerEntered += (_, _) => stack.Held(over: true);
            window.PointerExited += (_, _) => stack.Held(over: false);
        }

        if (notifications.Shown.Count > 0)
        {
            // The heading leads a notice's words, "Copied · press Ctrl+V" above why (G8), and names the window as it does.
            window.Title = notifications.Shown[^1].Heading ?? notifications.Shown[^1].Text;
        }

        // A card taking its room or giving it up places the window again (RoomChanged); one fading leaves it as it is.
        stack.Show();
        if (window is not { IsVisible: false } hidden)
        {
            return;
        }

        // Every window is new (Create), so each is marked here, after its caption and before its first frame.
        // While a recording is active, never show a notification that Windows refused to exclude from capture (G15),
        // while keeping the sweep timer running so any suppressed notice's Undo still expires on schedule (G16).
        if (ShouldAbortShow(Exclude(hidden), isRecording?.Invoke() == true))
        {
            CloseWindowOnly();
            if (notifications.Shown.Count > 0)
            {
                sweep.Start();
            }

            return;
        }

        quietWindows.RoundCorners(hidden);
        quietWindows.ShowWithoutActivating(hidden);
        // Placed again once shown, as the stash window is: only now does it size itself by its display's scaling.
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(hidden, window))
            {
                places.Place(placing);
            }
        }, DispatcherPriority.Background);
        sweep.Start();
    }

    /// <summary>
    /// A card took its room or gave it up whole: the window placed again at the size its cards ask for, the newest in sight
    /// (G16); with no card left, it closes.
    /// </summary>
    private void RoomChanged()
    {
        if (window is null || scroller is null)
        {
            return;
        }

        if (!stack.HoldsRoom)
        {
            Close();
            return;
        }

        places.Place(placing);
        // More than the working area holds: the newest stays in sight at the bottom, the oldest scroll away (G16).
        Dispatcher.UIThread.Post(scroller.ScrollToEnd, DispatcherPriority.Background);
    }

    internal static bool ShouldAbortShow(bool excluded, bool recording) => !excluded && recording;

    private bool Exclude(TopLevel shown)
    {
        if (screen.ExcludeFromCapture(shown).Failure is { } refused)
        {
            named(refused);
            return false;
        }

        return true;
    }

    /// <summary>Whether <paramref name="popup"/> was opened from <paramref name="owner"/>, or from a popup of it.</summary>
    private static bool Opens(TopLevel owner, PopupRoot popup) =>
        ReferenceEquals(popup.ParentTopLevel, owner) || popup.ParentTopLevel is PopupRoot parent && Opens(owner, parent);

    private static (Avalonia.Controls.Window, ScrollViewer) Create(StackPanel stack)
    {
        var scroller = new ScrollViewer { Content = stack, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var window = new Avalonia.Controls.Window
        {
            Content = scroller,
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            WindowDecorations = WindowDecorations.None,
            ShowInTaskbar = false,
            Topmost = true,
            CanResize = false,
            CanMinimize = false,
            CanMaximize = false,
        };
        window.Bind(Avalonia.Controls.Window.BackgroundProperty, window.GetResourceObservable(LookKeys.Surface));
        KeyReleases.IgnoreUnpressed(window);
        return (window, scroller);
    }

    /// <summary>The size the cards ask for, the displays as the window sees them, and the tray icon.</summary>
    private StackRoom Room(Avalonia.Controls.Window shown)
    {
        stack.View.Measure(Size.Infinity);
        var wanted = stack.View.DesiredSize;
        var current = displays?.Invoke() is { Count: > 0 } live ? live : Summon.DisplaysOf(shown.Screens);
        return new StackRoom(new Store.WindowSize(wanted.Width, wanted.Height), current, quietWindows.TrayIconRectangle());
    }

    /// <summary>Puts the window at <paramref name="place"/>, above the tray icon, on its own display, or clear of the stash window (G16).</summary>
    private void MoveTo(PixelRect place)
    {
        if (window is not { } shown)
        {
            return;
        }

        if (shown.IsVisible)
        {
            // Never past its old place or its new one, both on its display: moved first at its old size, a window
            // shrinking towards a display to its right stood on it for a moment and took its scaling, the × of the card
            // left then falling outside the window. So the smaller of the two sizes where it stands, applied now, before
            // the move; Avalonia applies a size at the next layout pass, a position at once.
            shown.Width = Math.Min(shown.ClientSize.Width, place.Width / shown.RenderScaling);
            shown.Height = Math.Min(shown.ClientSize.Height, place.Height / shown.RenderScaling);
            shown.UpdateLayout();
        }

        shown.Position = place.Position;
        shown.Width = place.Width / shown.RenderScaling;
        shown.Height = place.Height / shown.RenderScaling;
    }

    private void Close()
    {
        sweep.Stop();
        CloseWindowOnly();
    }

    private void CloseWindowOnly()
    {
        // No pointer is on a window that has gone, so no hold outlives it.
        stack.Held(over: false);
        // The cards leave before the window closes, so a card holding the activation gives it back first.
        if (scroller is not null)
        {
            scroller.Content = null;
        }

        window?.Close();
        window = null;
        scroller = null;
    }
}
