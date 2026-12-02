using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using System.Collections.Concurrent;

namespace AudioPanel11;

internal sealed class LowLatencyLoopback(MMDevice device) : WasapiCapture(device, false, 20)
{
    protected override AudioClientStreamFlags GetAudioClientStreamFlags() => AudioClientStreamFlags.Loopback | base.GetAudioClientStreamFlags();
}

internal sealed record RoutePlan(string? DesktopBus, string? MicrophoneBus, string[] Outputs, string[] Inputs, Dictionary<string, int>? Volumes = null)
{
    public void Validate()
    {
        var ids = Outputs.Concat(Inputs).Concat(new[] { DesktopBus, MicrophoneBus }.OfType<string>());
        if (ids.Any(id => !AudioService.ValidId(id))) throw new InvalidOperationException("ID de audio no válido.");
        if (DesktopBus != null && DesktopBus == MicrophoneBus) throw new InvalidOperationException("Usa dos cables virtuales distintos: sonido y micrófonos no pueden compartir el mismo canal.");
        if (Outputs.Any(id => id == DesktopBus || id == MicrophoneBus)) throw new InvalidOperationException("Un cable virtual no puede ser también una salida de escucha.");
        if (Outputs.Distinct().Count() != Outputs.Length || Inputs.Distinct().Count() != Inputs.Length) throw new InvalidOperationException("Hay dispositivos duplicados.");
        if (Outputs.Length > 0 && DesktopBus == null) throw new InvalidOperationException("Selecciona el cable virtual de sonido.");
        if (Inputs.Length > 0 && MicrophoneBus == null) throw new InvalidOperationException("Selecciona el cable virtual para la mezcla de micrófonos.");
    }
}

// The player reads each buffer independently. No output can consume another output's samples.
internal sealed class CaptureBuffer : IWaveProvider
{
    private readonly BufferedWaveProvider buffer;
    private readonly object gate = new();
    private readonly int maximumBytes;
    private readonly int targetBytes;
    private readonly byte[] discard;
    private readonly int prebufferBytes;
    private bool primed;
    private long underflows;
    private long trims;
    private long packets;
    public WaveFormat WaveFormat => buffer.WaveFormat;
    public CaptureBuffer(WaveFormat format)
    {
        buffer = new(format) { BufferDuration = TimeSpan.FromSeconds(1), DiscardOnBufferOverflow = true, ReadFully = false };
        maximumBytes = Math.Max(format.BlockAlign, format.AverageBytesPerSecond * 250 / 1000 / format.BlockAlign * format.BlockAlign);
        targetBytes = Math.Max(format.BlockAlign, format.AverageBytesPerSecond * 80 / 1000 / format.BlockAlign * format.BlockAlign);
        prebufferBytes = Math.Max(format.BlockAlign, format.AverageBytesPerSecond * 40 / 1000 / format.BlockAlign * format.BlockAlign);
        discard = new byte[buffer.BufferLength];
    }
    public void Add(byte[] bytes, int count)
    {
        lock (gate)
        {
            if (count == 0) return;
            packets++;
            var offset = 0;
            if (count > maximumBytes) { offset = (count - maximumBytes) / WaveFormat.BlockAlign * WaveFormat.BlockAlign; count -= offset; }
            // Keep recent frames rather than replaying a growing queue after a stall.
            if (buffer.BufferedBytes + count > maximumBytes)
            {
                var keep = Math.Max(0, targetBytes - count);
                var remove = Math.Max(0, buffer.BufferedBytes - keep) / WaveFormat.BlockAlign * WaveFormat.BlockAlign;
                if (remove > 0) buffer.Read(discard, 0, remove);
                trims++;
            }
            buffer.AddSamples(bytes, offset, count);
        }
    }
    public int Read(byte[] bytes, int offset, int count)
    {
        lock (gate)
        {
            if (!primed && buffer.BufferedBytes < Math.Max(prebufferBytes, count))
            { Array.Clear(bytes, offset, count); return count; }
            primed = true;
            var read = buffer.Read(bytes, offset, count);
            if (read < count)
            {
                Array.Clear(bytes, offset + read, count - read);
                underflows++; primed = false;
            }
            return count;
        }
    }
    public object Health()
    {
        lock (gate) return new { Packets = packets, Underflows = underflows, QueueTrims = trims, QueuedMilliseconds = buffer.BufferedDuration.TotalMilliseconds };
    }
}

