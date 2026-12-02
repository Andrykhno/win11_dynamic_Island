using System.Windows.Interop;

namespace Win11DynamicIsland.Core;

/// <summary>Невидимое окно-получатель сообщений: горячие клавиши.</summary>
public sealed class MessageWindow : IDisposable
{
    private readonly HwndSource _source;
    private readonly Dictionary<int, Action> _hotkeys = new();
    private int _nextId = 1;

    public IntPtr Handle => _source.Handle;

    public MessageWindow()
    {
        var p = new HwndSourceParameters("Win11DynamicIslandMessages")
        {
            ParentWindow = Native.HWND_MESSAGE,
            WindowStyle = 0,
            Width = 0,
            Height = 0,
        };
        _source = new HwndSource(p);
        _source.AddHook(Hook);
    }

    public bool RegisterHotkey(uint mods, uint vk, Action action)
    {
        var id = _nextId++;
        if (!Native.RegisterHotKey(Handle, id, mods | Native.MOD_NOREPEAT, vk))
        {
            Log.Warn($"Горячая клавиша {mods:X}+{vk:X} занята другой программой");
            return false;
        }
        _hotkeys[id] = action;
        return true;
    }

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case Native.WM_HOTKEY:
                if (_hotkeys.TryGetValue(wParam.ToInt32(), out var a))
                {
                    handled = true;
                    try { a(); } catch (Exception ex) { Log.Error("Ошибка в обработчике горячей клавиши", ex); }
                }
                break;
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        foreach (var id in _hotkeys.Keys) Native.UnregisterHotKey(Handle, id);
        _source.Dispose();
    }
}
