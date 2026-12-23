using System.Diagnostics;
using System.IO.Compression;
using System.Management;
using System.Net;
using System.Runtime.InteropServices;
using Kalibr.Core.Drivers;
using Kalibr.Core.Hardware;
using Kalibr.Core.Safety;
using Kalibr.Core.Security;
using Kalibr.Platform.Security;
using Kalibr.Platform.SystemImpl;

namespace Kalibr.Platform.Drivers;

/// <summary>Скачивание с прогрессом и отменой; HTTP-запросы с заголовками браузера.</summary>
public static class Web
{
    private static readonly HttpClient Http = CreateClient();

    public static async Task<string> GetStringAsync(string url, CancellationToken token)
    {
        using HttpResponseMessage response = await Http.GetAsync(url, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
    }

    /// <summary>Код ответа страницы (null — нет ответа). Нужен, чтобы отличить «не найдено» (404).</summary>
    public static async Task<int?> StatusAsync(string url, CancellationToken token)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            cts.CancelAfter(TimeSpan.FromSeconds(8));
            using HttpResponseMessage response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            return (int)response.StatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return null;
        }
    }

    /// <summary>Есть ли файл на сервере (HEAD 200).</summary>
    public static async Task<bool> ExistsAsync(string url, CancellationToken token)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, url);
            using HttpResponseMessage response = await Http.SendAsync(request, token).ConfigureAwait(false);
            return response.StatusCode == HttpStatusCode.OK;
        }
        catch (HttpRequestException)
        {
            return false;
        }
    }

    public static async Task DownloadAsync(string url, string file, Action<double?> progress, CancellationToken token)
    {
        using HttpResponseMessage response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        long? total = response.Content.Headers.ContentLength;
        string tmp = file + ".part";
        await using (Stream input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
        await using (var output = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
        {
            var buffer = new byte[81920];
            long read = 0;
            int n;
            while ((n = await input.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, n), token).ConfigureAwait(false);
                read += n;
                progress(total > 0 ? 100.0 * read / total.Value : null);
            }
        }

        File.Move(tmp, file, overwrite: true);
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(60) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/157.0 Safari/537.36");
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("ru-RU,ru;q=0.9,en;q=0.8");
        return client;
    }
}

/// <summary>Драйвер NVIDIA: проверка обновления через сервис nvidia.com, скачивание, проверка подписи, установка.</summary>
public sealed class NvidiaDriverService
{
    public async Task<DriverCheck> CheckAsync(GpuInfo gpu, bool laptop, CancellationToken token)
    {
        NvRelease[] candidates = NvidiaDriverCatalog.Candidates(gpu.Name, laptop).ToArray();
        foreach (NvRelease release in candidates)
        {
            token.ThrowIfCancellationRequested();
            if (await Web.ExistsAsync(release.Url, token).ConfigureAwait(false))
            {
                return NvidiaDriverCatalog.Compare(release, HardwareText.NvidiaDriverVersion(gpu.DriverVersion));
            }
        }

        return new DriverCheck(DriverCheckOutcome.NotFound, null, candidates.Length == 0
            ? $"Для «{gpu.Name}» в списке Astro Crew нет подходящего драйвера"
            : "Подходящие пакеты из списка Astro Crew недоступны на сервере NVIDIA");
    }

