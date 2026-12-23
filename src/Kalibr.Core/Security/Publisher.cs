namespace Kalibr.Core.Security;

/// <summary>Результат проверки цифровой подписи файла.</summary>
public sealed record SignatureInfo(bool Valid, string? Subject, string Message)
{
    /// <summary>Организация (O=) из имени владельца сертификата.</summary>
    public string? Organization => Publisher.Organization(Subject);
}

public static class Publisher
{
    public const string Google = "Google LLC";
    public const string Nvidia = "NVIDIA Corporation";
    public const string Microsoft = "Microsoft Corporation";

    /// <summary>«CN=Google LLC, O=Google LLC, L=Mountain View, S=California, C=US» → «Google LLC».</summary>
    public static string? Organization(string? subject)
    {
        if (string.IsNullOrWhiteSpace(subject))
        {
            return null;
        }

        foreach (string part in SplitDn(subject))
        {
            string p = part.Trim();
            if (p.StartsWith("O=", StringComparison.OrdinalIgnoreCase))
            {
                return p[2..].Trim().Trim('"');
            }
        }

        return null;
    }

    /// <summary>Подпись действительна и выдана ожидаемой организации (точное совпадение O=).</summary>
    public static bool IsTrusted(SignatureInfo info, string expectedOrganization) =>
        info.Valid && string.Equals(info.Organization, expectedOrganization, StringComparison.Ordinal);

    private static IEnumerable<string> SplitDn(string dn)
    {
        var current = new System.Text.StringBuilder();
        bool quoted = false;
        foreach (char c in dn)
        {
            if (c == '"')
            {
                quoted = !quoted;
            }

            if (c == ',' && !quoted)
            {
                yield return current.ToString();
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        if (current.Length > 0)
        {
            yield return current.ToString();
        }
    }
}