internal sealed class ClampedSamples(ISampleProvider source) : ISampleProvider
{
    public WaveFormat WaveFormat => source.WaveFormat;
    public int Read(float[] buffer, int offset, int count)
    {
        var n = source.Read(buffer, offset, count);
        for (var i = offset; i < offset + n; i++) buffer[i] = Math.Clamp(buffer[i], -1f, 1f);
        return n;
    }
}

internal sealed class RoutingEngine : IDisposable
{
    private readonly List<MMDevice> devices = new();
    private readonly List<WasapiCapture> captures = new();
    private readonly List<WasapiOut> players = new();
    private readonly Dictionary<string, (VolumeSampleProvider Provider, float Scale)> volumes = new();
    private readonly Dictionary<string, CaptureBuffer> buffers = new();
    private readonly Dictionary<string, (MMDevice Device, WasapiOut Player, EventHandler<WaveInEventArgs> Handler)> outputRoutes = new();
    private readonly Dictionary<string, (MMDevice Device, WasapiCapture Capture, VolumeSampleProvider Provider)> inputRoutes = new();
    private readonly ConcurrentDictionary<object, byte> expectedStops = new();
    private readonly Dictionary<string, int> storedVolumes = new();
    private LowLatencyLoopback? desktopCapture;
    private MixingSampleProvider? microphoneMixer;
    private RoutePlan? configuration;
    private long captureOpenCount;
    private long playerOpenCount;
    private volatile bool stopping;
    public event Action<string>? Failed;
    public bool Running { get; private set; }
    public object Diagnostics() => new { Running, OutputCount = outputRoutes.Count, InputCount = inputRoutes.Count, CaptureOpenCount = captureOpenCount, PlayerOpenCount = playerOpenCount, Buffers = buffers.ToDictionary(pair => pair.Key, pair => pair.Value.Health()) };
    public (long Captures, long Players) StreamOpenCounts => (captureOpenCount, playerOpenCount);
    public (int Outputs, int Inputs) RouteCounts => (outputRoutes.Count, inputRoutes.Count);

    internal static float VolumeGain(int percent, float scale = 1f) => Math.Clamp(percent, 0, 100) / 100f * scale;
    public void SetVolume(string id, int percent)
    {
        storedVolumes[id] = Math.Clamp(percent, 0, 100);
        if (volumes.TryGetValue(id, out var volume)) volume.Provider.Volume = VolumeGain(percent, volume.Scale);
    }
    private VolumeSampleProvider WithVolume(string id, ISampleProvider source, RoutePlan plan, float scale = 1f)
    {
        var percent = storedVolumes.TryGetValue(id, out var stored) ? stored : 100;
        var provider = new VolumeSampleProvider(source) { Volume = VolumeGain(percent, scale) };
        volumes[id] = (provider, scale);
        return provider;
    }

    private MMDevice Open(string id, DataFlow flow)
    {
        using var enumerator = new MMDeviceEnumerator();
        var device = enumerator.GetDevice(id);
        if (device.State != DeviceState.Active || device.DataFlow != flow)
        {
            device.Dispose();
            throw new InvalidOperationException("Un dispositivo seleccionado no está activo o cambió de tipo. Actualiza la lista.");
        }
        devices.Add(device);
        return device;
    }

