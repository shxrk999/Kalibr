using System.Runtime.InteropServices;
using Kalibr.Core.Drivers;
using Kalibr.Core.Hardware;
using Kalibr.Platform.Runtime;
using Kalibr.Platform.SystemImpl;
using Microsoft.Win32;

namespace Kalibr.Platform.Drivers;

internal enum BootSetting { Normal, Minimal, Other }

internal interface ISafeModeHost
{
    string? Pending { get; set; }
    string? PlanId { get; set; }
    string? RunOnce { get; set; }
    BootSetting ReadBoot();
    void SetMinimal(bool enabled);
    void Restart();
}

/// <summary>Запись подтверждения сохраняется до проверки возврата обычной загрузки.</summary>
public static partial class SafeModeRunner
{
    public static bool InSafeMode => GetSystemMetrics(67) != 0;
    public static bool HasPending => new WindowsHost().Pending != null;

    public static void Schedule(string exePath, RemovalPlan plan, bool block, CancellationToken token) =>
        Exclusive(() => Schedule(new WindowsHost(), exePath, plan, block, InSafeMode, token));

    public static string? PrepareRemoval(GpuVendor vendor, bool block)
    {
        string? planId = null;
        Exclusive(() => planId = PrepareRemoval(new WindowsHost(), vendor, block, InSafeMode, AppEnvironment.IsElevated, Environment.ProcessPath));
        return planId;
    }

    public static void Cancel() => Exclusive(() =>
    {
        var host = new WindowsHost();
        string pending = host.Pending ?? throw new InvalidOperationException("Нет запланированного удаления.");
        if (!AppEnvironment.IsElevated || !IsRemovalCommand(pending))
        {
            throw new InvalidOperationException("Не удалось подтвердить, что загрузку запланировал Калибр.");
        }
        Restore(host, pending);
    });

