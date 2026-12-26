using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using eWeb.Core;
using eWeb.UI.Shell;

namespace eWeb.UI.Controls;

/// <summary>Understands movements with the right button held, and clicks with both buttons. Knows nothing about Windows.</summary>
internal sealed class GestureReader(double threshold)
{
    public enum Button { Left, Right }

    private double _x, _y;
    private bool _isRightHeld, _isLeftHeld, _wasRocker, _swallowsLeft, _swallowsRight;
    private string _movement = "";

    public bool UsesMovements { get; set; }
    public bool UsesRocker { get; set; }

    /// <summary>The directions so far. Empty when the movement is over.</summary>
    public event Action<string>? Moved;
    public event Action<string>? Completed;
    public event Action<bool>? Rocked;

    /// <summary>The right button was only clicked, and whoever it was meant for should get that click now.</summary>
    public event Action? Clicked;

    /// <returns>True when the page must not see the button.</returns>
    public bool Press(Button button, double x, double y)
    {
        if (button == Button.Left)
        {
            if (_isRightHeld && UsesRocker)
            {
                if (_movement.Length > 0) { _movement = ""; Moved?.Invoke(""); }
                _wasRocker = _swallowsLeft = true;
                Rocked?.Invoke(true);
                return true;
            }
            _isLeftHeld = true;
            return false;
        }
        if (_isLeftHeld && UsesRocker)
        {
            _swallowsRight = true;
            Rocked?.Invoke(false);
            return true;
        }
        (_isRightHeld, _wasRocker, _movement, _x, _y) = (true, false, "", x, y);
        return true;
    }

    public bool Release(Button button)
    {
        if (button == Button.Left)
        {
            _isLeftHeld = false;
            var isSwallowed = _swallowsLeft;
            _swallowsLeft = false;
            return isSwallowed;
        }
        if (_swallowsRight) { _swallowsRight = false; return true; }
        if (!_isRightHeld) return false;
        _isRightHeld = false;
        if (_movement.Length > 0)
        {
            var movement = _movement;
            _movement = "";
            Moved?.Invoke("");
            Completed?.Invoke(movement);
        }
        else if (!_wasRocker) Clicked?.Invoke();
        return true;
    }

    public void Move(double x, double y)
    {
        if (!_isRightHeld || _wasRocker || !UsesMovements) return;
        var (right, down) = (x - _x, y - _y);
        if (Math.Max(Math.Abs(right), Math.Abs(down)) < threshold) return;
        (_x, _y) = (x, y);
        var direction = Math.Abs(right) > Math.Abs(down) ? right > 0 ? 'R' : 'L' : down > 0 ? 'D' : 'U';
        if (_movement.Length > 0 && _movement[^1] == direction) return;
        _movement += direction;
        Moved?.Invoke(_movement);
    }

    /// <summary>Forgets everything, for example because another window came to the front.</summary>
    public void Cancel()
    {
        if (_movement.Length > 0) Moved?.Invoke("");
        (_isRightHeld, _isLeftHeld, _wasRocker, _swallowsLeft, _swallowsRight, _movement) = (false, false, false, false, false, "");
    }
}

/// <summary>
/// Runs commands for mouse gestures over one browser window. Web pages live in another process and never pass their
/// mouse events on, so Windows has to be asked for them. It is asked only while this window is in front and gestures
/// are turned on, and events outside the window are passed on unread.
/// </summary>
internal sealed partial class MouseGestures : IDisposable
{
    // Marks the clicks made here, so they are not taken for new ones.
    private const nint OwnClick = 0x65576562;
    private const double Threshold = 28;

    private readonly Window _window;
    private readonly BrowserWindowViewModel _model;
    private readonly GestureReader _reader = new(Threshold);
    private readonly Lock _lock = new();
    private Thread? _thread;
    private uint _threadId;
    private nint _handle;

    public MouseGestures(Window window, BrowserWindowViewModel model)
    {
        (_window, _model) = (window, model);
        window.Activated += OnStateChanged;
        window.Deactivated += OnStateChanged;
        model.Context.Settings.Changed += OnSettingChanged;
        _reader.Moved += movement => Post(() => Moved?.Invoke(this, movement));
        _reader.Completed += movement => Post(() => Run(GestureMap.Find(model.Context.Settings, movement)));
        _reader.Rocked += isBack => Post(() => Run(BrowserCommands.Get(isBack ? "page.back" : "page.forward")));
        _reader.Clicked += () => Post(Click);
    }

    public event EventHandler<string>? Moved;

    public void Dispose()
    {
        _window.Activated -= OnStateChanged;
        _window.Deactivated -= OnStateChanged;
        _model.Context.Settings.Changed -= OnSettingChanged;
        Stop();
    }

    private void Post(Action action) => _window.Dispatcher.BeginInvoke(action);

    private void Run(BrowserCommand? command)
    {
        if (_model.Tabs.Count > 0 && command is not null && command.CanRun(_model)) command.Run(_model);
    }

    private void OnStateChanged(object? sender, EventArgs e) => Update();

    private void OnSettingChanged(SettingDefinition setting)
    {
        if (setting == BrowserSettings.UseGestures || setting == BrowserSettings.UseRocker) Update();
    }

