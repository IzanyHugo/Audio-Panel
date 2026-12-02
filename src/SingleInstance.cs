using System.Runtime.InteropServices;
namespace AudioPanel11;
internal static class SingleInstance
{
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
    internal static void Activate()
    {
        foreach (var process in System.Diagnostics.Process.GetProcessesByName("AudioPanel11"))
        using (process)
        {
            if (process.Id == Environment.ProcessId || process.MainWindowHandle == IntPtr.Zero) continue;
            ShowWindow(process.MainWindowHandle, 9); SetForegroundWindow(process.MainWindowHandle); return;
        }
    }
}
