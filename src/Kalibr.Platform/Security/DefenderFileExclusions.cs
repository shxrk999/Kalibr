using System.Management;
using Kalibr.Core.Security;

namespace Kalibr.Platform.Security;

public sealed class DefenderFileExclusions : IDefenderFileExclusions
{
    private const string Provider = @"\\.\root\Microsoft\Windows\Defender";
    public bool Contains(string path)
    {
        using var searcher = new ManagementObjectSearcher(Provider, "SELECT * FROM MSFT_MpPreference");
        using var result = searcher.Get();
        foreach (ManagementObject item in result)
        {
            using (item)
            {
                var paths = (string[]?)item["ExclusionPath"] ?? [];
                if (paths.Any(p => p.StartsWith("N/A", StringComparison.OrdinalIgnoreCase)) ||
                    item.Properties.Cast<PropertyData>().Any(p => p.Name.StartsWith("HideExclusionsFromLocal", StringComparison.OrdinalIgnoreCase) && p.Value is true))
                {
                    throw new UnauthorizedAccessException("Список исключений скрыт Windows.");
                }

                return paths.Contains(path, StringComparer.OrdinalIgnoreCase);
            }
        }

        throw new InvalidOperationException("Defender не вернул параметры исключений.");
    }

    public void Add(string path) => Change("Add", path);
    public void Remove(string path) => Change("Remove", path);

    private static void Change(string method, string path)
    {
        using var settings = new ManagementClass(new ManagementScope(Provider), new ManagementPath("MSFT_MpPreference"), null);
        using var input = settings.GetMethodParameters(method);
        input["ExclusionPath"] = new[] { path };
        using var output = settings.InvokeMethod(method, input, null);
        if (output?["ReturnValue"] is not uint status || status != 0)
        {
            throw new InvalidOperationException($"Windows отклонила изменение исключения Defender (код {output?["ReturnValue"]}).");
        }
    }
}
