using System.Diagnostics;
using Kalibr.Core.Security;
using Kalibr.Platform.Security;
using Kalibr.Platform.SystemImpl;
using Microsoft.Win32;

namespace Kalibr.Platform.Apps;

/// <summary>
/// Google Chrome: версия установленного и установка последней версии из официального установщика
/// Chrome Enterprise (dl.google.com) с проверкой подписи Google LLC.
/// </summary>
public sealed class ChromeInstaller
{
    public const string MsiUrl = "https://dl.google.com/dl/chrome/install/googlechromestandaloneenterprise64.msi";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(30) };

    public static string? ExePath()
    {
        foreach (RegistryKey root in new[] { Microsoft.Win32.Registry.LocalMachine, Microsoft.Win32.Registry.CurrentUser })
        {
            using RegistryKey? key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\chrome.exe");
            if (key?.GetValue(null) is string path && File.Exists(path))
            {
                return path;
            }
        }

        return null;
    }

    public static string? InstalledVersion() => ExePath() is { } exe ? FileVersionInfo.GetVersionInfo(exe).ProductVersion : null;

    /// <summary>Скачивает, проверяет подпись и устанавливает. Возвращает установленную версию.</summary>
    public async Task<string?> DownloadAndInstallAsync(string downloadDir, Action<double?> progress, CancellationToken token)
    {
        Directory.CreateDirectory(downloadDir);
        string file = Path.Combine(downloadDir, "googlechromestandaloneenterprise64.msi");
        await Download(MsiUrl, file, progress, token).ConfigureAwait(false);

        SignatureInfo signature = Authenticode.Verify(file);
        if (!Publisher.IsTrusted(signature, Publisher.Google))
        {
            File.Delete(file);
            throw new InvalidOperationException($"Установщик не подписан Google ({signature.Message}, владелец: {signature.Organization ?? "нет"}). Файл удалён.");
        }

        progress(null);
        (int code, string output) = ProcessRunner.Run("msiexec.exe", $"/i \"{file}\" /qn /norestart", 1800);
        if (code is not (0 or 3010))
        {
            throw new InvalidOperationException($"Установщик Chrome завершился с кодом {code}. {output}".Trim());
        }

        return InstalledVersion();
    }

    internal static async Task Download(string url, string file, Action<double?> progress, CancellationToken token)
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
}