    internal static ISampleProvider Normalize(IWaveProvider source)
    {
        ISampleProvider samples = source.ToSampleProvider();
        if (samples.WaveFormat.Channels == 1) samples = new MonoToStereoSampleProvider(samples);
        else if (samples.WaveFormat.Channels != 2)
            throw new NotSupportedException("Configura este dispositivo en mono o estéreo en Sonido de Windows. No se admiten entradas multicanal.");
        if (samples.WaveFormat.SampleRate != 48000) samples = new WdlResamplingSampleProvider(samples, 48000);
        return samples;
    }

    private void Watch(WasapiCapture capture, string name)
    {
        captureOpenCount++;
        capture.RecordingStopped += (_, e) => { if (!stopping && !expectedStops.ContainsKey(capture)) Failed?.Invoke(name + ": " + (e.Exception?.Message ?? "La captura se detuvo.")); };
    }

    private WasapiOut Play(MMDevice device, IWaveProvider source)
    {
        var player = new WasapiOut(device, AudioClientShareMode.Shared, true, 60);
        players.Add(player);
        player.PlaybackStopped += (_, e) => { if (!stopping && !expectedStops.ContainsKey(player)) Failed?.Invoke("Salida detenida: " + (e.Exception?.Message ?? device.ID)); };
        try { player.Init(source); }
        catch
        {
            expectedStops[player] = 0;
            try { player.Dispose(); } catch { }
            players.Remove(player); expectedStops.TryRemove(player, out _); throw;
        }
        playerOpenCount++;
        return player;
    }

    public void Start(RoutePlan plan)
    {
        if (Running) throw new InvalidOperationException("Detén el mezclador antes de reiniciarlo.");
        plan.Validate(); stopping = false; configuration = plan;
        storedVolumes.Clear();
        if (plan.Volumes != null) foreach (var pair in plan.Volumes) storedVolumes[pair.Key] = pair.Value;
        try
        {
            if (plan.DesktopBus != null)
            {
                desktopCapture = new LowLatencyLoopback(Open(plan.DesktopBus, DataFlow.Render));
                captures.Add(desktopCapture); Watch(desktopCapture, "Sonido del sistema");
                foreach (var id in plan.Outputs) AddOutput(id);
            }
            if (plan.MicrophoneBus != null)
            {
                microphoneMixer = new MixingSampleProvider(WaveFormat.CreateIeeeFloatWaveFormat(48000, 2)) { ReadFully = true };
                foreach (var id in plan.Inputs) AddInput(id);
                // Empty mix intentionally produces silence, so OFF for every mic means no mic audio.
                Play(Open(plan.MicrophoneBus, DataFlow.Render), new SampleToWaveProvider(new ClampedSamples(microphoneMixer)));
            }
            foreach (var player in players) player.Play();
            foreach (var capture in captures) capture.StartRecording();
            Running = true;
        }
        catch { Stop(); throw; }
    }

