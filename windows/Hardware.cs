// SPDX-License-Identifier: GPL-2.0-only
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Win32;

namespace AsusX571Fan;

internal interface IFans : IDisposable
{
    int? CpuTemperature();
    int? GpuTemperature();
    int? Rpm(int index);
    void SetDuty(int? duty);
}

internal static class VendorLibrary
{
    [DllImport("kernel32.dll", EntryPoint = "LoadLibraryExW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint LoadLibraryEx(string path, nint reserved, uint flags);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TrustFile
    {
        public uint Size;
        [MarshalAs(UnmanagedType.LPWStr)] public string Path;
        public nint File;
        public nint Subject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        public uint Size;
        public nint PolicyData, SipData;
        public uint UiChoice, Revocation, Choice;
        public nint FileInfo;
        public uint StateAction;
        public nint State, Url;
        public uint Flags, UiContext;
    }

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern int WinVerifyTrust(nint window, in Guid action, ref TrustData data);

    private static bool Trusted(string path, string publisher)
    {
        var file = new TrustFile { Size = (uint)Marshal.SizeOf<TrustFile>(), Path = path };
        nint pointer = Marshal.AllocHGlobal(Marshal.SizeOf<TrustFile>());
        Marshal.StructureToPtr(file, pointer, false);
        try
        {
            var data = new TrustData {
                Size = (uint)Marshal.SizeOf<TrustData>(), UiChoice = 2, Choice = 1, FileInfo = pointer
            };
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
            if (WinVerifyTrust(new nint(-1), in action, ref data) != 0)
                return false;
            using var certificate = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
            return certificate.GetNameInfo(X509NameType.SimpleName, false)
                .Contains(publisher, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Marshal.DestroyStructure<TrustFile>(pointer);
            Marshal.FreeHGlobal(pointer);
        }
    }

    internal static nint Open(string path, string publisher)
    {
        if (!Trusted(path, publisher))
            throw new InvalidOperationException($"The installed {publisher} library could not be verified.");
        const uint loadDirectoryAndSystem32 = 0x0100 | 0x0800;
        nint module = LoadLibraryEx(path, 0, loadDirectoryAndSystem32);
        return module != 0 ? module : throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    internal static T Export<T>(nint module, string name) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(module, name));
}

internal sealed class AsusFans : IFans
{
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void Action0();
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void ByteAction(byte value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void DutyAction(short value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int ReadInt();
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate ulong ReadTemperature();
    private readonly nint library;
    private readonly Action0 shutdown;
    private readonly ByteAction selectFan, setMode;
    private readonly DutyAction setDuty;
    private readonly ReadInt fanMode, rpm;
    private readonly ReadTemperature cpu;
    private NvmlTemperature? gpu;
    private long retryGpuAfter;

    internal AsusFans()
    {
        using var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
        if (!string.Equals(bios?.GetValue("BaseBoardManufacturer") as string, "ASUSTeK COMPUTER INC.", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(bios?.GetValue("BaseBoardProduct") as string, "X571LI", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(bios?.GetValue("BIOSVersion") as string, "X571LI.311", StringComparison.OrdinalIgnoreCase))
            throw new PlatformNotSupportedException("This build requires an ASUS X571LI with BIOS X571LI.311.");

        string store = Path.Combine(Environment.SystemDirectory, "DriverStore", "FileRepository");
        string? path = Directory.EnumerateDirectories(store, "asussci*.inf_amd64_*")
            .Select(directory => Path.Combine(directory, "ASUSSystemAnalysis", "AsusWinIO64.dll"))
            .Where(File.Exists)
            .OrderByDescending(file => FileVersionInfo.GetVersionInfo(file).FileMajorPart)
            .ThenByDescending(file => FileVersionInfo.GetVersionInfo(file).FileMinorPart)
            .ThenByDescending(file => FileVersionInfo.GetVersionInfo(file).FileBuildPart)
            .ThenByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
        if (path is null)
            throw new InvalidOperationException("Install ASUS System Control Interface and MyASUS for the X571LI.");

        library = VendorLibrary.Open(path, "ASUSTeK");
        Action0? cleanup = null;
        try
        {
            shutdown = VendorLibrary.Export<Action0>(library, "ShutdownWinIo");
            selectFan = VendorLibrary.Export<ByteAction>(library, "HealthyTable_SetFanIndex");
            setMode = VendorLibrary.Export<ByteAction>(library, "HealthyTable_SetFanTestMode");
            setDuty = VendorLibrary.Export<DutyAction>(library, "HealthyTable_SetFanPwmDuty");
            fanMode = VendorLibrary.Export<ReadInt>(library, "HealthyTable_GetFanTestMode");
            rpm = VendorLibrary.Export<ReadInt>(library, "HealthyTable_FanRPM");
            cpu = VendorLibrary.Export<ReadTemperature>(library, "Thermal_Read_Cpu_Temperature");
            var fanCount = VendorLibrary.Export<ReadInt>(library, "HealthyTable_FanCounts");
            VendorLibrary.Export<Action0>(library, "InitializeWinIo")();
            cleanup = shutdown;
            if (fanCount() != 2)
                throw new InvalidOperationException("The ASUS driver did not report two fans. Check MyASUS and ASUS System Analysis.");
            SetDuty(null);
        }
        catch
        {
            cleanup?.Invoke();
            NativeLibrary.Free(library);
            throw;
        }
    }

    public int? CpuTemperature()
    {
        ulong value = cpu();
        return value is >= 10 and <= 110 ? (int)value : null;
    }

    public int? GpuTemperature()
    {
        if (gpu is null && Environment.TickCount64 >= retryGpuAfter)
        {
            gpu = NvmlTemperature.TryOpen();
            retryGpuAfter = Environment.TickCount64 + 15000;
        }
        return gpu?.Read();
    }

    public int? Rpm(int index)
    {
        selectFan((byte)index);
        int value = rpm();
        return value is >= 0 and <= 15000 ? value : null;
    }

    public void SetDuty(int? duty)
    {
        if (duty is null)
        {
            setMode(0);
            if (fanMode() != 0)
                throw new IOException("The ASUS controller did not confirm automatic mode.");
            return;
        }

        setMode(1);
        for (byte i = 0; i < 2; i++)
        {
            selectFan(i);
            setDuty((short)duty.Value);
        }
        if (fanMode() != 1)
            throw new IOException("The ASUS controller did not confirm manual mode.");
    }

    public void Dispose()
    {
        try { SetDuty(null); }
        finally
        {
            gpu?.Dispose();
            shutdown();
            NativeLibrary.Free(library);
        }
    }
}

internal sealed class NvmlTemperature : IDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Init();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int GetDevice(uint index, out nint device);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int GetTemperature(nint device, uint sensor, out uint temperature);
    private readonly nint library, device;
    private readonly Init shutdown;
    private readonly GetTemperature read;

    private NvmlTemperature(nint library, nint device, Init shutdown, GetTemperature read)
    {
        this.library = library;
        this.device = device;
        this.shutdown = shutdown;
        this.read = read;
    }

    internal static NvmlTemperature? TryOpen()
    {
        string? file = new[] {
            Path.Combine(Environment.SystemDirectory, "nvml.dll"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvml.dll")
        }.FirstOrDefault(File.Exists);
        if (file is null)
            return null;

        nint module = 0;
        Init? cleanup = null;
        try
        {
            module = VendorLibrary.Open(file, "NVIDIA");
            var shutdown = VendorLibrary.Export<Init>(module, "nvmlShutdown");
            var getDevice = VendorLibrary.Export<GetDevice>(module, "nvmlDeviceGetHandleByIndex_v2");
            var getTemperature = VendorLibrary.Export<GetTemperature>(module, "nvmlDeviceGetTemperature");
            if (VendorLibrary.Export<Init>(module, "nvmlInit_v2")() != 0)
                throw new IOException();
            cleanup = shutdown;
            if (getDevice(0, out nint device) != 0)
                throw new IOException();
            return new NvmlTemperature(module, device, shutdown, getTemperature);
        }
        catch (Exception)
        {
            cleanup?.Invoke();
            if (module != 0)
                NativeLibrary.Free(module);
            return null;
        }
    }

    internal int? Read() => read(device, 0, out uint value) == 0 && value is >= 10 and <= 110
        ? (int)value : null;

    public void Dispose()
    {
        shutdown();
        NativeLibrary.Free(library);
    }
}
