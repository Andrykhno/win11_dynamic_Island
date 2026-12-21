using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Win11DynamicIsland.Core;

namespace Win11DynamicIsland.Services;

/// <summary>Battery level of a wireless device, in percent.</summary>
public sealed record BatteryLevel(int Percent, bool Charging);

/// <summary>
/// Battery of the mouse and the gamepad, read straight from their HID reports.
/// Strictly read-only: nothing is ever written to the devices, so Steam and the vendor apps are not disturbed.
///
/// Attack Shark mice (VID 1D57) push "03 id 40 state percent" on a vendor collection (usage 000A:0000).
/// DualSense (VID 054C) carries the battery in every full input report.
/// </summary>
public sealed class BatteryService : IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(20);

    private readonly CancellationTokenSource _cts = new();
    private volatile BatteryLevel? _mouse;
    private volatile BatteryLevel? _gamepad;
    private volatile string? _mousePath;

    public BatteryLevel? Mouse => _mouse;
    public BatteryLevel? Gamepad => _gamepad;

    /// <summary>Raised on a background thread after every poll and every mouse report.</summary>
    public event Action? Updated;

    public void Start() => _ = Task.Run(LoopAsync);

    private async Task LoopAsync()
    {
        string? lastError = null;
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                var paths = HidPaths();
                if (_mousePath == null && FindMouse(paths) is { } mouse)
                {
                    _mousePath = mouse.Path;
                    _ = ListenMouseAsync(mouse.Path, mouse.Length);
                }
                _gamepad = await ReadDualSenseAsync(paths);
                lastError = null;
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                if (ex.Message != lastError) Log.Warn("Battery: " + ex.Message);
                lastError = ex.Message;
            }
            Updated?.Invoke();
            try { await Task.Delay(PollInterval, _cts.Token); } catch (OperationCanceledException) { return; }
        }
    }

    // ---- Attack Shark mouse ----

    private static (string Path, int Length)? FindMouse(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            if (!path.Contains("vid_1d57", StringComparison.OrdinalIgnoreCase)) continue;
            var (page, usage, length) = Caps(path);
            if (page == 0x0A && usage == 0 && length >= 5) return (path, length);
        }
        return null;
    }

    /// <summary>The mouse reports on its own schedule, so keep one read pending until the receiver is unplugged.</summary>
    private async Task ListenMouseAsync(string path, int length)
    {
        try
        {
            using var stream = Open(path);
            var buffer = new byte[length];
            while (!_cts.IsCancellationRequested)
            {
                var read = await stream.ReadAsync(buffer, _cts.Token);
                if (ParseMouse(buffer.AsSpan(0, read)) is not { } level) continue;
                if (_mouse == null) Log.Info($"Mouse battery: {level.Percent}%");
                _mouse = level;
                Updated?.Invoke();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Info("Mouse battery channel closed: " + ex.Message); }
        finally
        {
            _mouse = null;
            _mousePath = null; // the next poll looks for the mouse again
        }
    }

    private static BatteryLevel? ParseMouse(ReadOnlySpan<byte> r) =>
        r.Length >= 5 && r[0] == 0x03 && r[2] == 0x40 && r[4] is > 0 and <= 100
            ? new BatteryLevel(r[4], r[3] == 0x03)
            : null;

    // ---- DualSense ----

    private async Task<BatteryLevel?> ReadDualSenseAsync(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            // USB: vid_054c&pid_0ce6, Bluetooth: vid&0002054c_pid&0ce6; 0df2 is the DualSense Edge
            if (!path.Contains("054c", StringComparison.OrdinalIgnoreCase)) continue;
            if (!path.Contains("0ce6", StringComparison.OrdinalIgnoreCase) && !path.Contains("0df2", StringComparison.OrdinalIgnoreCase)) continue;
            var (page, usage, length) = Caps(path);
            if (page != 1 || usage != 5 || length < 55) continue;

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            timeout.CancelAfter(1500);
            try
            {
                using var stream = Open(path);
                var buffer = new byte[length];
                for (var i = 0; i < 5; i++)
                {
                    var read = await stream.ReadAsync(buffer, timeout.Token);
                    if (ParseDualSense(buffer.AsSpan(0, read)) is not { } level) continue;
                    if (_gamepad == null) Log.Info($"Gamepad battery: {level.Percent}%");
                    return level;
                }
            }
            catch (OperationCanceledException) when (!_cts.IsCancellationRequested) { }
            catch (IOException) { } // unplugged between listing and reading
        }
        return null;
    }

    private static BatteryLevel? ParseDualSense(ReadOnlySpan<byte> r)
    {
        // 0x01 with 64 bytes: USB. 0x31: full Bluetooth report, shifted by one byte.
        // The short Bluetooth report 0x01 has no battery; Steam and PS Accessories switch the pad to 0x31.
        int status;
        if (r.Length == 64 && r[0] == 0x01) status = r[53];
        else if (r.Length > 54 && r[0] == 0x31) status = r[54];
        else return null;

        var step = status & 0x0F;
        return (status >> 4) switch
        {
            0 => new BatteryLevel(Math.Min(step * 10 + 5, 100), false),
            1 => new BatteryLevel(Math.Min(step * 10 + 5, 100), true),
            2 => new BatteryLevel(100, false), // full, on the cable
            _ => null,                         // charging error or temperature out of range
        };
    }

    // ---- HID plumbing ----

    private static string[] HidPaths()
    {
        HidD_GetHidGuid(out var hid);
        if (CM_Get_Device_Interface_List_Size(out var length, ref hid, null, 0) != 0 || length <= 1) return [];
        var buffer = new char[length];
        if (CM_Get_Device_Interface_List(ref hid, null, buffer, length, 0) != 0) return [];
        return new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    private static (int Page, int Usage, int InputLength) Caps(string path)
    {
        using var handle = CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (handle.IsInvalid || !HidD_GetPreparsedData(handle, out var data)) return default;
        try
        {
            var caps = new ushort[32]; // HIDP_CAPS: Usage, UsagePage, InputReportByteLength, ...
            HidP_GetCaps(data, caps);
            return (caps[1], caps[0], caps[2]);
        }
        finally { HidD_FreePreparsedData(data); }
    }

    private static FileStream Open(string path)
    {
        const uint genericRead = 0x80000000, overlapped = 0x40000000;
        var handle = CreateFile(path, genericRead, 3, IntPtr.Zero, 3, overlapped, IntPtr.Zero);
        if (handle.IsInvalid) throw new IOException("HID open failed: " + Marshal.GetLastWin32Error());
        return new FileStream(handle, FileAccess.Read, 0, isAsync: true);
    }

    public void Dispose() => _cts.Cancel();

    [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("hid.dll")] private static extern bool HidD_GetPreparsedData(SafeFileHandle device, out IntPtr data);
    [DllImport("hid.dll")] private static extern bool HidD_FreePreparsedData(IntPtr data);
    [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr data, [Out] ushort[] caps);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_Device_Interface_List_SizeW")]
    private static extern int CM_Get_Device_Interface_List_Size(out int length, ref Guid guid, string? id, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_Device_Interface_ListW")]
    private static extern int CM_Get_Device_Interface_List(ref Guid guid, string? id, [Out] char[] buffer, int length, int flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
}