    private static void Exclusive(Action action)
    {
        using var mutex = new Mutex(false, @"Global\Kalibr.DriverRemoval.Boot");
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(5)))
            {
                throw new InvalidOperationException("Загрузку уже настраивает другой экземпляр программы.");
            }
        }
        catch (AbandonedMutexException) { } // Блокировка получена после прерванного запуска.
        try { action(); }
        finally { mutex.ReleaseMutex(); }
    }

    private static string Command(string exePath, GpuVendor vendor, bool block) =>
        $"\"{exePath}\" {DriverRemovalRules.SafeModeArguments(vendor, block)}";

    internal static bool IsRemovalCommand(string text)
    {
        if (!text.StartsWith('"') || text.IndexOf('"', 1) is not > 1)
        {
            return false;
        }
        string path = text[1..text.IndexOf('"', 1)];
        return Path.IsPathFullyQualified(path) && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
            new[] { GpuVendor.Nvidia, GpuVendor.Amd, GpuVendor.Intel }.Any(v =>
                text.Equals(Command(path, v, false), StringComparison.OrdinalIgnoreCase) ||
                text.Equals(Command(path, v, true), StringComparison.OrdinalIgnoreCase));
    }

    internal static bool CanResume(bool safeMode, bool elevated, string? pending, string? exePath, GpuVendor vendor, bool block = false) =>
        safeMode && elevated && !string.IsNullOrEmpty(exePath) && pending != null && IsRemovalCommand(pending) &&
        string.Equals(pending, Command(exePath, vendor, block), StringComparison.OrdinalIgnoreCase);

    internal static void Schedule(ISafeModeHost host, string path, RemovalPlan plan, bool block, bool safeMode, CancellationToken token)
    {
        if (!plan.CanExecuteFor(plan.Vendor))
        {
            throw new InvalidOperationException("Не удалось подтвердить список удаления. Перезагрузка отменена.");
        }
        string planId = plan.ConfirmationId();
        string command = Command(path, plan.Vendor, block);
        if (safeMode || !IsRemovalCommand(command) || string.Equals(Path.GetFileName(path), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Запустите собранный Калибр в обычном режиме Windows.");
        }
        if (command.Length > 260)
        {
            throw new InvalidOperationException("Слишком длинный путь для запуска после перезагрузки. Перенесите Калибр в папку с более коротким путём.");
        }
        if (host.Pending != null || host.RunOnce != null || host.ReadBoot() != BootSetting.Normal)
        {
            throw new InvalidOperationException("Уже запланировано удаление или изменён режим загрузки. Проверьте параметры Windows.");
        }
        token.ThrowIfCancellationRequested();
        try
        {
            host.Pending = command;
            host.PlanId = planId;
            host.RunOnce = command;
            if (host.Pending != command || host.RunOnce != command || host.PlanId != planId)
            {
                throw new InvalidOperationException("Windows не подтвердила запуск Калибра после перезагрузки.");
            }
            token.ThrowIfCancellationRequested();
            host.SetMinimal(true);
            if (host.ReadBoot() != BootSetting.Minimal)
            {
                throw new InvalidOperationException("Не удалось подтвердить переход в безопасный режим.");
            }
            token.ThrowIfCancellationRequested();
            host.Restart();
        }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            if (host.Pending == command)
            {
                try { Restore(host, command); }
                catch (Exception recovery) when (recovery is not OutOfMemoryException)
                {
                    throw new InvalidOperationException("Подготовка прервана. Проверьте обычную загрузку до перезагрузки ПК. " +
                        recovery.Message, new AggregateException(failure, recovery));
                }
            }
            throw;
        }
    }

    internal static string? PrepareRemoval(ISafeModeHost host, GpuVendor vendor, bool block, bool safeMode, bool elevated, string? exePath)
    {
        string? pending = host.Pending;
        if (!CanResume(safeMode, elevated, pending, exePath, vendor, block) || host.ReadBoot() != BootSetting.Minimal)
        {
            throw new InvalidOperationException("Не удалось подтвердить запланированное удаление в безопасном режиме. Драйвер не удалён.");
        }
        // Отсутствие или повреждение подтверждения отменяет удаление, но не возврат загрузки.
        try { return host.PlanId; }
        finally { Restore(host, pending!); }
    }

    internal static void Restore(ISafeModeHost host, string expected)
    {
        if (host.Pending != expected || !IsRemovalCommand(expected))
        {
            throw new InvalidOperationException("Запись о запланированном удалении изменилась.");
        }
        // Даже при отказе записи в реестр сначала возвращаем обычную загрузку.
        try
        {
            BootSetting mode = host.ReadBoot();
            if (mode == BootSetting.Minimal)
            {
                host.SetMinimal(false);
            }
            if (mode == BootSetting.Other || host.ReadBoot() != BootSetting.Normal)
            {
                throw new InvalidOperationException("Обычная загрузка не подтверждена. Проверьте настройки загрузки Windows.");
            }
        }
        finally
        {
            // Windows обычно удаляет RunOnce перед запуском. Чужую команду не стираем.
            if (host.RunOnce == expected)
            {
                host.RunOnce = null;
            }
        }
        if (host.RunOnce != null || host.Pending != expected)
        {
            throw new InvalidOperationException("Команда запуска изменилась. Удаление драйвера остановлено.");
        }
        host.PlanId = null;
        host.Pending = null;
        if (host.Pending != null || host.PlanId != null)
        {
            throw new InvalidOperationException("Не удалось снять отметку о запланированном удалении.");
        }
    }

    internal static BootSetting ParseBoot(string output)
    {
        string[] lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (!lines.Any(line => line.EndsWith("{current}", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("Не удалось определить текущую запись загрузки Windows.");
        }
        foreach (string line in lines)
        {
            var parts = line.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts[0].Equals("safeboot", StringComparison.OrdinalIgnoreCase))
            {
                return parts.Length == 2 && parts[1].Equals("minimal", StringComparison.OrdinalIgnoreCase)
                    ? BootSetting.Minimal : BootSetting.Other;
            }
        }
        return BootSetting.Normal;
    }

    private sealed class WindowsHost : ISafeModeHost
    {
        private const string RunOnceKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce";
        private const string ValueName = "*KalibrDriverRemoval";
        private const string PendingKey = @"SOFTWARE\Kalibr";
        private const string PendingName = "PendingDriverRemoval";
        private const string PlanName = "PendingDriverRemovalPlan";

        public string? Pending { get => Read(PendingKey, PendingName); set => Write(PendingKey, PendingName, value); }
        public string? PlanId { get => Read(PendingKey, PlanName); set => Write(PendingKey, PlanName, value); }
        public string? RunOnce { get => Read(RunOnceKey, ValueName); set => Write(RunOnceKey, ValueName, value); }

        private static string? Read(string path, string name)
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = root.OpenSubKey(path);
            return key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) switch
            {
                null => null,
                string text => text,
                _ => throw new InvalidOperationException("Неверный формат команды запуска Калибра."),
            };
        }

        private static void Write(string path, string name, string? value)
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = root.CreateSubKey(path, writable: true);
            if (value == null) { key.DeleteValue(name, false); }
            else { key.SetValue(name, value, RegistryValueKind.String); }
            key.Flush();
        }

        public BootSetting ReadBoot() => ParseBoot(Run("bcdedit.exe", "/enum {current}"));
        public void SetMinimal(bool enabled) => Run("bcdedit.exe", enabled ? "/set {current} safeboot minimal" : "/deletevalue {current} safeboot");
        public void Restart() => Run("shutdown.exe", "/r /t 5");

        private static string Run(string file, string arguments)
        {
            var (code, output) = ProcessRunner.Run(Path.Combine(Environment.SystemDirectory, file), arguments, 60);
            return code == 0 ? output : throw new InvalidOperationException($"Windows отклонила команду {file} ({code}). {output}");
        }
    }

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);
}
