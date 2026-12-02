using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using NAudio.CoreAudioApi;

namespace AudioPanel11;

internal record Endpoint(string Id, string Name, DataFlow Flow, DeviceState State)
{
    public bool Disabled => (State & DeviceState.Disabled) != 0;
    public bool Visible => (State & (DeviceState.NotPresent | DeviceState.Unplugged)) == 0
        && (State & (DeviceState.Active | DeviceState.Disabled)) != 0;
    public string Status => Disabled ? "OFF · Deshabilitado" : State.HasFlag(DeviceState.Active) ? "ON · Activo" : State.HasFlag(DeviceState.Unplugged) ? "ON · Desconectado" : "No presente";
}

internal sealed class AudioService
{
    public static bool ValidId(string id) => Regex.IsMatch(id, @"^\{0\.0\.[01]\.00000000\}\.\{[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\}$", RegexOptions.CultureInvariant);
    public List<Endpoint> Read()
    {
        using var enumerator = new MMDeviceEnumerator();
        var result = new List<Endpoint>();
        foreach (var flow in new[] { DataFlow.Capture, DataFlow.Render })
        {
            foreach (var device in enumerator.EnumerateAudioEndPoints(flow, DeviceState.All))
            {
                using (device)
                {
                    string name;
                    try { name = device.FriendlyName; } catch { name = "Endpoint sin nombre"; }
                    result.Add(new(device.ID, name, flow, device.State));
                }
            }
        }
        if (result.Select(x => x.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != result.Count)
            throw new InvalidOperationException("Windows devolvió IDs duplicados; se bloquea el control.");
        return result.OrderBy(x => x.Flow).ThenBy(x => x.Name).ToList();
    }
    public async Task SetEnabled(string id, bool enabled)
    {
        if (!ValidId(id)) throw new InvalidOperationException("ID no reconocido. No se ejecutó ninguna acción.");
        var before = Read();
        var target = before.SingleOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("El endpoint ya no existe. Actualiza la lista.");
        if (target.State.HasFlag(DeviceState.NotPresent)) throw new InvalidOperationException("Endpoint no presente; conecta el dispositivo antes de cambiarlo.");
        if (target.Disabled == !enabled) return;
        using var process = AudioHelper.Start(enabled ? "/Enable" : "/Disable", id);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            try { process.Kill(); } catch { }
            throw new TimeoutException("El auxiliar no respondió. Actualiza para comprobar el estado antes de reintentar.");
        }
        if (process.ExitCode != 0) throw new InvalidOperationException($"El auxiliar terminó con código {process.ExitCode}.");
        for (var attempt = 0; attempt < 16; attempt++)
        {
            await Task.Delay(250);
            var after = Read();
            var changedOthers = before.Where(x => x.Id != id).Any(x => after.Any(y => y.Id == x.Id && y.Disabled != x.Disabled));
            if (changedOthers) throw new InvalidOperationException("Se detectó otro cambio de estado simultáneo. Revisa la lista de dispositivos.");
            var current = after.SingleOrDefault(x => x.Id == id);
            if (current != null && current.Disabled == !enabled) return;
        }
        throw new InvalidOperationException("Windows no confirmó el cambio. Puede faltar permiso o el controlador no admitirlo. Prueba Ejecutar como administrador y revisa el estado.");
    }
}

