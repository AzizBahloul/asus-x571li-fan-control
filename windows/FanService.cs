// SPDX-License-Identifier: GPL-2.0-only
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text.Json;

namespace AsusX571Fan;

internal sealed record FanStatus(FanMode Mode, int? Duty, int? Cpu, int? Gpu,
    int? Fan1, int? Fan2, bool Available, string? Message);

internal sealed class FanController : IDisposable
{
    private readonly object gate = new();
    private readonly FanPolicy policy = new();
    private IFans? device;
    private FanStatus status = new(FanMode.Firmware, null, null, null, null, null, false, "waiting_driver");
    private FanMode mode;
    private int? duty;
    private long retryAfter;
    private long nextRpm;
    private bool suspended;
    private bool disposed;

    internal FanStatus Check(FanMode? selection = null)
    {
        lock (gate)
        {
            if (disposed || suspended)
                return status;
            if (device is null)
            {
                if (Environment.TickCount64 < retryAfter)
                    return status;
                try { device = new AsusFans(); }
                catch (Exception ex)
                {
                    retryAfter = Environment.TickCount64 + 15000;
                    return status = status with { Message = ex is LocalizedHardwareException localized ? localized.MessageKey : "driver_missing" };
                }
            }

            if (selection is FanMode requested && requested != mode)
            {
                policy.Reset();
                mode = requested;
            }
            try
            {
                int? cpu = device.CpuTemperature();
                bool needsBothTemperatures = mode is FanMode.Silence or FanMode.Auto;
                int? gpu = needsBothTemperatures ? device.GpuTemperature() : null;
                int? target = policy.Duty(mode, cpu, gpu, Environment.TickCount64);
                if (target != duty)
                {
                    device.SetDuty(target);
                    duty = target;
                }

                int? first = status.Fan1, second = status.Fan2;
                if (Environment.TickCount64 >= nextRpm)
                {
                    first = device.Rpm(0);
                    second = device.Rpm(1);
                    nextRpm = Environment.TickCount64 + 1000;
                }

                string? message = needsBothTemperatures && (cpu is null || gpu is null)
                    ? "sensor_fallback" : null;
                return status = new(mode, duty, cpu, gpu, first, second, true, message);
            }
            catch (Exception)
            {
                if (!TryAuto())
                    return status = new(FanMode.Firmware, null, null, null, null, null, false,
                        "restoring");
                return status = new(FanMode.Firmware, null, null, null, null, null, true, "change_failed");
            }
        }
    }

    private bool TryAuto()
    {
        mode = FanMode.Firmware;
        policy.Reset();
        if (device is null)
            return true;
        try
        {
            device.SetDuty(null);
            duty = null;
            return true;
        }
        catch (Exception)
        {
            // Ensure the next controller pass attempts to release the override again.
            duty = -1;
            return false;
        }
    }

    internal void Pause(bool sleep)
    {
        lock (gate)
        {
            if (sleep && !TryAuto())
                throw new IOException("Unable to restore automatic fan control before sleep.");
            suspended = sleep;
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            if (device is not null)
            {
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    if (TryAuto())
                        break;
                    Thread.Sleep(100);
                }
                device.Dispose();
            }
        }
    }
}

internal sealed class FanService : ServiceBase
{
    internal const string Name = "AsusX571Fan";
    internal const string Pipe = "AsusX571Fan.Control.v1";
    private readonly FanController controller = new();
    private readonly CancellationTokenSource stopping = new();

    internal FanService()
    {
        ServiceName = Name;
        CanStop = true;
        CanShutdown = true;
        CanHandlePowerEvent = true;
        AutoLog = false;
    }

    protected override void OnStart(string[] args)
    {
        _ = Task.Run(() => Monitor(stopping.Token));
        _ = Task.Run(() => Serve(stopping.Token));
    }

    private async Task Monitor(CancellationToken cancel)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        try
        {
            while (await timer.WaitForNextTickAsync(cancel).ConfigureAwait(false))
                controller.Check();
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
    }

    private static PipeSecurity PipeAcl()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        foreach (var sid in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(sid, null),
                PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance, AccessControlType.Allow));
        return security;
    }

    private async Task Serve(CancellationToken cancel)
    {
        var acl = PipeAcl();
        while (!cancel.IsCancellationRequested)
        {
            try
            {
                using var pipe = NamedPipeServerStreamAcl.Create(Pipe, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 256, 4096, acl);
                await pipe.WaitForConnectionAsync(cancel).ConfigureAwait(false);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                timeout.CancelAfter(2000);
                byte[] command = new byte[1];
                await pipe.ReadExactlyAsync(command, timeout.Token).ConfigureAwait(false);
                FanMode? requested = command[0] switch
                {
                    0 => null,
                    1 => FanMode.Auto,
                    2 => FanMode.Silence,
                    3 => FanMode.Performance,
                    _ => throw new InvalidDataException()
                };
                FanStatus status = controller.Check(requested);
                await JsonSerializer.SerializeAsync(pipe, status, cancellationToken: timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            catch (UnauthorizedAccessException)
            {
                // A competing pipe can disappear. Retry without claiming fan control.
                try { await Task.Delay(1000, cancel).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
            }
        }
    }

    protected override bool OnPowerEvent(PowerBroadcastStatus powerStatus)
    {
        if (powerStatus == PowerBroadcastStatus.Suspend)
            controller.Pause(true);
        else if (powerStatus is PowerBroadcastStatus.ResumeAutomatic or PowerBroadcastStatus.ResumeSuspend)
            controller.Pause(false);
        return true;
    }

    protected override void OnShutdown() => OnStop();

    protected override void OnStop()
    {
        stopping.Cancel();
        controller.Dispose();
    }
}
