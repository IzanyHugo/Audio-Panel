using NAudio.CoreAudioApi;

namespace AudioPanel11;

internal sealed class DeviceCard : Panel
{
    private readonly CheckBox toggle;
    private readonly TrackBar slider;
    private readonly Label percent;
    private bool syncing;
    public event Action<bool>? ParticipationChanged;
    public event Action<int>? VolumeChanged;
    public DeviceCard(Endpoint endpoint, ToolTip tips)
    {
        Height = 132; BackColor = Color.White; Padding = new Padding(14); Margin = new Padding(0, 0, 0, 12);
        AccessibleName = endpoint.Name;
        var title = new Label { Text = endpoint.Name, Dock = DockStyle.Fill, AutoEllipsis = true, Font = new Font("Segoe UI", 10, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft };
        tips.SetToolTip(title, endpoint.Name + "\n" + endpoint.Id);
        toggle = new CheckBox { Appearance = Appearance.Button, TextAlign = ContentAlignment.MiddleCenter, FlatStyle = FlatStyle.Flat, Width = 62, Dock = DockStyle.Right, AccessibleName = "Activar " + endpoint.Name };
        toggle.FlatAppearance.BorderSize = 0;
        toggle.UseVisualStyleBackColor = false;
        toggle.FlatAppearance.CheckedBackColor = Color.FromArgb(0, 124, 114);
        var first = new Panel { Dock = DockStyle.Top, Height = 34 }; first.Controls.Add(title); first.Controls.Add(toggle);
        var label = new Label { Text = endpoint.Flow == DataFlow.Render ? "Volumen de salida" : "Nivel del micrófono", Dock = DockStyle.Top, Height = 25, ForeColor = Color.FromArgb(110, 119, 132), Padding = new Padding(0, 6, 0, 0), Font = new Font("Segoe UI", 9) };
        percent = new Label { Dock = DockStyle.Right, Width = 48, TextAlign = ContentAlignment.MiddleRight, ForeColor = Color.FromArgb(40, 52, 64) };
        slider = new TrackBar { Minimum = 0, Maximum = 100, Value = 100, TickStyle = TickStyle.None, Dock = DockStyle.Fill, AutoSize = false, BackColor = Color.White, AccessibleName = "Volumen de " + endpoint.Name, SmallChange = 1, LargeChange = 10 };
        var volume = new Panel { Dock = DockStyle.Top, Height = 32 }; volume.Controls.Add(slider); volume.Controls.Add(percent);
        Controls.Add(volume); Controls.Add(label); Controls.Add(first);
        toggle.CheckedChanged += (_, _) => { PaintToggle(); if (!syncing) ParticipationChanged?.Invoke(toggle.Checked); };
        slider.ValueChanged += (_, _) => { percent.Text = slider.Value + "%"; if (!syncing) VolumeChanged?.Invoke(slider.Value); };
    }
    private void PaintToggle()
    {
        toggle.Text = toggle.Checked ? "ON" : "OFF";
        toggle.BackColor = toggle.Checked ? Color.FromArgb(0, 124, 114) : Color.FromArgb(233, 237, 241);
        toggle.ForeColor = toggle.Checked ? Color.White : Color.FromArgb(105, 115, 128);
    }
    public void SetValues(bool selected, int volume)
    {
        syncing = true;
        try { toggle.Checked = selected; slider.Value = Math.Clamp(volume, 0, 100); percent.Text = slider.Value + "%"; PaintToggle(); }
        finally { syncing = false; }
    }
    public void SetPending(bool pending)
    {
        toggle.Enabled = !pending;
        if (pending) toggle.Text = "…"; else PaintToggle();
    }
}
