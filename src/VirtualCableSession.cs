using System.Diagnostics;
using System.Text.Json;
using NAudio.CoreAudioApi;

namespace AudioPanel11;

internal record SavedDefault(DataFlow Flow, Role Role, string? Id);
internal sealed class CableJournal
{
    public string[] OwnedIds { get; set; } = Array.Empty<string>();
    public SavedDefault[] Defaults { get; set; } = Array.Empty<SavedDefault>();
}

internal sealed class VirtualCableSession
{
    internal static readonly string JournalPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AudioPanel11", "cable-session.json");
    private readonly AudioService service = new();
    public bool Active => File.Exists(JournalPath);
    internal static bool OwnedFamily(string name) => System.Text.RegularExpressions.Regex.IsMatch(name, @"\((?:\d+- )?VB-Audio (?:Virtual Cable|Hi-Fi Cable)\)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    private static string? CurrentDefault(DataFlow flow, Role role)
    {
        try { using var enumerator = new MMDeviceEnumerator(); using var device = enumerator.GetDefaultAudioEndpoint(flow, role); return device.ID; } catch { return null; }
    }
    internal static SavedDefault[] CaptureDefaults()
    {
        using var enumerator = new MMDeviceEnumerator(); var routes = new List<SavedDefault>();
        foreach (var flow in new[] { DataFlow.Render, DataFlow.Capture })
        foreach (var role in new[] { Role.Console, Role.Multimedia, Role.Communications })
        {
            string? id = null;
            try { using var device = enumerator.GetDefaultAudioEndpoint(flow, role); id = device.ID; } catch { }
            routes.Add(new(flow, role, id));
        }
        return routes.ToArray();
    }
    private static void Trace(string message)
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(JournalPath)!); File.AppendAllText(Path.ChangeExtension(JournalPath, ".log"), DateTime.UtcNow.ToString("O") + " " + message + Environment.NewLine); } catch { }
    }

    private static void Command(params string[] args)
    {
        using var process = AudioHelper.Start(args);
        if (!process.WaitForExit(12000)) { try { process.Kill(); } catch { } throw new TimeoutException("Windows no confirmó la operación de audio."); }
        if (process.ExitCode != 0) throw new InvalidOperationException("El control de audio terminó con código " + process.ExitCode);
    }
    private static void SetDefault(string id, Role role, DataFlow flow)
    {
        if (!AudioService.ValidId(id)) throw new InvalidOperationException("ID de audio no válido.");
        Command("/SetDefault", id, ((int)role).ToString());
        if (!string.Equals(CurrentDefault(flow, role), id, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Windows no confirmó el dispositivo predeterminado.");
    }
    private void SetStates(IEnumerable<string> endpointIds, bool enabled)
    {
        var ids = endpointIds.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (ids.Length == 0) return;
        if (ids.Any(id => !AudioService.ValidId(id))) throw new Exception("ID no válido.");
        Command(ids.SelectMany(id => new[] { enabled ? "/Enable" : "/Disable", id }).ToArray());
        var watch = Stopwatch.StartNew();
        do
        {
            var state = service.Read();
            if (ids.All(id => state.Any(ep => ep.Id == id && ep.Disabled == !enabled))) return;
            Thread.Sleep(100);
        } while (watch.Elapsed < TimeSpan.FromSeconds(4));
        throw new InvalidOperationException("Windows no confirmó el estado de todos los canales virtuales.");
    }

    public (string Desktop, string Microphone) Begin(string? desktop, string? microphone)
    {
        using var lifecycleLock = new CableLock();
        Trace("Begin " + Thread.CurrentThread.GetApartmentState());
        if (Active) End(); // Recover an unfinished previous session before taking a fresh snapshot.
        var endpoints = service.Read();
        var source = endpoints.SingleOrDefault(ep => ep.Id == desktop && OwnedFamily(ep.Name) && ep.Name.StartsWith("CABLE Input (", StringComparison.OrdinalIgnoreCase) && ep.Flow == DataFlow.Render)
            ?? endpoints.FirstOrDefault(ep => ep.Flow == DataFlow.Render && OwnedFamily(ep.Name) && ep.Name.StartsWith("CABLE Input (", StringComparison.OrdinalIgnoreCase));
        var target = endpoints.SingleOrDefault(ep => ep.Id == microphone && OwnedFamily(ep.Name) && ep.Name.StartsWith("Hi-Fi Cable Input (", StringComparison.OrdinalIgnoreCase) && ep.Flow == DataFlow.Render)
            ?? endpoints.FirstOrDefault(ep => ep.Flow == DataFlow.Render && OwnedFamily(ep.Name) && ep.Name.StartsWith("Hi-Fi Cable Input (", StringComparison.OrdinalIgnoreCase));
        if (source == null || target == null) throw new InvalidOperationException("Faltan los dos controladores virtuales. Completa su instalación una vez y vuelve a abrir AudioPanel.");
        if (source.Id == target.Id) throw new InvalidOperationException("Los canales de sonido y micrófono deben ser distintos.");
        var families = new[] { source.Name[(source.Name.LastIndexOf('('))..], target.Name[(target.Name.LastIndexOf('('))..] };
        var owned = endpoints.Where(ep => OwnedFamily(ep.Name)).ToArray();
        var used = owned.Where(ep => families.Any(family => ep.Name.EndsWith(family, StringComparison.OrdinalIgnoreCase))).ToArray();
        var journal = new CableJournal { OwnedIds = owned.Select(ep => ep.Id).ToArray(), Defaults = CaptureDefaults() };
        Directory.CreateDirectory(Path.GetDirectoryName(JournalPath)!);
        File.WriteAllText(JournalPath + ".tmp", JsonSerializer.Serialize(journal)); File.Move(JournalPath + ".tmp", JournalPath, true);
        try
        {
            CableGuard.Launch();
            SetStates(owned.Except(used).Where(ep => !ep.Disabled).Select(ep => ep.Id), false);
            SetStates(used.Where(ep => ep.Disabled).Select(ep => ep.Id), true);
            Command(used.Where(ep => ep.Name.EndsWith(families[1], StringComparison.OrdinalIgnoreCase)).SelectMany(ep => new[] { "/SetDefaultFormat", ep.Id, "24", "48000", "2" }).ToArray());
            return (source.Id, target.Id);
        }
        catch { End(); throw; }
    }
    public void RouteDefaults(string desktop, string microphone)
    {
        var endpoints = service.Read();
        var target = endpoints.Single(ep => ep.Id == microphone);
        var family = target.Name[target.Name.LastIndexOf('(')..];
        var inputs = endpoints.Where(ep => ep.Flow == DataFlow.Capture && ep.State == DeviceState.Active && ep.Name.EndsWith(family, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (inputs.Length != 1) throw new InvalidOperationException("No se encontró la entrada virtual de micrófonos.");
        Command("/SetDefault", desktop, "all", "/SetDefault", inputs[0].Id, "all");
        if (CaptureDefaults().Any(route => route.Id != (route.Flow == DataFlow.Render ? desktop : inputs[0].Id))) throw new InvalidOperationException("Windows no confirmó los canales predeterminados.");
    }
    public void End()
    {
        using var lifecycleLock = new CableLock();
        Trace("End " + Thread.CurrentThread.GetApartmentState());
        if (!Active) return;
        var journal = JsonSerializer.Deserialize<CableJournal>(File.ReadAllText(JournalPath)) ?? throw new Exception("Registro de recuperación no válido.");
        var endpoints = service.Read();
        if (journal.OwnedIds.Any(id => !AudioService.ValidId(id))) throw new Exception("Registro de canales no válido.");
        var currentDefaults = CaptureDefaults(); var restore = new List<SavedDefault>();
        foreach (var saved in journal.Defaults)
        {
            var current = currentDefaults.First(route => route.Flow == saved.Flow && route.Role == saved.Role).Id;
            if (current != null && !journal.OwnedIds.Contains(current, StringComparer.OrdinalIgnoreCase)) continue; // Respect later manual changes.
            var original = endpoints.FirstOrDefault(ep => ep.Id == saved.Id && ep.State == DeviceState.Active && !journal.OwnedIds.Contains(ep.Id));
            original ??= endpoints.FirstOrDefault(ep => ep.Flow == saved.Flow && ep.State == DeviceState.Active && !MixerForm.IsVirtual(ep.Name));
            if (original == null) throw new InvalidOperationException("No hay un dispositivo físico disponible para restaurar el sonido. Los canales siguen activos para evitar perder la ruta.");
            restore.Add(new(saved.Flow, saved.Role, original.Id));
        }
        if (restore.Count > 0)
        {
            Command(restore.SelectMany(route => new[] { "/SetDefault", route.Id!, ((int)route.Role).ToString() }).ToArray());
            var actual = CaptureDefaults();
            if (restore.Any(route => actual.Single(check => check.Flow == route.Flow && check.Role == route.Role).Id != route.Id)) throw new InvalidOperationException("No se confirmó la restauración. Se conservan los canales activos.");
        }
        SetStates(endpoints.Where(ep => journal.OwnedIds.Contains(ep.Id) && OwnedFamily(ep.Name) && !ep.Disabled).Select(ep => ep.Id), false);
        File.Delete(JournalPath);
        Trace("Restored");
    }
}
