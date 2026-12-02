using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using NAudio.CoreAudioApi;

namespace AudioPanel11;

internal sealed class DriverSetupForm : Form
{
    private const string CableZipHash = "B950E39F01AF1D04EA623C8F6D8EB9B6EA5C477C637295FABF20631C85116BFB";
    private const string CableExeHash = "734C35DFA6D98F48782A451633CEB471166EC70D60482FD89A1123D0EE3C4F41";
    private const string HiFiZipHash = "3ECF204BFD8579D36BB918F9856EB1EADDD49C75146F5E8A8F59DCB8375AE89A";
    private const string HiFiExeHash = "8AD78652B0AC89CC34CE5CEE05F66C9CA8A751FEB4ED06AF34532C996B4DBADD";
    private const string HiFiUrl = "https://download.vb-audio.com/Download_CABLE/HiFiCableAsioBridgeSetup_v1007.zip";
    private readonly AudioService audio = new();
    private readonly Label cableStatus = new() { AutoSize = true };
    private readonly Label hiFiStatus = new() { AutoSize = true };
    private readonly Label details = new() { AutoSize = false, Dock = DockStyle.Fill };
    private readonly Button install = new() { Text = "Preparar los controladores", AutoSize = true };
    private readonly Button cancel = new() { Text = "Salir", AutoSize = true };
    private bool working;

