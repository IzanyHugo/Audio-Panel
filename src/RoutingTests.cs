using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace AudioPanel11;

internal static class RoutingTests
{
    private sealed class Constant(float value) : ISampleProvider
    {
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        public int Read(float[] buffer, int offset, int count) { Array.Fill(buffer, value, offset, count); return count; }
    }
    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException("Prueba fallida: " + description);
    }
    private static string Id(int number, bool input = false) => $"{{0.0.{(input ? 1 : 0)}.00000000}}.{{00000000-0000-0000-0000-{number:000000000000}}}";
    private static void Reject(RoutePlan plan)
    {
        try { plan.Validate(); } catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("Se aceptó una ruta inválida.");
    }
    public static string Run()
    {
        using (var worker = new AudioWorker())
        using (var release = new ManualResetEventSlim())
        {
            var first = worker.InvokeAsync(() => { release.Wait(); return Environment.CurrentManagedThreadId; });
            var second = worker.InvokeAsync(() => Environment.CurrentManagedThreadId);
            Check(!first.IsCompleted && !second.IsCompleted, "el trabajo bloqueante no bloquea a quien lo solicita");
            release.Set();
            Check(first.GetAwaiter().GetResult() == second.GetAwaiter().GetResult(), "control de audio serializado en un solo hilo");
            var failed = worker.InvokeAsync<int>(() => throw new InvalidOperationException("prueba"));
            try { failed.GetAwaiter().GetResult(); throw new Exception("Se perdió la excepción"); } catch (InvalidOperationException) { }
            Check(worker.InvokeAsync(() => 42).GetAwaiter().GetResult() == 42, "el trabajador sigue funcionando tras un error");
        }
        new RoutePlan(Id(1), Id(2), new[] { Id(3), Id(4) }, new[] { Id(5, true), Id(6, true) }).Validate();
        Reject(new(Id(1), Id(1), Array.Empty<string>(), Array.Empty<string>()));
        Reject(new(Id(1), Id(2), new[] { Id(1) }, Array.Empty<string>()));
        Reject(new(Id(1), Id(2), new[] { Id(2) }, Array.Empty<string>()));
        Reject(new(null, Id(2), new[] { Id(3) }, Array.Empty<string>()));
        Reject(new(Id(1), null, Array.Empty<string>(), new[] { Id(5, true) }));
        Reject(new(Id(1), Id(2), new[] { Id(3), Id(3) }, Array.Empty<string>()));
        Reject(new("DefaultRenderDevice", null, Array.Empty<string>(), Array.Empty<string>()));

        var format = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        var left = new CaptureBuffer(format); var right = new CaptureBuffer(format);
        var samples = Enumerable.Repeat(0.25f, 3840).ToArray(); var bytes = new byte[samples.Length * 4];
        Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
        left.Add(bytes, bytes.Length); right.Add(bytes, bytes.Length);
        var actual = new byte[bytes.Length]; left.Read(actual, 0, actual.Length);
        Check(actual.SequenceEqual(bytes), "primera salida recibe todas las muestras");
        Array.Clear(actual); right.Read(actual, 0, actual.Length);
        Check(actual.SequenceEqual(bytes), "segunda salida independiente de la primera");
        left.Read(actual, 0, actual.Length); Check(actual.All(b => b == 0), "silencio tras agotar buffer");

        var backlog = new CaptureBuffer(format);
        var oldAudio = new byte[format.AverageBytesPerSecond * 250 / 1000];
        var freshSamples = Enumerable.Repeat(0.75f, 3840).ToArray();
        var fresh = new byte[freshSamples.Length * 4]; Buffer.BlockCopy(freshSamples, 0, fresh, 0, fresh.Length);
        backlog.Add(oldAudio, oldAudio.Length); backlog.Add(fresh, fresh.Length);
        var recent = new byte[fresh.Length * 2]; backlog.Read(recent, 0, recent.Length);
        Check(recent.Skip(fresh.Length).SequenceEqual(fresh), "descarta atraso y conserva los datos recientes");

        var startup = new CaptureBuffer(format);
        startup.Add(bytes, bytes.Length / 4);
        var initial = new byte[bytes.Length / 4]; startup.Read(initial, 0, initial.Length);
        Check(initial.All(b => b == 0), "espera reserva inicial sin consumir el primer paquete");
        startup.Add(bytes, bytes.Length * 3 / 4);
        startup.Read(actual, 0, actual.Length);
        Check(actual.SequenceEqual(bytes), "conserva todas las muestras durante el prebuffer");

        var jitter = new CaptureBuffer(format);
        jitter.Add(bytes, bytes.Length); jitter.Add(bytes, bytes.Length);
        var twentyMs = new byte[bytes.Length / 2];
        for (var tick = 0; tick < 1000; tick++)
        {
            if (tick % 2 == 0) jitter.Add(bytes, bytes.Length);
            jitter.Read(twentyMs, 0, twentyMs.Length);
            Check(twentyMs.SequenceEqual(bytes.Take(twentyMs.Length)), "señal continua con paquetes irregulares");
        }
        var health = System.Text.Json.JsonSerializer.SerializeToElement(jitter.Health());
        Check(health.GetProperty("Underflows").GetInt64() == 0 && health.GetProperty("QueueTrims").GetInt64() == 0, "sin faltas ni descartes durante 20 segundos simulados");

        var mixer = new MixingSampleProvider(format) { ReadFully = true };
        var a = new VolumeSampleProvider(new Constant(0.8f)) { Volume = 0.5f };
        var b = new VolumeSampleProvider(new Constant(0.4f)) { Volume = 0.5f };
        mixer.AddMixerInput(a); mixer.AddMixerInput(b);
        var result = new float[96]; mixer.Read(result, 0, result.Length);
        Check(result.All(x => Math.Abs(x - 0.6f) < 0.00001), "mezcla normalizada de dos micrófonos");
        mixer.RemoveMixerInput(b); mixer.Read(result, 0, result.Length);
        Check(result.All(x => Math.Abs(x - 0.4f) < 0.00001), "micrófono OFF deja de participar");
        a.Volume = RoutingEngine.VolumeGain(50, 0.5f); mixer.Read(result, 0, result.Length);
        Check(result.All(x => Math.Abs(x - 0.2f) < 0.00001), "volumen 50 % se aplica en directo a una entrada");
        a.Volume = RoutingEngine.VolumeGain(0, 0.5f); mixer.Read(result, 0, result.Length);
        Check(result.All(x => x == 0), "volumen cero genera silencio sin retirar la ruta");
        Check(RoutingEngine.VolumeGain(-10) == 0 && RoutingEngine.VolumeGain(110) == 1, "volumen limitado entre 0 y 100");
        mixer.RemoveAllMixerInputs(); mixer.Read(result, 0, result.Length);
        Check(result.All(x => x == 0), "todos los micrófonos OFF generan silencio");
        new ClampedSamples(new Constant(2f)).Read(result, 0, result.Length);
        Check(result.All(x => x == 1), "limitación de saturación positiva");
        new ClampedSamples(new Constant(-2f)).Read(result, 0, result.Length);
        Check(result.All(x => x == -1), "limitación de saturación negativa");

        var mono = new CaptureBuffer(new WaveFormat(44100, 16, 1));
        var monoBytes = new byte[8820];
        for (var i = 0; i < monoBytes.Length; i += 2) { monoBytes[i] = 0; monoBytes[i + 1] = 32; }
        mono.Add(monoBytes, monoBytes.Length);
        var normalized = RoutingEngine.Normalize(mono);
        Check(normalized.WaveFormat.SampleRate == 48000 && normalized.WaveFormat.Channels == 2, "conversión mono 44,1 kHz a estéreo 48 kHz");
        Check(normalized.Read(result, 0, result.Length) == result.Length && result.Any(x => x > 0.1f), "remuestreo produce señal");
        Check(result.Where((_, i) => i % 2 == 0).Zip(result.Where((_, i) => i % 2 == 1)).All(pair => Math.Abs(pair.First - pair.Second) < 0.00001), "mono llega a ambos canales");
        return "PASS: rutas aisladas y validación; fan-out independiente; mezcla de dos micrófonos; OFF y silencio; limitador; conversión mono/estéreo y 44,1/48 kHz. Pruebas sintéticas: no capturan micrófonos ni reproducen sonido.";
    }
}