    private void Update()
    {
        var settings = _model.Context.Settings;
        var (movements, rocker) = (settings.Get(BrowserSettings.UseGestures), settings.Get(BrowserSettings.UseRocker));
        lock (_lock) (_reader.UsesMovements, _reader.UsesRocker) = (movements, rocker);
        if (_window.IsActive && (movements || rocker)) Start();
        else Stop();
    }

    private void Start()
    {
        if (_thread is not null) return;
        _handle = new WindowInteropHelper(_window).Handle;
        using var ready = new ManualResetEventSlim();
        // On a thread of its own the mouse stays smooth while the interface is busy.
        _thread = new Thread(() => Listen(ready)) { IsBackground = true, Name = "Mouse gestures" };
        _thread.Start();
        ready.Wait();
    }

    private void Stop()
    {
        if (_thread is null) return;
        PostThreadMessage(_threadId, Quit, 0, 0);
        _thread.Join();
        _thread = null;
        lock (_lock) _reader.Cancel();
    }

    private void Listen(ManualResetEventSlim ready)
    {
        _threadId = GetCurrentThreadId();
        // Creates the queue that the message to quit arrives in.
        PeekMessage(out _, 0, 0, 0, 0);
        HookCallback callback = OnMouse;
        var hook = SetWindowsHookEx(MouseHook, callback, GetModuleHandle(null), 0);
        ready.Set();
        // Without the hook, which Windows can refuse, gestures do nothing and the mouse works as usual.
        while (GetMessage(out _, 0, 0, 0) > 0) { }
        if (hook != 0) UnhookWindowsHookEx(hook);
        GC.KeepAlive(callback);
    }

    private nint OnMouse(int code, nint message, nint data)
    {
        if (code >= 0)
        {
            var info = Marshal.PtrToStructure<MouseInfo>(data);
            if (info.Extra != OwnClick && Handle((int)message, info.Position)) return 1;
        }
        return CallNextHookEx(0, code, message, data);
    }

    private bool Handle(int message, NativePoint position)
    {
        lock (_lock)
        {
            switch (message)
            {
                case LeftDown: return IsOverWindow(position) && _reader.Press(GestureReader.Button.Left, position.X, position.Y);
                case RightDown: return IsOverWindow(position) && _reader.Press(GestureReader.Button.Right, position.X, position.Y);
                case LeftUp: return _reader.Release(GestureReader.Button.Left);
                case RightUp: return _reader.Release(GestureReader.Button.Right);
                case PointerMoved: _reader.Move(position.X, position.Y); return false;
                default: return false;
            }
        }
    }

    /// <summary>False over menus and other popups, which are windows of their own.</summary>
    private bool IsOverWindow(NativePoint position) => GetAncestor(WindowFromPoint(position), RootWindow) == _handle;

    private static void Click()
    {
        Span<Input> inputs = [new() { Mouse = new() { Flags = RightDownFlag, Extra = OwnClick } }, new() { Mouse = new() { Flags = RightUpFlag, Extra = OwnClick } }];
        // People who swapped the buttons expect the other one, and injected clicks are swapped once more.
        if (SystemParameters.SwapButtons) (inputs[0].Mouse.Flags, inputs[1].Mouse.Flags) = (LeftDownFlag, LeftUpFlag);
        // Windows refuses while a program with more rights is in front, and then the click is lost.
        _ = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
    }

    private const int MouseHook = 14, PointerMoved = 0x200, LeftDown = 0x201, LeftUp = 0x202, RightDown = 0x204, RightUp = 0x205;
    private const uint Quit = 0x12, RootWindow = 2, LeftDownFlag = 2, LeftUpFlag = 4, RightDownFlag = 8, RightUpFlag = 16;

    private delegate nint HookCallback(int code, nint message, nint data);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInfo
    {
        public NativePoint Position;
        public uint Data, Flags, Time;
        public nint Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMessage
    {
        public nint Window;
        public uint Id;
        public nint First, Second;
        public uint Time;
        public NativePoint Position;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X, Y;
        public uint Data, Flags, Time;
        public nint Extra;
    }

    /// <summary>Type 0 means mouse, which is also the largest of the variants Windows knows.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public MouseInput Mouse;
    }

    [LibraryImport("user32.dll", EntryPoint = "SetWindowsHookExW")]
    private static partial nint SetWindowsHookEx(int kind, HookCallback callback, nint module, uint thread);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnhookWindowsHookEx(nint hook);

    [LibraryImport("user32.dll")]
    private static partial nint CallNextHookEx(nint hook, int code, nint message, nint data);

    [LibraryImport("user32.dll", EntryPoint = "GetMessageW")]
    private static partial int GetMessage(out NativeMessage message, nint window, uint first, uint last);

    [LibraryImport("user32.dll", EntryPoint = "PeekMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PeekMessage(out NativeMessage message, nint window, uint first, uint last, uint remove);

    [LibraryImport("user32.dll", EntryPoint = "PostThreadMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostThreadMessage(uint thread, uint message, nint first, nint second);

    [LibraryImport("user32.dll")]
    private static partial nint WindowFromPoint(NativePoint point);

    [LibraryImport("user32.dll")]
    private static partial nint GetAncestor(nint window, uint kind);

    [LibraryImport("user32.dll")]
    private static partial uint SendInput(uint count, ReadOnlySpan<Input> inputs, int size);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandle(string? name);
}