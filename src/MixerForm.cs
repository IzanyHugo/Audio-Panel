using System.Diagnostics;
using System.Text.Json;
using NAudio.CoreAudioApi;

namespace AudioPanel11;

internal sealed class MixerSettings
{
    public string? DesktopBus { get; set; }
    public string? MicrophoneBus { get; set; }
    public HashSet<string> Selected { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, int> Volumes { get; set; } = new();
    public bool InitialRenderInitialized { get; set; }
    public bool InitialCaptureInitialized { get; set; }
}
internal sealed record BusChoice(string? Id, string Name) { public override string ToString() => Name; }

internal sealed class MixerForm : Form
{
    private readonly AudioService service = new();
    private readonly AudioWorker audioWorker = new();
    private readonly EndpointMonitor endpointMonitor = new();
    private readonly VirtualCableSession cableSession = new();
    private bool sessionReady;
    private readonly SemaphoreSlim operations = new(1, 1);
    private readonly SemaphoreSlim fileWrites = new(1, 1);
    private readonly System.Windows.Forms.Timer saveTimer = new() { Interval = 400 };
    private readonly HashSet<string> pendingRoutes = new();
    private readonly FlowLayoutPanel outputs = DeviceList();
    private readonly FlowLayoutPanel inputs = DeviceList();
    private readonly Dictionary<string, DeviceCard> cards = new();
    private readonly ToolTip tips = new();
    private readonly Button run = ActionButton("Iniciar audio", true);
    private readonly Button config = ActionButton("Ajustes");
    private readonly Label activity = new() { AutoSize = false, Width = 88, Height = 30, TextAlign = ContentAlignment.MiddleCenter, Text = "EN PAUSA", ForeColor = Color.FromArgb(105, 115, 128) };
    private readonly Label status = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, ForeColor = Color.FromArgb(106, 116, 130), Text = "Elige tus dispositivos y pulsa Iniciar audio.", Font = new Font("Segoe UI", 9) };
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    private readonly string settingsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AudioPanel11", "mixer.json");
    private MixerSettings settings = new();
    private RoutingEngine? engine;
    private List<Endpoint> inventory = new();
    private string deviceSignature = "\0";
    private bool updating;
    private bool refreshRequested;
    private bool switching;
    private bool closing;
    private bool shutdownComplete;
    public bool InventoryReady { get; private set; }
    private double lastRouteMilliseconds;
    private int diagnosticTicks;
    internal static bool IsVirtual(string name) => name.Contains("CABLE", StringComparison.OrdinalIgnoreCase) || name.Contains("Voicemeeter", StringComparison.OrdinalIgnoreCase);

