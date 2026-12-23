using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Personal.Pickup;

internal sealed class Screen
{
    // Owned by one scan loop. Frames keep only their own cropped text.
    private int[] pixels = [];
    private byte[] scratch = [];
    private static readonly int[] BlockedKeys = [0x10,0x11,0x12,0x5b,0x5c,0x46,0x79,0x0d,0x1b];
    internal int Delay { get; private set; } = 160;
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int X,Y,Width,Height; }
    [StructLayout(LayoutKind.Sequential)] private struct Cursor { public int Size,Flags; public nint Handle; public int X,Y; }
    [StructLayout(LayoutKind.Explicit, Size=40)] private struct Key
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort Vk;
        [FieldOffset(12)] public uint Flags;
    }
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint h, out int pid);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint h, out Rect rect);
    [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref Cursor ci);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern nint GetDC(nint h);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint h,nint dc);
    [DllImport("user32.dll")] private static extern unsafe uint SendInput(uint count, Key* keys, int size);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleBitmap(nint dc,int width,int height);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc,nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(nint dest,int x,int y,int width,int height,nint src,int sx,int sy,uint op);
    [DllImport("gdi32.dll")] private static extern unsafe int GetDIBits(nint dc,nint bitmap,uint start,uint lines,int* data,int* info,uint mode);

    private static bool IsGame(nint window)
    {
        if (window == 0 || GetWindowThreadProcessId(window,out int pid) == 0 || pid <= 0) return false;
        try
        {
            using var p = Process.GetProcessById(pid);
            return (p.ProcessName is "YuanShen" or "GenshinImpact") && p.MainWindowHandle == window;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    internal static bool PausePressed() => GetAsyncKeyState(0x79) < 0 && IsGame(GetForegroundWindow());
    private static bool Ready(nint window)
    {
        Cursor ci = new() { Size = Marshal.SizeOf<Cursor>() };
        if (!GetCursorInfo(ref ci) || ci.Flags != 0) return false;
        foreach (int key in BlockedKeys)
            if (GetAsyncKeyState(key) < 0) return false;
        return window == GetForegroundWindow();
    }

    internal unsafe Frame? Read()
    {
        nint h = GetForegroundWindow();
        if (!IsGame(h))
        {
            Delay = 400;
            pixels = [];
            scratch = [];
            return null;
        }
        Delay = 160;
        if (!Ready(h) || !GetClientRect(h,out var r) || r.Height is < 600 or > 4320 || r.Width < r.Height || r.Width > 10000) return null;
        int x = r.Width/2 + r.Height/22, y = r.Height * 34 / 100;
        int w = Math.Min(r.Width-x,r.Height*46/100), height = r.Height * 32/100;
        nint dc = GetDC(h);
        if (dc == 0) return null;
        nint mem = 0, bitmap = 0, old = 0;
        try
        {
            mem = CreateCompatibleDC(dc);
            bitmap = CreateCompatibleBitmap(dc,w,height);
            if (mem == 0 || bitmap == 0) return null;
            old = SelectObject(mem,bitmap);
            if (old == 0 || old == -1 || !BitBlt(mem,0,0,w,height,dc,x,y,0x00CC0020)) return null;
            SelectObject(mem,old);
            old = 0;
            int* info = stackalloc int[10] { 40,w,-height,0x200001,0,0,0,0,0,0 };
            if (pixels.Length != w*height) pixels = new int[w*height];
            fixed (int* data = pixels)
                if (GetDIBits(dc,bitmap,0,(uint)height,data,info,0) != height) return null;
            return GetForegroundWindow() == h ? Prompt.Find(h,pixels,w,height,r.Height,ref scratch) : null;
        }
        finally
        {
            if (old != 0 && old != -1) SelectObject(mem,old);
            if (bitmap != 0) DeleteObject(bitmap);
            if (mem != 0) DeleteDC(mem);
            ReleaseDC(h,dc);
        }
    }

    internal static unsafe void PressIfActive(nint window)
    {
        if (!IsGame(window) || !Ready(window)) return;
        Key* keys = stackalloc Key[2] { new Key { Type=1,Vk=0x46 }, new Key { Type=1,Vk=0x46,Flags=2 } };
        if (window != GetForegroundWindow()) return;
        uint sent = SendInput(2, keys, sizeof(Key));
        if (sent == 1) SendInput(1, keys+1, sizeof(Key));
        if (sent != 2) throw new InvalidOperationException("Windows 未接受按键，已停止");
    }
}
