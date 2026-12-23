using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Kalibr.Core.Security;

namespace Kalibr.Platform.Security;

/// <summary>
/// Проверка встроенной цифровой подписи файла: WinVerifyTrust (WINTRUST_ACTION_GENERIC_VERIFY_V2)
/// и владелец сертификата подписи.
/// </summary>
public static partial class Authenticode
{
    private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
    private const uint WtdUiNone = 2;
    private const uint WtdRevokeNone = 0;
    private const uint WtdChoiceFile = 1;
    private const uint WtdStateActionVerify = 1;
    private const uint WtdStateActionClose = 2;

    public static SignatureInfo Verify(string path)
    {
        if (!File.Exists(path))
        {
            return new SignatureInfo(false, null, "Файл не найден");
        }

        IntPtr filePtr = Marshal.StringToHGlobalUni(path);
        try
        {
            var file = new WintrustFileInfo { CbStruct = (uint)Marshal.SizeOf<WintrustFileInfo>(), FilePath = filePtr };
            IntPtr fileInfo = Marshal.AllocHGlobal(Marshal.SizeOf<WintrustFileInfo>());
            try
            {
                Marshal.StructureToPtr(file, fileInfo, false);
                var data = new WintrustData
                {
                    CbStruct = (uint)Marshal.SizeOf<WintrustData>(),
                    UiChoice = WtdUiNone,
                    RevocationChecks = WtdRevokeNone,
                    UnionChoice = WtdChoiceFile,
                    FileInfo = fileInfo,
                    StateAction = WtdStateActionVerify,
                };
                Guid action = GenericVerifyV2;
                int result = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
                try
                {
                    if (result != 0)
                    {
                        return new SignatureInfo(false, null, $"Подпись недействительна или отсутствует (код 0x{result:X8})");
                    }

                    // Берём издателя из той же проверки, пока Windows удерживает цепочку сертификатов.
                    string? subject = ReadSignerSubject(data.StateData);
                    return string.IsNullOrWhiteSpace(subject)
                        ? new SignatureInfo(false, null, "Не удалось установить издателя подписанного файла")
                        : new SignatureInfo(true, subject, "Подпись действительна");
                }
                finally
                {
                    data.StateAction = WtdStateActionClose;
                    WinVerifyTrust(new IntPtr(-1), ref action, ref data);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(fileInfo);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(filePtr);
        }
    }

    private static string? ReadSignerSubject(IntPtr state)
    {
        if (state == IntPtr.Zero) return null;
        try
        {
            IntPtr provider = WTHelperProvDataFromStateData(state);
            if (provider == IntPtr.Zero) return null;
            IntPtr signer = WTHelperGetProvSignerFromChain(provider, 0, 0, 0);
            if (signer == IntPtr.Zero) return null;
            IntPtr leaf = WTHelperGetProvCertFromChain(signer, 0);
            if (leaf == IntPtr.Zero || Marshal.ReadInt32(leaf) < Marshal.SizeOf<ProviderCertHeader>()) return null;
            IntPtr context = Marshal.PtrToStructure<ProviderCertHeader>(leaf).Cert;
            if (context == IntPtr.Zero) return null;
            using var certificate = new X509Certificate2(context);
            return certificate.Subject;
        }
        catch (Exception ex) when (ex is CryptographicException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    // Первые поля CRYPT_PROVIDER_CERT. Контекстом сертификата владеет WinTrust.
    [StructLayout(LayoutKind.Sequential)]
    private struct ProviderCertHeader
    {
        public uint CbStruct;
        public IntPtr Cert;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WintrustFileInfo
    {
        public uint CbStruct;
        public IntPtr FilePath;
        public IntPtr File;
        public IntPtr KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WintrustData
    {
        public uint CbStruct;
        public IntPtr PolicyCallbackData;
        public IntPtr SipClientData;
        public uint UiChoice;
        public uint RevocationChecks;
        public uint UnionChoice;
        public IntPtr FileInfo;
        public uint StateAction;
        public IntPtr StateData;
        public IntPtr UrlReference;
        public uint ProvFlags;
        public uint UiContext;
        public IntPtr SignatureSettings;
    }

    [LibraryImport("wintrust.dll")]
    private static partial int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WintrustData data);

    [LibraryImport("wintrust.dll")]
    private static partial IntPtr WTHelperProvDataFromStateData(IntPtr state);

    [LibraryImport("wintrust.dll")]
    private static partial IntPtr WTHelperGetProvSignerFromChain(IntPtr provider, uint index, int counterSigner, uint counterIndex);

    [LibraryImport("wintrust.dll")]
    private static partial IntPtr WTHelperGetProvCertFromChain(IntPtr signer, uint index);
}