internal sealed class MainForm : Form
{
    private readonly AudioService service = new();
    private readonly EndpointMonitor endpointMonitor = new();
    private readonly DataGridView grid = new() { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false };
    private readonly Label status = new() { Dock = DockStyle.Bottom, Height = 48, Padding = new Padding(10), AutoEllipsis = true };
    private readonly Button refresh = new() { Text = "Actualizar", AutoSize = true };
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    private bool busy;
    private bool reloading;
    private bool reloadPending;
    private bool closing;
    private bool closed;
    private string inventorySignature = "\0";
    public MainForm()
    {
        Text = "Dispositivos de Windows · AudioPanel · DI-SALA"; ClientSize = new Size(740, 470); MinimumSize = new Size(560, 340);
        Font = new Font("Segoe UI", 10); StartPosition = FormStartPosition.CenterScreen;
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 52, Padding = new Padding(8) };
        top.Controls.Add(refresh);
        top.Controls.Add(new Label { Text = "ON/OFF habilita el endpoint · no cambia el volumen", AutoSize = true, Padding = new Padding(8) });
        grid.Columns.Add("flow", "Tipo"); grid.Columns.Add("name", "Dispositivo"); grid.Columns.Add("state", "Estado");
        grid.Columns.Add(new DataGridViewButtonColumn { Name = "toggle", HeaderText = "Acción", FillWeight = 55 });
        grid.Columns.Add("id", "ID único"); grid.Columns["id"]!.Visible = false;
        grid.Columns["flow"]!.FillWeight = 55; grid.Columns["name"]!.FillWeight = 170;
        grid.CellToolTipTextNeeded += (_, e) => { if (e.RowIndex >= 0) e.ToolTipText = grid.Rows[e.RowIndex].Tag is Endpoint ep ? ep.Id : ""; };
        grid.CellContentClick += async (_, e) => { if (e.RowIndex >= 0 && e.ColumnIndex == grid.Columns["toggle"]!.Index && grid.Rows[e.RowIndex].Tag is Endpoint ep) await Toggle(ep); };
        var menu = new ContextMenuStrip();
        menu.Items.Add("Copiar ID único", null, (_, _) => { if (grid.CurrentRow?.Tag is Endpoint ep) Clipboard.SetText(ep.Id); }); grid.ContextMenuStrip = menu;
        var signature = new Label { Text = "DI-SALA", Dock = DockStyle.Bottom, Height = 26, TextAlign = ContentAlignment.MiddleRight, Padding = new Padding(0, 0, 12, 0), ForeColor = Color.DimGray };
        Controls.Add(grid); Controls.Add(status); Controls.Add(top); Controls.Add(signature);
        refresh.Click += async (_, _) => await ReloadAsync(); timer.Tick += async (_, _) => await ReloadAsync();
        endpointMonitor.Changed += () =>
        {
            if (closing || !IsHandleCreated) return;
            try { BeginInvoke(new Action(async () => await ReloadAsync())); } catch (InvalidOperationException) { }
        };
        Shown += async (_, _) => { try { await endpointMonitor.StartAsync(); } catch { } await ReloadAsync(); if (!closing) timer.Start(); };
        FormClosing += async (_, e) =>
        {
            if (closed) return;
            e.Cancel = true; if (closing) return;
            closing = true; timer.Stop();
            try { await endpointMonitor.CloseAsync(); } catch { }
            closed = true; Close();
        };
        FormClosed += (_, _) => timer.Dispose();
    }
    private async Task ReloadAsync(bool keepMessage = false)
    {
        reloadPending = true;
        if (busy || reloading || closing) return;
        reloading = true; reloadPending = false;
        try
        {
            var selected = (grid.CurrentRow?.Tag as Endpoint)?.Id;
            var snapshot = await endpointMonitor.ReadAsync();
            if (closing || IsDisposed) return;
            var endpoints = snapshot.Where(ep => ep.Visible).ToList();
            var signature = string.Join("|", endpoints.Select(ep => ep.Id + ep.Name + ep.State));
            if (signature == inventorySignature) return;
            inventorySignature = signature; grid.Rows.Clear();
            foreach (var ep in endpoints)
            {
                var i = grid.Rows.Add(ep.Flow == DataFlow.Capture ? "ENTRADA" : "SALIDA", ep.Name, ep.Status, ep.Disabled ? "Poner ON" : "Poner OFF", ep.Id);
                grid.Rows[i].Tag = ep;
                if (ep.State.HasFlag(DeviceState.NotPresent)) grid.Rows[i].DefaultCellStyle.ForeColor = Color.Gray;
                if (ep.Id == selected) grid.CurrentCell = grid.Rows[i].Cells[1];
            }
            if (!keepMessage) status.Text = $"{endpoints.Count} dispositivos · Cambios automáticos al conectar o desconectar";
        }
        catch (Exception ex) { status.Text = "Error al detectar: " + ex.Message; }
        finally
        {
            reloading = false;
            if (reloadPending && !closing && !busy) BeginInvoke(new Action(async () => await ReloadAsync()));
        }
    }
    private async Task Toggle(Endpoint endpoint)
    {
        if (busy) return;
        busy = true; grid.Enabled = false; refresh.Enabled = false; timer.Stop(); status.Text = "Aplicando cambio…";
        string message;
        try { await Task.Run(() => service.SetEnabled(endpoint.Id, endpoint.Disabled)); message = "Cambio confirmado por Windows: " + endpoint.Name; }
        catch (Exception ex) { message = ex.Message; MessageBox.Show(this, message, "No se confirmó el cambio", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        finally { busy = false; grid.Enabled = true; refresh.Enabled = true; }
        await ReloadAsync(); if (!closing) { status.Text = message; timer.Start(); }
    }
}

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length == 3 && args[0] == "--guard-cables") { CableGuard.WaitForOwner(int.Parse(args[1]), long.Parse(args[2])); return; }
        using var instance = args.Length == 0 || (args.Length == 1 && args[0] == "--start-mixer") ? new Mutex(false, "Local\\AudioPanel11-DI-SALA") : null;
        if (instance != null && !instance.WaitOne(0)) { SingleInstance.Activate(); return; }
        if (args.Length == 1 && args[0] == "--start-mixer")
        {
            ApplicationConfiguration.Initialize();
            using var mixer = new MixerForm();
            Application.Run(mixer);
            return;
        }
        if (args.Length > 0)
        {
            var output = args.Length > 1 ? args[1] : Path.Combine(AppContext.BaseDirectory, "diagnostico.json");
            try
            {
                if (args[0] == "--snapshot") File.WriteAllText(output, JsonSerializer.Serialize(new AudioService().Read(), new JsonSerializerOptions { WriteIndented = true }));
                else if (args[0] == "--routing-test") File.WriteAllText(output, RoutingTests.Run());
                else if (args[0] == "--control-smoke") File.WriteAllText(output, ControlSmoke.Run());
                else if (args[0] == "--watch-endpoints") EndpointProbe.Run(output);
                else if (args[0] == "--notification-test") File.WriteAllText(output, NotificationTest.RunAsync().GetAwaiter().GetResult());
                else if (args[0] == "--lifecycle-test") File.WriteAllText(output, Task.Run(LifecycleTest.Run).GetAwaiter().GetResult());
                else if (args[0] == "--preview")
                {
                    ApplicationConfiguration.Initialize();
                    using var form = new MixerForm(false);
                    form.Show(); Application.DoEvents();
                    var wait = Stopwatch.StartNew();
                    while (!form.InventoryReady && wait.Elapsed < TimeSpan.FromSeconds(10)) { Application.DoEvents(); Thread.Sleep(10); }
                    using var bitmap = new Bitmap(form.Width, form.Height);
                    form.DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
                    bitmap.Save(output, System.Drawing.Imaging.ImageFormat.Png);
                    form.Close();
                }
                else if (args[0] == "--self-test")
                {
                    var id = "{0.0.0.00000000}.{a77a09b2-1ec6-49c3-860a-68945904a2f1}";
                    if (!AudioService.ValidId(id) || AudioService.ValidId("Speakers") || AudioService.ValidId(id + "*") || AudioService.ValidId("DefaultRenderDevice")) throw new Exception("Validación de ID fallida");
                    if (!new Endpoint(id, "test", DataFlow.Render, DeviceState.Disabled).Disabled) throw new Exception("Estado fallido");
                    foreach (var state in new[] { DeviceState.Active, DeviceState.Disabled, DeviceState.Unplugged, DeviceState.NotPresent, DeviceState.Disabled | DeviceState.Unplugged, DeviceState.Disabled | DeviceState.NotPresent })
                    {
                        var expected = state == DeviceState.Active || state == DeviceState.Disabled;
                        if (new Endpoint(id, "test", DataFlow.Render, state).Visible != expected) throw new Exception("Filtro de dispositivos fallido: " + state);
                    }
                    var captureId = "{0.0.1.00000000}.{b77a09b2-1ec6-49c3-860a-68945904a2f1}";
                    var candidates = new[]
                    {
                        new Endpoint(id, "Plantronics", DataFlow.Render, DeviceState.Active),
                        new Endpoint(captureId, "Micrófono", DataFlow.Capture, DeviceState.Active),
                        new Endpoint("{0.0.0.00000000}.{c77a09b2-1ec6-49c3-860a-68945904a2f1}", "CABLE Input (VB-Audio Virtual Cable)", DataFlow.Render, DeviceState.Active),
                        new Endpoint("{0.0.0.00000000}.{d77a09b2-1ec6-49c3-860a-68945904a2f1}", "Desconectado", DataFlow.Render, DeviceState.Unplugged)
                    };
                    if (MixerForm.SelectInitialEndpoint(candidates, DataFlow.Render, null) != id || MixerForm.SelectInitialEndpoint(candidates, DataFlow.Render, captureId) != id || MixerForm.SelectInitialEndpoint(candidates, DataFlow.Capture, null) != captureId)
                        throw new Exception("Selección inicial de rutas fallida");
                    File.WriteAllText(output, "PASS: IDs, estados, filtro de dispositivos, elección inicial de endpoints físicos y alternativa al predeterminado. Sin cambios de audio.");
                }
                else throw new ArgumentException("Opción desconocida");
            }
            catch (Exception ex) { File.WriteAllText(output, ex.ToString()); Environment.ExitCode = 1; }
            return;
        }
        ApplicationConfiguration.Initialize();
        if (!DriverSetupForm.AreEndpointsReady(new AudioService().Read()))
        {
            using var setup = new DriverSetupForm();
            if (setup.ShowDialog() != DialogResult.OK || !DriverSetupForm.AreEndpointsReady(new AudioService().Read())) return;
        }
        Application.Run(new MixerForm());
    }
}