    internal static bool AreEndpointsReady(IEnumerable<Endpoint> endpoints)
    {
        var list = endpoints.ToArray();
        bool Has(string prefix, DataFlow flow) => list.Any(e => e.Flow == flow && (e.State & (DeviceState.Active | DeviceState.Disabled)) != 0 && e.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        return Has("CABLE Input (", DataFlow.Render) && Has("CABLE Output (", DataFlow.Capture)
            && Has("Hi-Fi Cable Input (", DataFlow.Render) && Has("Hi-Fi Cable Output (", DataFlow.Capture);
    }

    public DriverSetupForm()
    {
        Text = "AudioPanel · Preparación inicial · DI-SALA";
        StartPosition = FormStartPosition.CenterScreen; ClientSize = new Size(570, 310); MinimumSize = new Size(570, 310);
        Font = new Font("Segoe UI", 10); FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false;
        var heading = new Label { Text = "Faltan canales virtuales de audio", Font = new Font("Segoe UI", 16, FontStyle.Bold), AutoSize = true, Location = new Point(20, 18) };
        var note = new Label { Text = "AudioPanel puede preparar los controladores desde aquí. La aplicación sigue siendo portátil; los controladores se instalan en Windows.", AutoSize = false, Location = new Point(22, 58), Size = new Size(525, 48) };
        cableStatus.Location = new Point(24, 120); hiFiStatus.Location = new Point(24, 150);
        details.Location = new Point(24, 183); details.Size = new Size(520, 45); details.ForeColor = Color.DimGray;
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 52, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8) };
        buttons.Controls.Add(cancel); buttons.Controls.Add(install);
        Controls.AddRange(new Control[] { heading, note, cableStatus, hiFiStatus, details, buttons });
        cancel.Click += (_, _) => { if (!working) DialogResult = DialogResult.Cancel; };
        install.Click += async (_, _) => await InstallMissingAsync();
        Shown += (_, _) => RefreshStatus();
    }

    private void RefreshStatus(bool refreshDetails = true)
    {
        var endpoints = audio.Read();
        bool cable = HasInstalledPair(endpoints, "CABLE Input (", "CABLE Output (");
        bool hiFi = HasInstalledPair(endpoints, "Hi-Fi Cable Input (", "Hi-Fi Cable Output (");
        cableStatus.Text = $"VB-CABLE: {(cable ? "detectado" : "falta o Windows aún no lo ha registrado")}";
        hiFiStatus.Text = $"Hi-Fi Cable: {(hiFi ? "detectado" : "falta o Windows aún no lo ha registrado")}";
        install.Enabled = !working;
        if (refreshDetails)
        {
            if (AreEndpointsReady(endpoints)) { details.Text = "Los cuatro canales están disponibles. Pulsa Continuar para abrir AudioPanel."; install.Text = "Continuar"; }
            else { details.Text = "Windows puede pedir permiso de administrador. Si solicita reiniciar, reinicia y vuelve a abrir AudioPanel."; install.Text = "Preparar los controladores"; }
        }
    }

    private async Task InstallMissingAsync()
    {
        if (working) return;
        var endpoints = audio.Read();
        if (AreEndpointsReady(endpoints)) { DialogResult = DialogResult.OK; return; }
        working = true; install.Enabled = false; cancel.Enabled = false;
        string tempRoot = Path.Combine(Path.GetTempPath(), "AudioPanel11-DriverSetup");
        try
        {
            Directory.CreateDirectory(tempRoot);
            if (!HasInstalledPair(endpoints, "CABLE Input (", "CABLE Output ("))
            {
                details.Text = "Comprobando el paquete original de VB-CABLE…";
                var zip = Path.Combine(AppContext.BaseDirectory, "drivers", "VBCABLE_Driver_Pack45.zip");
                VerifyHash(zip, CableZipHash);
                var folder = Path.Combine(tempRoot, "VB-CABLE"); Extract(zip, folder);
                var exe = Path.Combine(folder, "VBCABLE_Setup_x64.exe"); VerifyHash(exe, CableExeHash);
                await RunVendorInstaller(exe, "VB-CABLE");
            }
            endpoints = audio.Read();
            if (!HasInstalledPair(endpoints, "Hi-Fi Cable Input (", "Hi-Fi Cable Output ("))
            {
                details.Text = "Descargando Hi-Fi Cable del sitio oficial de VB-Audio y verificando el paquete…";
                var zip = Path.Combine(tempRoot, "HiFiCableAsioBridgeSetup_v1007.zip");
                using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) })
                using (var response = await http.GetAsync(HiFiUrl, HttpCompletionOption.ResponseHeadersRead))
                {
                    response.EnsureSuccessStatusCode();
                    await using var output = File.Create(zip); await response.Content.CopyToAsync(output);
                }
                VerifyHash(zip, HiFiZipHash);
                var folder = Path.Combine(tempRoot, "Hi-Fi-Cable"); Extract(zip, folder);
                var exe = Path.Combine(folder, "HiFiCableAsioBridgeSetup.exe"); VerifyHash(exe, HiFiExeHash);
                await RunVendorInstaller(exe, "Hi-Fi Cable");
            }
            await Task.Delay(1500);
            endpoints = audio.Read();
            if (!AreEndpointsReady(endpoints))
            {
                RefreshStatus();
                details.Text = "Los instaladores terminaron, pero Windows todavía no publica los cuatro canales. Reinicia Windows y abre AudioPanel de nuevo. No repitas la instalación ahora.";
                MessageBox.Show(this, details.Text, "Reinicio necesario", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            RefreshStatus(); DialogResult = DialogResult.OK;
        }
        catch (OperationCanceledException) { details.Text = "Descarga cancelada. No se ejecutó ningún archivo incompleto."; }
        catch (Exception ex)
        {
            details.Text = "No se pudo completar la preparación. AudioPanel no se iniciará.";
            MessageBox.Show(this, "No se ha completado la preparación de los controladores.\r\n\r\n" + ex.Message, "AudioPanel · DI-SALA", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally { working = false; cancel.Enabled = true; RefreshStatus(refreshDetails: false); }
    }

    private static bool HasInstalledPair(IEnumerable<Endpoint> endpoints, string renderPrefix, string capturePrefix)
    {
        bool Usable(Endpoint e) => (e.State & (DeviceState.Active | DeviceState.Disabled)) != 0;
        var list = endpoints.ToArray();
        return list.Any(e => e.Flow == DataFlow.Render && Usable(e) && e.Name.StartsWith(renderPrefix, StringComparison.OrdinalIgnoreCase))
            && list.Any(e => e.Flow == DataFlow.Capture && Usable(e) && e.Name.StartsWith(capturePrefix, StringComparison.OrdinalIgnoreCase));
    }

    private static async Task RunVendorInstaller(string path, string name)
    {
        var result = MessageBox.Show($"Se abrirá el instalador original de {name}, firmado por VB-Audio. Completa sus pasos y acepta el aviso de Windows si aparece. AudioPanel esperará a que termine.", "Instalador original de VB-Audio", MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
        if (result != DialogResult.OK) throw new OperationCanceledException("Instalación cancelada por el usuario.");
        var start = new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path)! };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Windows no pudo abrir el instalador de " + name + ".");
        await process.WaitForExitAsync();
    }

    private static void Extract(string zipPath, string destination)
    {
        if (Directory.Exists(destination)) Directory.Delete(destination, true);
        Directory.CreateDirectory(destination);
        using var archive = ZipFile.OpenRead(zipPath);
        var root = Path.GetFullPath(destination) + Path.DirectorySeparatorChar;
        foreach (var entry in archive.Entries)
        {
            var target = Path.GetFullPath(Path.Combine(destination, entry.FullName));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Ruta no válida dentro del paquete del controlador.");
        }
        archive.ExtractToDirectory(destination);
    }

    private static void VerifyHash(string path, string expected)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("Falta un componente de la distribución portátil.", path);
        using var stream = File.OpenRead(path);
        var actual = Convert.ToHexString(SHA256.HashData(stream));
        if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("La huella de seguridad no coincide; no se ejecutó el instalador " + Path.GetFileName(path) + ".");
    }
}
