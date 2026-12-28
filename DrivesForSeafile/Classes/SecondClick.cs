using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using static WinUIAppKit.Interop.NativeMethods;

namespace DrivesForSeafile.Classes;

/// <summary>
/// Notices the second click of a double click on the tray icon when it does not reach the icon any more.
/// </summary>
/// <remarks>
/// Windows 11 first puts an icon into the panel behind the arrow. That panel closes when the popup opens, and the popup is
/// where the icon was. The second click then goes to whatever is there, and Windows tells nobody of a double click. So this
/// watches the mouse itself after a click, for as long as the second one may take. Opening the popup only then would make
/// every single click feel slow.
/// </remarks>
internal sealed class SecondClick
{
    /// <summary>How often to look. Even a quick press lasts several times as long.</summary>
    private static readonly TimeSpan LookEvery = TimeSpan.FromMilliseconds(10);

    // Numbers that Windows gives these: the size of the area for both clicks, swapped buttons, and the buttons as such.
    private const int DoubleClickWidth = 36;
    private const int DoubleClickHeight = 37;
    private const int ButtonsSwapped = 23;
    private const int LeftButton = 1;
    private const int RightButton = 2;

    private readonly DispatcherQueueTimer _timer;
    private POINT _first;
    private long _until;
    private bool _isPressed;

    /// <param name="queue">The queue of the interface's thread, on which the events are raised.</param>
    public SecondClick(DispatcherQueue queue)
    {
        _timer = queue.CreateTimer();
        _timer.Interval = LookEvery;
        _timer.Tick += (_, _) => Look();
    }

    /// <summary>
    /// Raised when the button is pressed for the second time. Whatever is under the pointer should go now, before the button
    /// is let go and clicks it.
    /// </summary>
    public event Action? Pressed;

    /// <summary>Raised when the button is let go after that, which completes the double click.</summary>
    public event Action? Completed;

    /// <summary>Begins to watch. To be called right after the first click.</summary>
    public void Watch()
    {
        GetCursorPos(out _first);
        _until = Environment.TickCount64 + GetDoubleClickTime();
        _isPressed = false;
        _timer.Start();
    }

    /// <summary>Stops watching, because Windows itself told of the double click.</summary>
    public void Stop() => _timer.Stop();

    private void Look()
    {
        bool isDown = IsDown();

        if (_isPressed)
        {
            if (!isDown)
            {
                _timer.Stop();
                Completed?.Invoke();
            }
        }
        else if (Environment.TickCount64 > _until || !IsAtFirst())
        {
            _timer.Stop();
        }
        else if (isDown)
        {
            _isPressed = true;
            Pressed?.Invoke();
        }
    }

    /// <summary>Whether the pointer is still where Windows would count another click as the second one.</summary>
    private bool IsAtFirst() => GetCursorPos(out POINT now)
        && Math.Abs(now.X - _first.X) <= GetSystemMetrics(DoubleClickWidth)
        && Math.Abs(now.Y - _first.Y) <= GetSystemMetrics(DoubleClickHeight);

    /// <summary>Whether the button that the person clicks with is held down. Windows asks for it by where it is on the mouse.</summary>
    private static bool IsDown() => GetAsyncKeyState(GetSystemMetrics(ButtonsSwapped) != 0 ? RightButton : LeftButton) < 0;

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetDoubleClickTime();
}