    public MixerForm(bool autoStart = true)
    {
        Text = "AudioPanel 11 · DI-SALA"; ClientSize = new Size(940, 680); MinimumSize = new Size(760, 520);
        Font = new Font("Segoe UI", 10); ForeColor = Color.FromArgb(34, 45, 58); BackColor = Color.FromArgb(244, 246, 249);
        StartPosition = FormStartPosition.CenterScreen; AutoScaleMode = AutoScaleMode.Dpi;
        try { if (File.Exists(settingsPath)) settings = JsonSerializer.Deserialize<MixerSettings>(File.ReadAllText(settingsPath)) ?? new(); } catch { }
        settings.Selected ??= new(); settings.Volumes ??= new();

        var header = new Panel { Dock = DockStyle.Top, Height = 112, Padding = new Padding(24, 18, 24, 12) };
        var heading = new Panel { Dock = DockStyle.Fill };
        heading.Controls.Add(new Label { Text = "AudioPanel", Dock = DockStyle.Fill, Font = new Font("Segoe UI", 23, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft });
        heading.Controls.Add(new Label { Text = "Tu audio, a tu manera", Dock = DockStyle.Bottom, Height = 24, ForeColor = Color.FromArgb(112, 121, 135), Font = new Font("Segoe UI", 10) });
        var actions = new FlowLayoutPanel { Dock = DockStyle.Right, Width = 350, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Padding = new Padding(0, 12, 0, 0) };
        config.Click += (_, _) => ShowSettings();
        var refresh = ActionButton("↻"); refresh.Width = 42; refresh.AccessibleName = "Actualizar dispositivos"; tips.SetToolTip(refresh, "Actualizar dispositivos"); refresh.Click += (_, _) => RefreshDevices();
        actions.Controls.Add(config); actions.Controls.Add(refresh); actions.Controls.Add(run); actions.Controls.Add(activity);
        header.Controls.Add(heading); header.Controls.Add(actions);

        var columns = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = new Padding(24, 0, 24, 8) };
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50)); columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        columns.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        columns.Controls.Add(Section("Salidas", "Dónde quieres escuchar", outputs, new Padding(0, 0, 10, 0)), 0, 0);
        columns.Controls.Add(Section("Entradas", "Qué micrófonos quieres mezclar", inputs, new Padding(10, 0, 0, 0)), 1, 0);

        var footer = new Panel { Dock = DockStyle.Bottom, Height = 50, Padding = new Padding(24, 0, 24, 8) };
        footer.Controls.Add(status); footer.Controls.Add(new Label { Text = "DI-SALA", Dock = DockStyle.Right, Width = 88, TextAlign = ContentAlignment.MiddleRight, Font = new Font("Segoe UI", 10, FontStyle.Bold), ForeColor = Color.FromArgb(0, 124, 114) });
        Controls.Add(columns); Controls.Add(footer); Controls.Add(header);
        run.Click += async (_, _) => await SetRunningAsync(engine == null);
        saveTimer.Tick += async (_, _) => { saveTimer.Stop(); await FlushSettingsAsync(); };
        timer.Tick += async (_, _) => { await RefreshDevicesAsync(); if (++diagnosticTicks % 3 == 0) await WriteDiagnosticsAsync(); };
        endpointMonitor.Changed += () =>
        {
            if (closing || !IsHandleCreated) return;
            try { BeginInvoke(new Action(RefreshDevices)); } catch (InvalidOperationException) { }
        };
        Shown += async (_, _) => { try { await endpointMonitor.StartAsync(); } catch (Exception ex) { status.Text = "Avisos de dispositivos no disponibles: " + ex.Message; } await RefreshDevicesAsync(); if (!closing) timer.Start(); if (autoStart && !closing) await SetRunningAsync(true); };
        FormClosing += (_, e) => { if (!shutdownComplete) { e.Cancel = true; if (!closing) _ = ShutdownAsync(); } };
        FormClosed += (_, _) => { timer.Dispose(); saveTimer.Dispose(); tips.Dispose(); audioWorker.Dispose(); };
    }
    private static Button ActionButton(string text, bool primary = false)
    {
        var button = new Button { Text = text, Width = primary ? 120 : 80, Height = 34, FlatStyle = FlatStyle.Flat, Margin = new Padding(4, 0, 0, 0), BackColor = primary ? Color.FromArgb(0, 124, 114) : Color.White, ForeColor = primary ? Color.White : Color.FromArgb(65, 76, 90), Cursor = Cursors.Hand };
        button.FlatAppearance.BorderSize = primary ? 0 : 1; button.FlatAppearance.BorderColor = Color.FromArgb(220, 226, 233); return button;
    }
    private static FlowLayoutPanel DeviceList()
    {
        var list = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(0, 4, 0, 0) };
        list.ClientSizeChanged += (_, _) => { foreach (Control card in list.Controls) card.Width = Math.Max(220, list.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 2); };
        return list;
    }
    private static Panel Section(string title, string subtitle, Control list, Padding margin)
    {
        var panel = new Panel { Dock = DockStyle.Fill, Margin = margin };
        var titlePanel = new Panel { Dock = DockStyle.Top, Height = 65 };
        titlePanel.Controls.Add(new Label { Text = title, Dock = DockStyle.Fill, Font = new Font("Segoe UI", 15, FontStyle.Bold), TextAlign = ContentAlignment.BottomLeft });
        titlePanel.Controls.Add(new Label { Text = subtitle, Dock = DockStyle.Bottom, Height = 28, ForeColor = Color.FromArgb(112, 121, 135), Font = new Font("Segoe UI", 9) });
        panel.Controls.Add(list); panel.Controls.Add(titlePanel); return panel;
    }
    private void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "No se pudo abrir"); }
    }
    private ComboBox BusPicker(string? id)
    {
        var picker = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        picker.Items.Add(new BusChoice(null, "Sin configurar"));
        foreach (var ep in inventory.Where(ep => ep.Flow == DataFlow.Render && ep.State == DeviceState.Active && IsVirtual(ep.Name) && !ep.Name.Contains("16ch", StringComparison.OrdinalIgnoreCase))) picker.Items.Add(new BusChoice(ep.Id, ep.Name));
        picker.SelectedIndex = 0;
        for (var i = 1; i < picker.Items.Count; i++) if (picker.Items[i] is BusChoice choice && choice.Id == id) picker.SelectedIndex = i;
        return picker;
    }
    private async void ShowSettings()
    {
        if (switching || closing) return;
        await RefreshDevicesAsync();
        if (closing) return;
        using var form = new Form { Text = "Ajustes · DI-SALA", ClientSize = new Size(650, 470), MinimumSize = new Size(650, 470), StartPosition = FormStartPosition.CenterParent, Font = Font, BackColor = BackColor };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7, Padding = new Padding(24) };
        var desktop = BusPicker(settings.DesktopBus); var microphones = BusPicker(settings.MicrophoneBus);
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        layout.Controls.Add(new Label { Text = "Canal de sonido del PC", AutoSize = true }, 0, 0); layout.Controls.Add(desktop, 0, 1);
        layout.Controls.Add(new Label { Text = "Canal para la mezcla de micrófonos", AutoSize = true }, 0, 2); layout.Controls.Add(microphones, 0, 3);
        layout.Controls.Add(new Label { Dock = DockStyle.Fill, Text = "Usa dos cables virtuales distintos.\n\nEn Windows: CABLE Input como salida de sonido.\nEn tus aplicaciones: Hi-Fi Cable Output como micrófono.\nConfigura ambos extremos de Hi-Fi Cable a 48 kHz.\n\nMantén AudioPanel abierto mientras lo utilizas.", ForeColor = Color.FromArgb(105, 115, 128) }, 0, 4);
        var tools = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        var windows = ActionButton("Sonido de Windows"); windows.Width = 160; windows.Click += (_, _) => OpenUrl("ms-settings:sound"); tools.Controls.Add(windows);
        var devices = ActionButton("Dispositivos…"); devices.Width = 125; devices.Click += async (_, _) => { await SetRunningAsync(false); using var manager = new MainForm(); manager.ShowDialog(form); await RefreshDevicesAsync(); }; tools.Controls.Add(devices);
        var help = ActionButton("Controladores"); help.Width = 125; help.Click += (_, _) => { MessageBox.Show(form, "VB-CABLE y Hi-Fi Cable pertenecen a VB-Audio y son donationware. Consulta su licencia para uso profesional. La instalación de controladores se realiza desde sus paquetes oficiales. Más información en la web del proveedor.", "VB-Audio · Controladores"); OpenUrl("https://vb-audio.com/Cable/"); }; tools.Controls.Add(help);
        layout.Controls.Add(tools, 0, 5);
        var save = ActionButton("Guardar", true); save.Dock = DockStyle.Right;
        save.Click += async (_, _) =>
        {
            var source = (desktop.SelectedItem as BusChoice)?.Id; var target = (microphones.SelectedItem as BusChoice)?.Id;
            if (source != null && source == target) { MessageBox.Show(form, "Selecciona dos cables distintos.", "Revisa los canales"); return; }
            var restart = engine != null;
            if (source != settings.DesktopBus || target != settings.MicrophoneBus)
            { save.Enabled = false; await SetRunningAsync(false); settings.DesktopBus = source; settings.MicrophoneBus = target; Save(); if (restart) await SetRunningAsync(true); }
            form.Close();
        };
        layout.Controls.Add(save, 0, 6); form.Controls.Add(layout); form.ShowDialog(this);
    }
    private void Save()
    {
        if (closing) return;
        saveTimer.Stop(); saveTimer.Start();
    }
    private async Task FlushSettingsAsync()
    {
        var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
        await fileWrites.WaitAsync();
        try
        {
            await Task.Run(() => { Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!); File.WriteAllText(settingsPath + ".tmp", json); File.Move(settingsPath + ".tmp", settingsPath, true); });
        }
        catch (Exception ex) { if (!IsDisposed) status.Text = "No se pudo guardar: " + ex.Message; }
        finally { fileWrites.Release(); }
    }
    private async Task WriteDiagnosticsAsync()
    {
        var current = engine;
        if (current == null || switching || closing) return;
        try
        {
            var json = await audioWorker.InvokeAsync(() => JsonSerializer.Serialize(new { TimestampUtc = DateTime.UtcNow, ProcessId = Environment.ProcessId, LastRouteChangeMilliseconds = lastRouteMilliseconds, Audio = current.Diagnostics() }, new JsonSerializerOptions { WriteIndented = true }));
            await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(settingsPath)!, "audio-health.json"), json);
        }
        catch { }
    }
    private int StoredVolume(string id) => settings.Volumes.TryGetValue(id, out var percent) ? Math.Clamp(percent, 0, 100) : 100;
    private void RefreshDevices() => _ = RefreshDevicesAsync();
    private async Task RefreshDevicesAsync()
    {
        refreshRequested = true;
        if (updating || closing || switching) return; updating = true; refreshRequested = false;
        try
        {
            inventory = await endpointMonitor.ReadAsync();
            if (closing || IsDisposed) return;
            InventoryReady = true;
            var connected = inventory.Where(ep => ep.State == DeviceState.Active && !IsVirtual(ep.Name)).ToList();
            if (engine != null)
            {
                var needed = settings.Selected.Concat(new[] { settings.DesktopBus, settings.MicrophoneBus }.OfType<string>());
                if (needed.Any(id => !inventory.Any(ep => ep.Id == id && ep.State == DeviceState.Active))) { await SetRunningAsync(false); status.Text = "Se desconectó un dispositivo. Revisa tu selección."; }
            }
            if (settings.Selected.RemoveWhere(id => !connected.Any(ep => ep.Id == id)) > 0) Save();
            InitializeDefaultRoutes(connected);
            var signature = string.Join("|", connected.Select(ep => ep.Id + ep.Name));
            if (signature == deviceSignature) return;
            deviceSignature = signature;
            outputs.SuspendLayout(); inputs.SuspendLayout();
            try
            {
                foreach (var card in cards.Values) card.Dispose(); cards.Clear(); outputs.Controls.Clear(); inputs.Controls.Clear();
                foreach (var ep in connected)
                {
                    var list = ep.Flow == DataFlow.Render ? outputs : inputs;
                    var card = new DeviceCard(ep, tips) { Width = Math.Max(220, list.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 2) };
                    card.SetValues(settings.Selected.Contains(ep.Id), StoredVolume(ep.Id));
                    card.SetPending(pendingRoutes.Contains(ep.Id));
                    card.ParticipationChanged += async selected => await ChangeRouteAsync(ep, selected, card);
                    card.VolumeChanged += async percent =>
                    {
                        settings.Volumes[ep.Id] = percent; Save(); var current = engine;
                        if (current != null) try { await audioWorker.InvokeAsync(() => current.SetVolume(ep.Id, percent)); } catch (Exception ex) { if (!closing) status.Text = ex.Message; }
                    };
                    cards.Add(ep.Id, card); list.Controls.Add(card);
                }
                if (outputs.Controls.Count == 0) outputs.Controls.Add(Empty("No hay salidas conectadas"));
                if (inputs.Controls.Count == 0) inputs.Controls.Add(Empty("No hay micrófonos conectados"));
            }
            finally { outputs.ResumeLayout(); inputs.ResumeLayout(); }
        }
        catch (Exception ex) { if (!closing) { await SetRunningAsync(false); status.Text = "No se pudo actualizar: " + ex.Message; } }
        finally
        {
            updating = false;
            if (refreshRequested && !closing && !switching) BeginInvoke(new Action(RefreshDevices));
        }
    }
    private void InitializeDefaultRoutes(IReadOnlyCollection<Endpoint> connected)
    {
        foreach (var (flow, role) in new[] { (DataFlow.Render, Role.Multimedia), (DataFlow.Capture, Role.Communications) })
        {
            var initialized = flow == DataFlow.Render ? settings.InitialRenderInitialized : settings.InitialCaptureInitialized;
            if (initialized) continue;
            var candidates = connected.Where(ep => ep.Flow == flow).ToArray();
            if (settings.Selected.Any(id => candidates.Any(ep => ep.Id == id)))
            {
                if (flow == DataFlow.Render) settings.InitialRenderInitialized = true; else settings.InitialCaptureInitialized = true;
                Save(); continue;
            }
            if (candidates.Length == 0) continue;
            using var enumerator = new MMDeviceEnumerator();
            string? id = null;
            try { using var device = enumerator.GetDefaultAudioEndpoint(flow, role); id = device.ID; } catch { }
            var choiceId = SelectInitialEndpoint(connected, flow, id);
            if (choiceId == null) continue;
            settings.Selected.Add(choiceId);
            if (flow == DataFlow.Render) settings.InitialRenderInitialized = true; else settings.InitialCaptureInitialized = true;
            Save();
        }
    }
    internal static string? SelectInitialEndpoint(IEnumerable<Endpoint> endpoints, DataFlow flow, string? defaultId)
    {
        var candidates = endpoints.Where(ep => ep.Flow == flow && ep.State == DeviceState.Active && !IsVirtual(ep.Name)).ToArray();
        return candidates.FirstOrDefault(ep => ep.Id == defaultId)?.Id ?? candidates.FirstOrDefault()?.Id;
    }
    private static Label Empty(string text) => new() { Text = text, Height = 70, Width = 300, ForeColor = Color.FromArgb(112, 121, 135), TextAlign = ContentAlignment.MiddleCenter };
    private async Task ChangeRouteAsync(Endpoint ep, bool selected, DeviceCard card)
    {
        if (closing || switching || !pendingRoutes.Add(ep.Id)) return;
        if (selected) settings.Selected.Add(ep.Id); else settings.Selected.Remove(ep.Id);
        Save(); var current = engine;
        if (current == null) { pendingRoutes.Remove(ep.Id); status.Text = "Selección guardada. Pulsa Iniciar audio."; return; }
        card.SetPending(true);
        try
        {
            var result = await audioWorker.InvokeAsync(() =>
            {
                var watch = Stopwatch.StartNew(); current.SetParticipation(ep.Id, ep.Flow, selected);
                return (Counts: current.RouteCounts, Milliseconds: watch.Elapsed.TotalMilliseconds);
            });
            lastRouteMilliseconds = result.Milliseconds;
            if (ReferenceEquals(engine, current) && !closing) status.Text = $"{result.Counts.Outputs} salidas y {result.Counts.Inputs} micrófonos activos · Volumen independiente en cada tarjeta.";
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(engine, current) && !closing)
            {
                if (selected) settings.Selected.Remove(ep.Id); else settings.Selected.Add(ep.Id);
                Save(); if (!card.IsDisposed) card.SetValues(!selected, StoredVolume(ep.Id)); status.Text = "No se pudo cambiar este dispositivo: " + ex.Message;
            }
        }
        finally { pendingRoutes.Remove(ep.Id); if (!card.IsDisposed) card.SetPending(false); }
    }
    internal void StartConfigured() => _ = SetRunningAsync(true);
    private async Task SetRunningAsync(bool start)
    {
        await operations.WaitAsync();
        if (closing && start) { operations.Release(); return; }
        switching = true; run.Enabled = false; config.Enabled = false; outputs.Enabled = false; inputs.Enabled = false;
        var previous = engine; engine = null; activity.Text = start ? "ABRIENDO…" : "PAUSANDO…";
        try
        {
            await audioWorker.InvokeAsync(() => previous?.Dispose());
            if (!start)
            {
                status.Text = "Audio en pausa. Para escuchar sin AudioPanel, selecciona tus altavoces en Windows."; return;
            }
            if (!sessionReady)
            {
                status.Text = "Activando canales virtuales…";
                var buses = await Task.Run(() => cableSession.Begin(settings.DesktopBus, settings.MicrophoneBus));
                settings.DesktopBus = buses.Desktop; settings.MicrophoneBus = buses.Microphone; sessionReady = true; Save();
            }
            var selected = settings.Selected.ToArray(); var levels = new Dictionary<string, int>(settings.Volumes);
            var desktopId = settings.DesktopBus; var microphoneId = settings.MicrophoneBus;
            var candidate = new RoutingEngine(); engine = candidate;
            candidate.Failed += message =>
            {
                if (!IsHandleCreated || IsDisposed || closing) return;
                try { BeginInvoke(new Action(async () => { if (ReferenceEquals(engine, candidate)) { await SetRunningAsync(false); if (!closing) status.Text = message; } })); } catch (InvalidOperationException) { }
            };
            var counts = await audioWorker.InvokeAsync(() =>
            {
                var available = service.Read(); var chosen = available.Where(ep => selected.Contains(ep.Id)).ToArray();
                if (selected.Any(id => !chosen.Any(ep => ep.Id == id && ep.State == DeviceState.Active))) throw new InvalidOperationException("Un dispositivo ya no está disponible. Actualiza la lista.");
                if (chosen.Any(ep => IsVirtual(ep.Name))) throw new InvalidOperationException("Los cables se configuran desde Ajustes.");
                if (desktopId == null && microphoneId == null) throw new InvalidOperationException("Abre Ajustes para configurar los canales virtuales.");
                candidate.Start(new RoutePlan(desktopId, microphoneId, chosen.Where(ep => ep.Flow == DataFlow.Render).Select(ep => ep.Id).ToArray(), chosen.Where(ep => ep.Flow == DataFlow.Capture).Select(ep => ep.Id).ToArray(), levels));
                return candidate.RouteCounts;
            });
            await Task.Run(() => cableSession.RouteDefaults(desktopId!, microphoneId!));
            status.Text = $"{counts.Outputs} salidas y {counts.Inputs} micrófonos activos · Ajusta cada volumen en su tarjeta.";
        }
        catch (Exception ex)
        {
            var failed = engine; engine = null;
            try { await audioWorker.InvokeAsync(() => failed?.Dispose()); } catch { }
            if (sessionReady)
            {
                try { await Task.Run(cableSession.End); sessionReady = false; }
                catch (Exception cleanup) { if (!closing) status.Text = "No se pudo restaurar el audio: " + cleanup.Message; }
            }
            if (!closing) { status.Text = ex.Message; MessageBox.Show(this, ex.Message, "Revisa la configuración", MessageBoxButtons.OK, MessageBoxIcon.Information); }
        }
        finally
        {
            run.Text = engine != null ? "Pausar" : "Iniciar audio";
            activity.Text = engine != null ? "● ACTIVO" : "EN PAUSA";
            activity.ForeColor = engine != null ? Color.FromArgb(0, 124, 114) : Color.FromArgb(105, 115, 128);
            switching = false; run.Enabled = !closing; config.Enabled = !closing; outputs.Enabled = !closing; inputs.Enabled = !closing;
            operations.Release();
            if (refreshRequested && !closing) RefreshDevices();
        }
    }
    private async Task ShutdownAsync()
    {
        closing = true; timer.Stop(); saveTimer.Stop();
        await SetRunningAsync(false); await FlushSettingsAsync();
        if (sessionReady)
        {
            status.Text = "Restaurando dispositivos y apagando canales…";
            try { await Task.Run(cableSession.End); sessionReady = false; }
            catch (Exception ex) { MessageBox.Show(this, "No se completó la restauración: " + ex.Message + "\nLa recuperación se intentará al volver a abrir AudioPanel.", "DI-SALA · Restauración de audio", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }
        try { await endpointMonitor.CloseAsync(); } catch { }
        shutdownComplete = true; Close();
    }
}
