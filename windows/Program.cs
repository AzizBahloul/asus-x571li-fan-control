// SPDX-License-Identifier: GPL-2.0-only
using System.Drawing;
using System.IO.Pipes;
using System.ServiceProcess;
using System.Text.Json;
using static AsusX571Fan.Localization;

namespace AsusX571Fan;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args is ["--service"])
        {
            ServiceBase.Run(new FanService());
            return;
        }
        ApplicationConfiguration.Initialize();
        Application.Run(new FanWindow());
    }
}

internal sealed class FanWindow : Form
{
    private readonly Label temperature = new() { AutoSize = true, Font = new Font("Segoe UI", 25, FontStyle.Bold) };
    private readonly Label state = new() { AutoSize = true, MaximumSize = new Size(444, 0) };
    private readonly Label speeds = new() { AutoSize = true, ForeColor = SystemColors.GrayText };
    private readonly Dictionary<FanMode, Button> buttons = new();
    private readonly System.Windows.Forms.Timer refresh = new() { Interval = 1000 };
    private bool busy;
    private FanMode? pendingSelection;

    internal FanWindow()
    {
        Text = Localization.Text("title") + " · ASUS X571LI";
        if (IsRightToLeft)
        {
            RightToLeft = RightToLeft.Yes;
            RightToLeftLayout = true;
        }
        ClientSize = new Size(490, 245);
        MinimumSize = new Size(490, 245);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 10);
        var layout = new FlowLayoutPanel {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false,
            Padding = new Padding(22), AutoScroll = true
        };
        Controls.Add(layout);
        temperature.Text = Localization.Text("temperature", "–");
        layout.Controls.Add(temperature);
        var picker = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 12, 0, 8) };
        layout.Controls.Add(picker);
        foreach (FanMode mode in new[] { FanMode.Silence, FanMode.Auto, FanMode.Performance })
        {
            var button = new Button { Text = Localization.Text(mode.ToString().ToLowerInvariant()), Width = 127, Height = 42, Enabled = false };
            button.Click += async (_, _) => await Poll(mode);
            buttons[mode] = button;
            picker.Controls.Add(button);
        }
        layout.Controls.Add(state);
        layout.Controls.Add(speeds);
        state.Text = Localization.Text("service_connect");
        Shown += async (_, _) => { refresh.Start(); await Poll(); };
        refresh.Tick += async (_, _) => await Poll();
        FormClosed += (_, _) => refresh.Dispose();
    }

    private async Task Poll(FanMode? selection = null)
    {
        if (busy)
        {
            if (selection is not null)
                pendingSelection = selection;
            return;
        }
        busy = true;
        try
        {
            using var pipe = new NamedPipeClientStream(".", FanService.Pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
            using var timeout = new CancellationTokenSource(2500);
            await pipe.ConnectAsync(timeout.Token);
            byte command = selection switch { FanMode.Auto => 1, FanMode.Silence => 2, FanMode.Performance => 3, _ => 0 };
            await pipe.WriteAsync(new[] { command }, timeout.Token);
            var reading = await JsonSerializer.DeserializeAsync<FanStatus>(pipe, cancellationToken: timeout.Token);
            if (!IsDisposed && reading is not null)
                ShowStatus(reading);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException or JsonException)
        {
            if (!IsDisposed)
                ShowStatus(new(FanMode.Firmware, null, null, null, null, null, false,
                    "service_unavailable"));
        }
        finally { busy = false; }

        if (!IsDisposed && pendingSelection is FanMode next)
        {
            pendingSelection = null;
            await Poll(next);
        }
    }

    private void ShowStatus(FanStatus value)
    {
        int? hottest = value.Cpu is int cpu && value.Gpu is int gpu ? Math.Max(cpu, gpu) : value.Cpu;
        temperature.Text = Localization.Text("temperature", hottest is int temp ? temp : "–");
        state.Text = Localization.Text(value.Message ?? (value.Duty switch
        {
            0 when value.Mode == FanMode.Auto => "auto_wait",
            0 => "stopped",
            102 => "quiet",
            255 => "full",
            _ when value.Mode == FanMode.Firmware => "firmware_default",
            _ => "firmware"
        }));
        static string Rpm(int? reading) => reading is int value ? Localization.Text("rpm", value) : "—";
        speeds.Text = Localization.Text("fan_readings", Rpm(value.Fan1), Rpm(value.Fan2));
        foreach (var (mode, button) in buttons)
        {
            button.Enabled = value.Available;
            bool selected = value.Available &&
                (value.Mode == mode || (value.Mode == FanMode.Firmware && mode == FanMode.Auto));
            button.BackColor = selected ? Color.FromArgb(36, 90, 93) : SystemColors.Control;
            button.ForeColor = selected ? Color.White : SystemColors.ControlText;
            button.UseVisualStyleBackColor = !selected;
        }
    }
}
