using System.Diagnostics;
namespace AudioPanel11;
internal sealed class CableLock : IDisposable
{
    private readonly Mutex mutex = new(false, "Local\\AudioPanel11-CableLifecycle");
    public CableLock() { try { mutex.WaitOne(); } catch (AbandonedMutexException) { } }
    public void Dispose() { mutex.ReleaseMutex(); mutex.Dispose(); }
}
internal static class CableGuard
{
    public static void Launch()
    {
        using var owner = Process.GetCurrentProcess();
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add("--guard-cables"); start.ArgumentList.Add(owner.Id.ToString()); start.ArgumentList.Add(owner.StartTime.ToUniversalTime().Ticks.ToString());
        using var guard = Process.Start(start) ?? throw new Exception("No se pudo iniciar la recuperación de audio.");
    }
    public static void WaitForOwner(int pid, long started)
    {
        try { using var owner = Process.GetProcessById(pid); if (owner.StartTime.ToUniversalTime().Ticks == started) owner.WaitForExit(); } catch (ArgumentException) { }
        try { Task.Run(() => new VirtualCableSession().End()).GetAwaiter().GetResult(); }
        catch (Exception ex) { try { File.WriteAllText(Path.Combine(Path.GetDirectoryName(VirtualCableSession.JournalPath)!, "cable-recovery-error.txt"), ex.ToString()); } catch { } }
    }
}