    /// <summary>Скачивает, проверяет подпись NVIDIA Corporation и запускает установщик.</summary>
    public async Task<int> DownloadAndInstallAsync(NvRelease release, string downloadDir, bool clean, bool silent, Action<string, double?> progress, CancellationToken token)
    {
        if (!Uri.TryCreate(release.Url, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !(uri.Host.EndsWith(".nvidia.com", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("Адрес драйвера не на сервере NVIDIA — загрузка отменена");
        }

        Directory.CreateDirectory(downloadDir);
        string file = Path.Combine(downloadDir, Path.GetFileName(uri.LocalPath));
        await Web.DownloadAsync(release.Url, file, p => progress($"Скачивание драйвера {release.Version}", p), token).ConfigureAwait(false);

        SignatureInfo signature = Authenticode.Verify(file);
        if (!Publisher.IsTrusted(signature, Publisher.Nvidia))
        {
            File.Delete(file);
            throw new InvalidOperationException($"Файл не подписан NVIDIA ({signature.Message}, владелец: {signature.Organization ?? "нет"}). Файл удалён.");
        }

        progress($"Установка драйвера {release.Version}", null);
        using Process p = Process.Start(new ProcessStartInfo(file, NvidiaLookup.InstallerArguments(clean, silent)) { UseShellExecute = true })
                          ?? throw new InvalidOperationException("Не удалось запустить установщик");
        await p.WaitForExitAsync(token).ConfigureAwait(false);
        return p.ExitCode;
    }
}

public sealed record WuDriver(int Index, string Title, string DriverClass, string Manufacturer, DateTime? Date)
{
    public string DateText => DeviceRules.DateText(Date);

    internal static bool IsAllowed(string? cls) =>
        !string.IsNullOrWhiteSpace(cls) && !ProtectedItems.IsProtectedDeviceClass(cls);
}

/// <summary>Драйверы из каталога Windows Update через Windows Update Agent (Microsoft.Update.Session, тип Driver).</summary>
public sealed class WindowsUpdateDrivers
{
    private dynamic? found;
    private IReadOnlyList<WuDriver> offered = [];

    public IReadOnlyList<WuDriver> Search()
    {
        offered = [];
        found = null;
        dynamic session = Create("Microsoft.Update.Session");
        session.ClientApplicationID = "Kalibr";
        dynamic searcher = session.CreateUpdateSearcher();
        dynamic result = searcher.Search("IsInstalled=0 and Type='Driver'");
        found = result.Updates;
        var list = new List<WuDriver>();
        for (int i = 0; i < (int)found!.Count; i++)
        {
            dynamic u = found.Item(i);
            string cls = (string?)u.DriverClass ?? string.Empty;
            if (!WuDriver.IsAllowed(cls))
            {
                continue; // Пропускаем Bluetooth, принтеры и сканеры
            }

            DateTime? date = null;
            try
            {
                date = (DateTime)u.DriverVerDate;
            }
            catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
            {
                // У драйвера нет даты.
            }

            list.Add(new WuDriver(i, (string)u.Title, cls, (string?)u.DriverManufacturer ?? string.Empty, date));
        }

        offered = list.ToArray();
        return list;
    }

    /// <summary>Скачать и установить отмеченные. Возвращает текст результата и нужна ли перезагрузка.</summary>
    public (bool Ok, bool RebootRequired, string Message) Install(IEnumerable<WuDriver> selected, Action<string> progress)
    {
        if (found == null)
        {
            throw new InvalidOperationException("Сначала найдите драйверы");
        }

        WuDriver[] drivers = selected.Distinct().ToArray();
        if (drivers.Length == 0 || drivers.Any(d => !offered.Any(row => ReferenceEquals(row, d)) || !WuDriver.IsAllowed(d.DriverClass)))
        {
            throw new InvalidOperationException("Выбор устарел. Повторите поиск и проверьте список драйверов.");
        }
        dynamic session = Create("Microsoft.Update.Session");
        session.ClientApplicationID = "Kalibr";
        dynamic collection = Create("Microsoft.Update.UpdateColl");
        foreach (WuDriver driver in drivers)
        {
            dynamic u = found.Item(driver.Index);
            if ((string?)u.DriverClass != driver.DriverClass || (string?)u.Title != driver.Title ||
                ((string?)u.DriverManufacturer ?? string.Empty) != driver.Manufacturer)
            {
                throw new InvalidOperationException("Список драйверов изменился. Повторите поиск.");
            }
            collection.Add(u);
        }
        for (int i = 0; i < drivers.Length; i++)
        {
            dynamic u = collection.Item(i);
            if (!(bool)u.EulaAccepted)
            {
                u.AcceptEula();
            }
        }

        progress("Скачивание драйверов");
        dynamic downloader = session.CreateUpdateDownloader();
        downloader.Updates = collection;
        dynamic download = downloader.Download();
        if ((int)download.ResultCode != 2)
        {
            return (false, false, "Не все выбранные драйверы загружены. Установка не запускалась.");
        }

        progress("Установка драйверов");
        dynamic installer = session.CreateUpdateInstaller();
        installer.Updates = collection;
        dynamic result = installer.Install();
        int code = (int)result.ResultCode; // 2 — успешно, 3 — с ошибками
        return (code == 2, (bool)result.RebootRequired, code switch
        {
            2 => "Установлено",
            3 => "Установлено не всё",
            _ => $"Windows Update не установил драйверы (код {code})",
        });
    }

    private static dynamic Create(string progId) =>
        Activator.CreateInstance(Type.GetTypeFromProgID(progId) ?? throw new InvalidOperationException("Windows Update недоступен"))!;
}

public sealed record NicInfo(string Name, string InterfaceAlias, string PnpDeviceId)
{
    public string? VenDev => InfSelector.VenDev(PnpDeviceId);
}

public sealed record NicPackage(string? InfPath, string? ExePath, string Message);

/// <summary>Драйвер проводной сетевой карты: выбор .inf и установка «как с диска» (UpdateDriverForPlugAndPlayDevicesW, INSTALLFLAG_FORCE).</summary>
public sealed partial class NicDriverInstaller
{
    private const uint InstallFlagForce = 0x00000001;

    /// <summary>Проводная физическая сетевая карта (NdisPhysicalMedium 14 — 802.3).</summary>
    public static NicInfo? WiredAdapter()
    {
        using var searcher = new ManagementObjectSearcher(new ManagementScope(@"\\.\root\StandardCimv2"),
            new ObjectQuery("SELECT Name, InterfaceDescription, PnPDeviceID, HardwareInterface, Virtual, NdisPhysicalMedium, MediaConnectState FROM MSFT_NetAdapter"));
        return searcher.Get().Cast<ManagementBaseObject>()
            .Where(n => n["HardwareInterface"] is true && n["Virtual"] is not true && Convert.ToInt32(n["NdisPhysicalMedium"], System.Globalization.CultureInfo.InvariantCulture) == 14)
            .OrderByDescending(n => Convert.ToInt32(n["MediaConnectState"], System.Globalization.CultureInfo.InvariantCulture) == 1)
            .Select(n => new NicInfo(n["InterfaceDescription"]?.ToString() ?? string.Empty, n["Name"]?.ToString() ?? string.Empty, n["PnPDeviceID"]?.ToString() ?? string.Empty))
            .FirstOrDefault();
    }

    /// <summary>Разбирает выбранное: .zip распаковывается, в папке ищется подходящий .inf, .exe запускается как есть.</summary>
    public static NicPackage Prepare(string path, NicInfo nic, string workDir, bool windows11)
    {
        if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return new NicPackage(null, path, "Установщик производителя");
        }

        string folder = path;
        if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            folder = Path.Combine(workDir, "nic-" + Guid.NewGuid().ToString("N"));
            ZipFile.ExtractToDirectory(path, folder, overwriteFiles: false);
        }
        else if (path.EndsWith(".inf", StringComparison.OrdinalIgnoreCase))
        {
            folder = Path.GetDirectoryName(path) ?? path;
        }

        if (nic.VenDev is not string venDev)
        {
            return new NicPackage(null, null, "Не удалось определить код сетевой карты");
        }

        var infs = Directory.EnumerateFiles(folder, "*.inf", new System.IO.EnumerationOptions
            { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })
            .Select(f => (Path: f, Text: SafeRead(f)))
            .ToList();
        string? inf = path.EndsWith(".inf", StringComparison.OrdinalIgnoreCase)
            ? InfSelector.Select(infs.Where(i => i.Path.Equals(path, StringComparison.OrdinalIgnoreCase)), venDev, windows11)
            : InfSelector.Select(infs, venDev, windows11);
        return inf == null
            ? new NicPackage(null, null, $"В драйвере нет .inf для этой карты ({venDev}, 64-бит)")
            : new NicPackage(inf, null, inf);
    }

    /// <summary>Установка .inf на карту. Возвращает, нужна ли перезагрузка.</summary>
    public static bool InstallInf(string infPath, NicInfo nic)
    {
        string hardwareId = "PCI\\" + (nic.VenDev ?? throw new InvalidOperationException("Нет кода карты"));
        if (!UpdateDriverForPlugAndPlayDevicesW(IntPtr.Zero, hardwareId, infPath, InstallFlagForce, out bool reboot))
        {
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError(), "Windows не установила драйвер");
        }

        return reboot;
    }

