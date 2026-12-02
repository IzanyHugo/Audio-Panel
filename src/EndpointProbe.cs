using System.Diagnostics;
using System.Text.Json;

namespace AudioPanel11;

internal static class EndpointProbe
{
    public static void Run(string output)
    {
        var monitor = new EndpointMonitor();
        using var changed = new AutoResetEvent(false);
        monitor.Changed += () => changed.Set();
        var watch = Stopwatch.StartNew(); var history = new List<object>(); string previous = "";
        try
        {
            monitor.StartAsync().GetAwaiter().GetResult();
            while (watch.Elapsed < TimeSpan.FromSeconds(30))
            {
                var endpoints = monitor.ReadAsync().GetAwaiter().GetResult();
                var signature = string.Join("|", endpoints.Select(ep => ep.Id + ep.State));
                if (signature != previous)
                {
                    previous = signature;
                    history.Add(new { ObservedAtMilliseconds = watch.Elapsed.TotalMilliseconds, Notifications = monitor.NotificationCount, Endpoints = endpoints });
                    File.WriteAllText(output, JsonSerializer.Serialize(history, new JsonSerializerOptions { WriteIndented = true }));
                }
                changed.WaitOne(250);
            }
            history.Add(new { Complete = true, Notifications = monitor.NotificationCount });
            File.WriteAllText(output, JsonSerializer.Serialize(history, new JsonSerializerOptions { WriteIndented = true }));
        }
        finally { monitor.CloseAsync().GetAwaiter().GetResult(); }
    }
}
