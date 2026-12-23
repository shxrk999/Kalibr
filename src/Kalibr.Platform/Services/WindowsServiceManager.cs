using System.ComponentModel;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using Kalibr.Core.Changes;
using Kalibr.Core.Services;
using Microsoft.Win32;

namespace Kalibr.Platform.Services;

/// <summary>
/// Службы Windows. Тип запуска меняется через ChangeServiceConfigW / ChangeServiceConfig2W
/// (SERVICE_CONFIG_DELAYED_AUTO_START_INFO) — так же, как это делает оснастка «Службы».
/// </summary>
public sealed partial class WindowsServiceManager : IServiceManager
{
    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceQueryConfig = 0x0001;
    private const uint ServiceChangeConfig = 0x0002;
    private const uint ServiceNoChange = 0xFFFFFFFF;
    private const uint ServiceConfigDelayedAutoStartInfo = 3;
    private const int ErrorAccessDenied = 5;
    private const int ErrorServiceDoesNotExist = 1060;

    public ServiceState? Get(string name)
    {
        try
        {
            using var controller = new ServiceController(name);
            ServiceControllerStatus status = controller.Status;
            var start = (ServiceStart)(int)controller.StartType;
            return new ServiceState(controller.ServiceName, controller.DisplayName, start, ReadDelayed(controller.ServiceName),
                status == ServiceControllerStatus.Running)
            {
                PausedOrPending = status is not (ServiceControllerStatus.Running or ServiceControllerStatus.Stopped),
            };
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    public void SetStart(string name, ServiceStart start, bool delayedAutoStart)
    {
        IntPtr scm = OpenSCManager(null, null, ScManagerConnect);
        if (scm == IntPtr.Zero)
        {
            throw Error("Нет доступа к диспетчеру служб");
        }

        try
        {
            IntPtr service = OpenService(scm, name, ServiceQueryConfig | ServiceChangeConfig);
            if (service == IntPtr.Zero)
            {
                throw Error($"Нет доступа к службе {name}");
            }

            try
            {
                if (!ChangeServiceConfig(service, ServiceNoChange, (uint)start, ServiceNoChange, null, null, IntPtr.Zero, null, null, null, null))
                {
                    throw Error($"Windows не дала изменить тип запуска службы {name}");
                }

                if (start == ServiceStart.Automatic || ReadDelayed(name))
                {
                    var info = new ServiceDelayedAutoStartInfo { DelayedAutostart = delayedAutoStart && start == ServiceStart.Automatic ? 1 : 0 };
                    if (!ChangeServiceConfig2(service, ServiceConfigDelayedAutoStartInfo, ref info))
                    {
                        throw Error($"Windows не дала изменить отложенный запуск службы {name}");
                    }
                }
            }
            finally
            {
                CloseServiceHandle(service);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    public void Stop(string name, TimeSpan timeout)
    {
        using var controller = new ServiceController(name);
        if (controller.Status == ServiceControllerStatus.Stopped)
        {
            return;
        }

        if (controller.Status == ServiceControllerStatus.StopPending)
        {
            if (Core.Autoruns.EdgeStartup.IsUpdateService(name))
                WaitFor(controller, ServiceControllerStatus.Stopped, timeout);
            return;
        }

        if (!controller.CanStop)
        {
            throw new InvalidOperationException($"Служба {name} не поддерживает остановку");
        }

        controller.Stop(stopDependentServices: !Core.Autoruns.EdgeStartup.IsUpdateService(name));
        WaitFor(controller, ServiceControllerStatus.Stopped, timeout);
    }

    public void Start(string name, TimeSpan timeout)
    {
        using var controller = new ServiceController(name);
        if (controller.Status is ServiceControllerStatus.Running or ServiceControllerStatus.StartPending)
        {
            return;
        }

        controller.Start();
        WaitFor(controller, ServiceControllerStatus.Running, timeout);
    }

    private static void WaitFor(ServiceController controller, ServiceControllerStatus status, TimeSpan timeout)
    {
        try
        {
            controller.WaitForStatus(status, timeout);
        }
        catch (System.ServiceProcess.TimeoutException ex)
        {
            throw new System.TimeoutException($"Служба {controller.ServiceName} не перешла в состояние «{status}» за {timeout.TotalSeconds:0} с", ex);
        }
    }

    private static bool ReadDelayed(string name)
    {
        using RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using RegistryKey? key = hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + name);
        return key?.GetValue("DelayedAutostart") is int value && value == 1;
    }

    private static Exception Error(string message)
    {
        int code = Marshal.GetLastPInvokeError();
        var inner = new Win32Exception(code);
        return code switch
        {
            ErrorAccessDenied => new ChangeDeniedException(message + " (доступ запрещён)", inner),
            ErrorServiceDoesNotExist => new InvalidOperationException(message + " (службы нет)", inner),
            _ => new InvalidOperationException($"{message}: {inner.Message}", inner),
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceDelayedAutoStartInfo
    {
        public int DelayedAutostart;
    }

    [LibraryImport("advapi32.dll", EntryPoint = "OpenSCManagerW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr OpenSCManager(string? machineName, string? databaseName, uint desiredAccess);

    [LibraryImport("advapi32.dll", EntryPoint = "OpenServiceW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr OpenService(IntPtr scManager, string serviceName, uint desiredAccess);

    [LibraryImport("advapi32.dll", EntryPoint = "ChangeServiceConfigW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ChangeServiceConfig(
        IntPtr service,
        uint serviceType,
        uint startType,
        uint errorControl,
        string? binaryPathName,
        string? loadOrderGroup,
        IntPtr tagId,
        string? dependencies,
        string? serviceStartName,
        string? password,
        string? displayName);

    [LibraryImport("advapi32.dll", EntryPoint = "ChangeServiceConfig2W", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ChangeServiceConfig2(IntPtr service, uint infoLevel, ref ServiceDelayedAutoStartInfo info);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseServiceHandle(IntPtr handle);
}
