namespace AudioPanel11;
internal static class LifecycleTest
{
    public static string Run()
    {
        var session = new VirtualCableSession(); var service = new AudioService();
        var before = VirtualCableSession.CaptureDefaults(); var lines = new List<string>();
        for (var cycle = 0; cycle < 2; cycle++)
        {
            try
            {
                var buses = session.Begin(null, null); session.RouteDefaults(buses.Desktop, buses.Microphone);
                var now = VirtualCableSession.CaptureDefaults();
                if (now.Any(route => route.Flow == NAudio.CoreAudioApi.DataFlow.Render && route.Id != buses.Desktop)) throw new Exception("La salida virtual no se activó para todos los roles.");
                lines.Add($"Ciclo {cycle + 1}: canales habilitados y salida virtual confirmada.");
            }
            finally { session.End(); }
            if (!before.SequenceEqual(VirtualCableSession.CaptureDefaults())) throw new Exception("No se restauraron todos los dispositivos predeterminados.");
            var owned = service.Read().Where(ep => VirtualCableSession.OwnedFamily(ep.Name)).ToArray();
            if (owned.Length < 4 || owned.Any(ep => !ep.Disabled)) throw new Exception("No se deshabilitaron todos los endpoints propios.");
            if (session.Active) throw new Exception("Quedó una sesión sin restaurar.");
            lines.Add($"Ciclo {cycle + 1}: {owned.Length} endpoints propios deshabilitados y seis roles originales restaurados.");
        }
        return string.Join(Environment.NewLine, lines);
    }
}
