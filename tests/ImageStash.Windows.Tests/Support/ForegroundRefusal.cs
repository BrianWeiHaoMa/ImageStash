using System.Runtime.InteropServices;

namespace ImageStash.Windows.Tests.Support;

/// <summary>
/// Windows refusing a window of the checks' UI thread every activation it asks for itself while another program's window
/// stays in front: when <c>SetForegroundWindow</c> is refused the foreground, Windows still activates the window within
/// its own thread, which Avalonia reads as active, and a CBT hook on the UI thread refuses that too, so a summon finds its
/// window inactive and takes its fallback. An activation that does take the foreground passes: a click on the window, or
/// one asked while the UI thread is attached to the input of the window in front. Disposed, the hook is removed.
/// </summary>
public sealed class ForegroundRefusal : IDisposable
{
    private const int WhCbt = 5;
    private const int HcbtActivate = 5;

    // Held in a field, so the collector never frees the callback Windows calls while the hook is installed.
    private readonly CbtProcedure procedure;
    private nint hook;
    private int refused;

    /// <summary>Refuses <paramref name="window"/> the activation it asks for while <paramref name="front"/> stays in front.</summary>
    public ForegroundRefusal(nint window, nint front)
    {
        // The UI thread's own active window is the one in front only while its input is attached to that window's thread.
        procedure = (code, wParam, lParam) =>
        {
            if (code == HcbtActivate && wParam == window && GetForegroundWindow() == front && GetActiveWindow() != front)
            {
                Interlocked.Increment(ref refused);
                return 1;
            }

            return CallNextHookEx(hook, code, wParam, lParam);
        };
        hook = TrayDesktop.Get(() => SetWindowsHookExW(WhCbt, procedure, 0, GetCurrentThreadId()));
        Assert.AreNotEqual(nint.Zero, hook, "the UI thread's CBT hook was installed");
    }

    /// <summary>How many activations of the window it has refused so far, read from any thread.</summary>
    public int Refused => Volatile.Read(ref refused);

    public void Dispose()
    {
        var installed = Interlocked.Exchange(ref hook, 0);
        if (installed != 0)
        {
            TrayDesktop.Run(() => UnhookWindowsHookEx(installed));
        }
    }

    private delegate nint CbtProcedure(int code, nint wParam, nint lParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SetWindowsHookExW(int hook, CbtProcedure procedure, nint module, uint thread);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(nint hook);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetActiveWindow();

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetCurrentThreadId();
}