    private void AddOutput(string id)
    {
        if (outputRoutes.ContainsKey(id)) return;
        if (desktopCapture == null || configuration == null) throw new InvalidOperationException("Configura el canal de sonido en Ajustes.");
        if (id == configuration.DesktopBus || id == configuration.MicrophoneBus) throw new InvalidOperationException("Un cable no puede ser una salida física.");
        MMDevice? device = null; WasapiOut? player = null; EventHandler<WaveInEventArgs>? handler = null;
        try
        {
            device = Open(id, DataFlow.Render);
            var buffer = new CaptureBuffer(desktopCapture.WaveFormat);
            player = Play(device, new SampleToWaveProvider(WithVolume(id, buffer.ToSampleProvider(), configuration)));
            handler = (_, e) => { if (!stopping) buffer.Add(e.Buffer, e.BytesRecorded); };
            desktopCapture.DataAvailable += handler;
            buffers["output:" + id] = buffer;
            if (Running) player.Play();
            outputRoutes.Add(id, (device, player, handler));
        }
        catch
        {
            if (handler != null) desktopCapture.DataAvailable -= handler;
            Release(player, null, device); buffers.Remove("output:" + id); volumes.Remove(id); throw;
        }
    }
    private void AddInput(string id)
    {
        if (inputRoutes.ContainsKey(id)) return;
        if (microphoneMixer == null || configuration == null) throw new InvalidOperationException("Configura el canal de micrófonos en Ajustes.");
        MMDevice? device = null; WasapiCapture? capture = null; VolumeSampleProvider? provider = null;
        try
        {
            device = Open(id, DataFlow.Capture);
            capture = new WasapiCapture(device, true, 40); captures.Add(capture); Watch(capture, "Micrófono");
            var buffer = new CaptureBuffer(capture.WaveFormat);
            capture.DataAvailable += (_, e) => { if (!stopping) buffer.Add(e.Buffer, e.BytesRecorded); };
            provider = WithVolume(id, Normalize(buffer), configuration);
            microphoneMixer.AddMixerInput(provider);
            buffers["input:" + id] = buffer;
            if (Running) capture.StartRecording();
            inputRoutes.Add(id, (device, capture, provider)); RebalanceInputs();
        }
        catch
        {
            if (provider != null) microphoneMixer.RemoveMixerInput(provider);
            Release(null, capture, device); buffers.Remove("input:" + id); volumes.Remove(id); throw;
        }
    }
    private void RebalanceInputs()
    {
        var scale = 1f / Math.Max(1, inputRoutes.Count);
        foreach (var pair in inputRoutes)
        {
            volumes[pair.Key] = (pair.Value.Provider, scale);
            pair.Value.Provider.Volume = VolumeGain(storedVolumes.TryGetValue(pair.Key, out var percent) ? percent : 100, scale);
        }
    }
    private void Release(WasapiOut? player, WasapiCapture? capture, MMDevice? device)
    {
        if (capture != null)
        {
            expectedStops[capture] = 0;
            try { capture.StopRecording(); capture.Dispose(); } catch { }
            captures.Remove(capture); expectedStops.TryRemove(capture, out _);
        }
        if (player != null)
        {
            expectedStops[player] = 0;
            try { player.Stop(); player.Dispose(); } catch { }
            players.Remove(player); expectedStops.TryRemove(player, out _);
        }
        if (device != null) { try { device.Dispose(); } catch { } devices.Remove(device); }
    }
    public void SetParticipation(string id, DataFlow flow, bool enabled)
    {
        if (!Running) throw new InvalidOperationException("El mezclador está detenido.");
        if (!AudioService.ValidId(id)) throw new InvalidOperationException("ID no válido.");
        if (flow == DataFlow.Render)
        {
            if (enabled) AddOutput(id);
            else if (outputRoutes.Remove(id, out var output))
            {
                if (desktopCapture != null) desktopCapture.DataAvailable -= output.Handler;
                Release(output.Player, null, output.Device); buffers.Remove("output:" + id); volumes.Remove(id);
            }
        }
        else if (flow == DataFlow.Capture)
        {
            if (enabled) AddInput(id);
            else if (inputRoutes.Remove(id, out var input))
            {
                microphoneMixer?.RemoveMixerInput(input.Provider);
                Release(null, input.Capture, input.Device); buffers.Remove("input:" + id); volumes.Remove(id); RebalanceInputs();
            }
        }
        else throw new InvalidOperationException("Tipo de dispositivo no válido.");
    }

    public void Stop()
    {
        stopping = true; Running = false;
        foreach (var capture in captures) { try { capture.StopRecording(); } catch { } }
        foreach (var player in players) { try { player.Stop(); } catch { } }
        foreach (var capture in captures) { try { capture.Dispose(); } catch { } }
        foreach (var player in players) { try { player.Dispose(); } catch { } }
        foreach (var device in devices) { try { device.Dispose(); } catch { } }
        captures.Clear(); players.Clear(); devices.Clear(); volumes.Clear(); buffers.Clear();
        outputRoutes.Clear(); inputRoutes.Clear(); expectedStops.Clear(); desktopCapture = null; microphoneMixer = null; configuration = null;
    }
    public void Dispose() => Stop();
}
