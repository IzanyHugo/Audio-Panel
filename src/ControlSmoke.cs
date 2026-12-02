using System.Diagnostics;
using System.Text.Json;
using NAudio.CoreAudioApi;

namespace AudioPanel11;

// Explicit integration test: opens only the user's saved routes, toggles one at a time,
// writes counters/timings (never audio samples), then releases every stream.
internal static class ControlSmoke
{
    public static string Run()
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AudioPanel11", "mixer.json");
        var settings = JsonSerializer.Deserialize<MixerSettings>(File.ReadAllText(path)) ?? throw new Exception("Falta configuración");
        using var worker = new AudioWorker();
        var engine = new RoutingEngine(); var lines = new List<string>();
        var failures = new System.Collections.Concurrent.ConcurrentQueue<string>(); engine.Failed += failures.Enqueue;
        try
        {
            var plan = worker.InvokeAsync(() =>
            {
                var available = new AudioService().Read().Where(ep => ep.State == DeviceState.Active && settings.Selected.Contains(ep.Id)).ToArray();
                var result = new RoutePlan(settings.DesktopBus, settings.MicrophoneBus, available.Where(ep => ep.Flow == DataFlow.Render).Select(ep => ep.Id).ToArray(), available.Where(ep => ep.Flow == DataFlow.Capture).Select(ep => ep.Id).ToArray(), settings.Volumes);
                engine.Start(result); return result;
            }).GetAwaiter().GetResult();
            Thread.Sleep(500);
            foreach (var (ids, flow) in new[] { (plan.Outputs, DataFlow.Render), (plan.Inputs, DataFlow.Capture) })
            {
                if (ids.Length == 0) { lines.Add("SKIP: sin rutas " + flow); continue; }
                var before = worker.InvokeAsync(() => (Counts: engine.RouteCounts, Opens: engine.StreamOpenCounts)).GetAwaiter().GetResult();
                var off = worker.InvokeAsync(() =>
                {
                    var watch = Stopwatch.StartNew(); engine.SetParticipation(ids[0], flow, false);
                    return (Milliseconds: watch.Elapsed.TotalMilliseconds, Counts: engine.RouteCounts, Opens: engine.StreamOpenCounts);
                }).GetAwaiter().GetResult();
                if (off.Opens != before.Opens) throw new Exception("OFF abrió otros streams");
                if (flow == DataFlow.Render && (off.Counts.Outputs != before.Counts.Outputs - 1 || off.Counts.Inputs != before.Counts.Inputs)) throw new Exception("OFF afectó otras rutas");
                if (flow == DataFlow.Capture && (off.Counts.Inputs != before.Counts.Inputs - 1 || off.Counts.Outputs != before.Counts.Outputs)) throw new Exception("OFF afectó otras rutas");
                Thread.Sleep(200);
                var on = worker.InvokeAsync(() =>
                {
                    var watch = Stopwatch.StartNew(); engine.SetParticipation(ids[0], flow, true);
                    return (Milliseconds: watch.Elapsed.TotalMilliseconds, Counts: engine.RouteCounts, Opens: engine.StreamOpenCounts);
                }).GetAwaiter().GetResult();
                if (on.Counts != before.Counts) throw new Exception("ON no restauró el número de rutas");
                if (flow == DataFlow.Render && (on.Opens.Captures != before.Opens.Captures || on.Opens.Players != before.Opens.Players + 1)) throw new Exception("ON reinició otras rutas");
                if (flow == DataFlow.Capture && (on.Opens.Players != before.Opens.Players || on.Opens.Captures != before.Opens.Captures + 1)) throw new Exception("ON reinició otras rutas");
                lines.Add($"PASS {flow}: OFF {off.Milliseconds:F1} ms; ON {on.Milliseconds:F1} ms. Solo se reabrió el stream seleccionado.");
            }
            if (!failures.IsEmpty) throw new Exception(string.Join("; ", failures));
            lines.Add(worker.InvokeAsync(() => JsonSerializer.Serialize(engine.Diagnostics(), new JsonSerializerOptions { WriteIndented = true })).GetAwaiter().GetResult());
            return string.Join(Environment.NewLine, lines);
        }
        finally { worker.InvokeAsync(engine.Dispose).GetAwaiter().GetResult(); }
    }
}
