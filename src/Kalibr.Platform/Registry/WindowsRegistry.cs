using System.Security;
using Kalibr.Core.Changes;
using Kalibr.Core.Registry;
using Microsoft.Win32;

namespace Kalibr.Platform.Registry;

/// <summary>Реестр Windows, всегда 64-битное представление.</summary>
public sealed class WindowsRegistry : IRegistry
{
    public RegValue? GetValue(string keyPath, string name)
    {
        using RegistryKey? key = Open(keyPath, writable: false);
        if (key == null)
        {
            return null;
        }

        object? data = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (data == null)
        {
            return null;
        }

        RegistryValueKind kind = key.GetValueKind(name);
        return kind switch
        {
            RegistryValueKind.DWord => RegValue.Dword((int)data),
            RegistryValueKind.QWord => RegValue.Qword((long)data),
            RegistryValueKind.String => RegValue.Str((string)data),
            RegistryValueKind.ExpandString => RegValue.Expand((string)data),
            RegistryValueKind.MultiString => RegValue.Multi((string[])data),
            RegistryValueKind.Binary => RegValue.Bin((byte[])data),
            _ => new RegValue(RegKind.None, data as byte[] ?? Array.Empty<byte>()),
        };
    }

    public void SetValue(string keyPath, string name, RegValue value)
    {
        Guard(keyPath, () =>
        {
            (RegistryKey root, string sub) = Root(keyPath);
            using (root)
            {
                using RegistryKey key = root.CreateSubKey(sub, writable: true)
                                        ?? throw new ChangeDeniedException($"Не удалось открыть раздел {keyPath}");
                key.SetValue(name, value.Data, ToKind(value.Kind));
            }
        });
    }

    public bool DeleteValue(string keyPath, string name)
    {
        bool deleted = false;
        Guard(keyPath, () =>
        {
            using RegistryKey? key = Open(keyPath, writable: true);
            if (key != null && key.GetValue(name) != null)
            {
                key.DeleteValue(name, throwOnMissingValue: false);
                deleted = true;
            }
        });
        return deleted;
    }

    public bool KeyExists(string keyPath)
    {
        try
        {
            using RegistryKey? key = Open(keyPath, writable: false);
            return key != null;
        }
        catch (SecurityException)
        {
            // Раздел есть, но закрыт.
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    public bool DeleteKeyIfEmpty(string keyPath)
    {
        // Корни и разделы первого уровня (HKLM\SOFTWARE и т. п.) не удаляются никогда.
        string? parent = RegPath.Parent(keyPath);
        if (parent == null || !RegPath.Split(keyPath).SubKey.Contains('\\', StringComparison.Ordinal))
        {
            return false;
        }

        bool deleted = false;
        Guard(keyPath, () =>
        {
            using (RegistryKey? key = Open(keyPath, writable: false))
            {
                if (key == null || key.SubKeyCount > 0 || key.ValueCount > 0)
                {
                    return;
                }
            }

            using RegistryKey? parentKey = Open(parent, writable: true);
            if (parentKey == null)
            {
                return;
            }

            string leaf = RegPath.Normalize(keyPath)[(RegPath.Normalize(parent).Length + 1)..];
            parentKey.DeleteSubKey(leaf, throwOnMissingSubKey: false);
            deleted = true;
        });
        return deleted;
    }

    public IReadOnlyList<string> GetSubKeyNames(string keyPath)
    {
        try
        {
            using RegistryKey? key = Open(keyPath, writable: false);
            return key?.GetSubKeyNames() ?? Array.Empty<string>();
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
    }

    public IReadOnlyList<string> GetValueNames(string keyPath)
    {
        try
        {
            using RegistryKey? key = Open(keyPath, writable: false);
            return key?.GetValueNames() ?? Array.Empty<string>();
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
    }

    private static RegistryKey? Open(string keyPath, bool writable)
    {
        (RegistryKey root, string sub) = Root(keyPath);
        using (root)
        {
            return sub.Length == 0 ? root.OpenSubKey(string.Empty, writable) : root.OpenSubKey(sub, writable);
        }
    }

    private static (RegistryKey Root, string SubKey) Root(string keyPath)
    {
        (string hive, string sub) = RegPath.Split(keyPath);
        RegistryHive registryHive = hive switch
        {
            "HKLM" => RegistryHive.LocalMachine,
            "HKCU" => RegistryHive.CurrentUser,
            "HKU" => RegistryHive.Users,
            "HKCR" => RegistryHive.ClassesRoot,
            _ => throw new ArgumentException($"Неизвестный корень реестра: {hive}", nameof(keyPath)),
        };
        return (RegistryKey.OpenBaseKey(registryHive, RegistryView.Registry64), sub);
    }

    private static RegistryValueKind ToKind(RegKind kind) => kind switch
    {
        RegKind.DWord => RegistryValueKind.DWord,
        RegKind.QWord => RegistryValueKind.QWord,
        RegKind.String => RegistryValueKind.String,
        RegKind.ExpandString => RegistryValueKind.ExpandString,
        RegKind.MultiString => RegistryValueKind.MultiString,
        RegKind.Binary => RegistryValueKind.Binary,
        _ => RegistryValueKind.None,
    };

    private static void Guard(string keyPath, Action action)
    {
        try
        {
            action();
        }
        catch (SecurityException ex)
        {
            throw new ChangeDeniedException($"Windows не даёт изменить раздел {keyPath}", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new ChangeDeniedException($"Windows не даёт изменить раздел {keyPath}", ex);
        }
    }
}
