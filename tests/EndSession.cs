// EndSession.exe <pid> <0|1>: does to one process what Windows does at sign-out - asks whether the session may end, then
// says that it ends (1) or that another program cancelled it (0).
using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

static class EndSession
{
    delegate bool EnumProc(IntPtr window, IntPtr unused);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr unused);
    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr window, out int pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr window, StringBuilder text, int max);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr window, int message, IntPtr w, IntPtr l);

    static int Main(string[] args)
    {
        int wanted = int.Parse(args[0]); var window = IntPtr.Zero;
        EnumWindows((h, u) =>
        {
            int pid; GetWindowThreadProcessId(h, out pid);
            var title = new StringBuilder(64); GetWindowText(h, title, 64);
            if (pid == wanted && title.ToString() == "SpatialSwitch") window = h;
            return true;
        }, IntPtr.Zero);
        if (window == IntPtr.Zero) return 2;
        if (SendMessage(window, 0x11 /* WM_QUERYENDSESSION */, IntPtr.Zero, IntPtr.Zero) == IntPtr.Zero) return 1;   // refused
        Thread.Sleep(300);
        SendMessage(window, 0x16 /* WM_ENDSESSION */, (IntPtr)int.Parse(args[1]), IntPtr.Zero);
        return 0;
    }
}
