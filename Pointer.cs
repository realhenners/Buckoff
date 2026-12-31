using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Buckoff;

/// Finds which program a window belongs to.
static class Pointer
{
    /// The program whose window is under the mouse, or null if Windows won't say.
    public static string? Program()
    {
        if (!GetCursorPos(out var at)) return null;
        var window = GetAncestor(WindowFromPoint(at), 2 /* GA_ROOT */);
        if (window == 0) return null;
        GetWindowThreadProcessId(window, out var owner);
        var program = PathOf(owner);
        // Windows draws the frame of some Store apps, with the app's own window inside it.
        if (program?.EndsWith(@"\ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase) == true)
            EnumChildWindows(window, (child, _) =>
            {
                GetWindowThreadProcessId(child, out var inner);
                if (inner == owner) return true;
                program = PathOf(inner) ?? program;
                return false;
            }, 0);
        return program;
    }

    static string? PathOf(uint process)
    {
        var handle = OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION, allowed even for admin programs */, false, process);
        if (handle == 0) return null;
        try
        {
            var path = new StringBuilder(1024);
            var length = (uint)path.Capacity;
            return QueryFullProcessImageName(handle, 0, path, ref length) ? Path.GetFullPath(path.ToString()) : null; // Windows can answer with a short name like PROGRA~1
        }
        finally { CloseHandle(handle); }
    }

    [StructLayout(LayoutKind.Sequential)] struct Point { public int X, Y; }
    delegate bool Each(nint window, nint data);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Point at);
    [DllImport("user32.dll")] static extern nint WindowFromPoint(Point at);
    [DllImport("user32.dll")] static extern nint GetAncestor(nint window, uint which);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(nint window, Each each, nint data);
    [DllImport("kernel32.dll")] static extern nint OpenProcess(uint access, bool inherit, uint process);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")] static extern bool QueryFullProcessImageName(nint process, uint flags, StringBuilder path, ref uint length);
}
