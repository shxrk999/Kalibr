using Kalibr.Core.SystemApi;

namespace Kalibr.Platform.SystemImpl;

public sealed class WindowsMemoryCompression : IMemoryCompression
{
    public bool? GetEnabled()
    {
        var (code, output) = Run("(Get-MMAgent -ErrorAction Stop).MemoryCompression");
        return code == 0 && bool.TryParse(output, out bool enabled) ? enabled : null;
    }

    public void SetEnabled(bool enabled)
    {
        string command = enabled ? "Enable-MMAgent" : "Disable-MMAgent";
        var (code, output) = Run(command + " -MemoryCompression -ErrorAction Stop");
        if (code != 0)
        {
            throw new InvalidOperationException("Windows не изменила состояние сжатия памяти. " + output);
        }
    }

    private static (int Code, string Output) Run(string command) =>
        ProcessRunner.Run("powershell.exe", $"-NoProfile -NonInteractive -Command \"{command}\"", 20);
}
