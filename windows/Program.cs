// SPDX-License-Identifier: GPL-2.0-only
using System.Drawing;
using System.IO.Pipes;
using System.ServiceProcess;
using System.Text.Json;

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
        Text = "ASUS X571LI Fan Control";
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
        temperature.Text = "– °C";
        layout.Controls.Add(temperature);
        var picker = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 12, 0, 8) };
        layout.Controls.Add(picker);
        foreach (FanMode mode in new[] { FanMode.Silence, FanMode.Auto, FanMode.Performance })
        {
            var button = new Button { Text = mode.ToString(), Width = 127, Height = 42, Enabled = false };
            button.Click += async (_, _) => await Poll(mode);
            buttons[mode] = button;
            picker.Controls.Add(button);
        }
        layout.Controls.Add(state);
        layout.Controls.Add(speeds);
        state.Text = "Connecting to the fan service…";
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
                ShowStatus(new(FanMode.Auto, null, null, null, null, null, false,
                    "Fan service unavailable. Check that ASUS X571LI Fan Control is installed and running."));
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
        temperature.Text = hottest is int temp ? $"{temp} °C" : "– °C";
        state.Text = value.Message ?? (value.Duty switch
        {
            0 => "Both fans set to stop",
            102 => "Both fans set to quiet speed",
            255 => "Both fans set to full speed",
            _ => "Firmware is controlling both fans"
        });
        static string Rpm(int? reading) => reading is int value ? $"{value} RPM" : "—";
        speeds.Text = $"Fan 1  {Rpm(value.Fan1)}       Fan 2  {Rpm(value.Fan2)}";
        foreach (var (mode, button) in buttons)
        {
            button.Enabled = value.Available;
            bool selected = value.Available && value.Mode == mode;
            button.BackColor = selected ? Color.FromArgb(36, 90, 93) : SystemColors.Control;
            button.ForeColor = selected ? Color.White : SystemColors.ControlText;
            button.UseVisualStyleBackColor = !selected;
        }
    }
}
