namespace AudioPanel11;

internal static class NotificationTest
{
    public static async Task<string> RunAsync()
    {
        var service = new AudioService();
        var target = service.Read().FirstOrDefault(ep => ep.Name.StartsWith("Stereo Mix", StringComparison.OrdinalIgnoreCase) && ep.Disabled)
            ?? throw new InvalidOperationException("No existe un endpoint de prueba deshabilitado. No se cambió ningún dispositivo.");
        var monitor = new EndpointMonitor();
        var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        monitor.Changed += () => signal.TrySetResult();
        await monitor.StartAsync();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            await service.SetEnabled(target.Id, true);
            await signal.Task.WaitAsync(TimeSpan.FromSeconds(3));
            var observed = (await monitor.ReadAsync()).Single(ep => ep.Id == target.Id);
            if (observed.Disabled || monitor.NotificationCount == 0) throw new Exception("No se confirmó la notificación y el estado.");
            return $"PASS: notificación real de Windows y enumeración del estado habilitado en {watch.Elapsed.TotalMilliseconds:F0} ms, incluida la espera de confirmación del auxiliar. Endpoint de prueba restaurado a OFF. No se capturó audio.";
        }
        finally
        {
            try { await service.SetEnabled(target.Id, false); }
            finally { await monitor.CloseAsync(); }
        }
    }
}