    /// <summary>Перезапуск адаптера (интернет пропадёт на несколько секунд).</summary>
    public static void RestartAdapter(NicInfo nic)
    {
        (int code, _) = ProcessRunner.Run("powershell.exe", $"-NoProfile -NonInteractive -Command \"Restart-NetAdapter -Name '{nic.InterfaceAlias.Replace("'", "''", StringComparison.Ordinal)}' -Confirm:$false -ErrorAction Stop\"", 120);
        if (code != 0)
        {
            throw new InvalidOperationException("Драйвер установлен, но перезапустить сетевую карту не удалось. Перезагрузите ПК.");
        }
    }

    private static string SafeRead(string file)
    {
        try
        {
            return File.ReadAllText(file);
        }
        catch (IOException)
        {
            return string.Empty;
        }
    }

    [LibraryImport("newdev.dll", EntryPoint = "UpdateDriverForPlugAndPlayDevicesW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UpdateDriverForPlugAndPlayDevicesW(IntPtr hwnd, string hardwareId, string fullInfPath, uint installFlags, [MarshalAs(UnmanagedType.Bool)] out bool rebootRequired);
}

/// <summary>Устройства ПК, драйверы которых стоит проверить (Win32_PnPSignedDriver, Win32_PnPEntity).</summary>
public static class DeviceInventory
{
    public static IReadOnlyList<DeviceRow> List()
    {
        var rows = new List<DeviceRow>();
        var problems = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        using (var entities = new ManagementObjectSearcher("SELECT DeviceID, Name, PNPClass, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0"))
        {
            foreach (ManagementBaseObject e in entities.Get())
            {
                int code = Convert.ToInt32(e["ConfigManagerErrorCode"], System.Globalization.CultureInfo.InvariantCulture);
                if (DeviceRules.IsSkipped(code))
                {
                    continue;
                }

                string id = e["DeviceID"]?.ToString() ?? string.Empty;
                problems[id] = code;
                if (code == 28)
                {
                    string cls = e["PNPClass"]?.ToString() ?? string.Empty;
                    rows.Add(new DeviceRow(e["Name"]?.ToString() ?? id, DeviceRules.Classes.GetValueOrDefault(cls, cls), string.Empty, string.Empty, string.Empty, DeviceRules.Problem(code)));
                }
            }
        }

        using var drivers = new ManagementObjectSearcher("SELECT DeviceID, DeviceName, DeviceClass, DriverVersion, DriverDate, DriverProviderName FROM Win32_PnPSignedDriver");
        foreach (ManagementBaseObject d in drivers.Get())
        {
            string cls = d["DeviceClass"]?.ToString() ?? string.Empty;
            string provider = d["DriverProviderName"]?.ToString() ?? string.Empty;
            string id = d["DeviceID"]?.ToString() ?? string.Empty;
            bool hasProblem = problems.TryGetValue(id, out int code);
            if (!DeviceRules.Classes.TryGetValue(cls, out string? type) && !hasProblem)
            {
                continue;
            }

            // Только драйверы производителей: стандартные драйверы Windows и программные устройства не показываются.
            // Исключение — звук: «High Definition Audio Device» от Microsoft значит, что драйвера производителя нет.
            bool software = id.StartsWith(@"ROOT\", StringComparison.OrdinalIgnoreCase) || id.StartsWith(@"SWD\", StringComparison.OrdinalIgnoreCase);
            bool microsoft = provider.Contains("Microsoft", StringComparison.OrdinalIgnoreCase);
            if (!hasProblem && (software || (microsoft && !cls.Equals("MEDIA", StringComparison.OrdinalIgnoreCase))))
            {
                continue;
            }

            if (ProtectedItems.IsProtectedDeviceClass(cls) && !cls.Equals("Bluetooth", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            DateTime? date = null;
            if (d["DriverDate"]?.ToString() is { Length: >= 8 } raw)
            {
                try
                {
                    date = ManagementDateTimeConverter.ToDateTime(raw);
                }
                catch (ArgumentOutOfRangeException)
                {
                }
            }

            rows.Add(new DeviceRow(d["DeviceName"]?.ToString() ?? id, type ?? cls, d["DriverVersion"]?.ToString() ?? string.Empty,
                DeviceRules.DateText(date), provider, hasProblem ? DeviceRules.Problem(code) : null));
        }

        return rows.OrderByDescending(r => r.Problem != null).ThenBy(r => r.Type).ThenBy(r => r.Name).ToArray();
    }
}
