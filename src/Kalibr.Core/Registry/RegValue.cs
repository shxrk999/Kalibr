using System.Globalization;
using System.Text.Json;

namespace Kalibr.Core.Registry;

/// <summary>Тип значения реестра (повторяет REG_*).</summary>
public enum RegKind
{
    None,
    String,
    ExpandString,
    Binary,
    DWord,
    QWord,
    MultiString,
}

/// <summary>Значение реестра. Data: int для DWord, long для QWord, string, string[] или byte[].</summary>
public sealed class RegValue
{
    public RegValue(RegKind kind, object data)
    {
        Kind = kind;
        Data = kind switch
        {
            RegKind.DWord => data is int ? data : throw new ArgumentException("DWORD должен быть int", nameof(data)),
            RegKind.QWord => data is long ? data : throw new ArgumentException("QWORD должен быть long", nameof(data)),
            RegKind.String or RegKind.ExpandString => data is string ? data : throw new ArgumentException("Нужна строка", nameof(data)),
            RegKind.MultiString => data is string[] ? data : throw new ArgumentException("Нужен массив строк", nameof(data)),
            RegKind.Binary or RegKind.None => data is byte[] ? data : throw new ArgumentException("Нужен массив байт", nameof(data)),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
    }

    public RegKind Kind { get; }

    public object Data { get; }

    public static RegValue Dword(int value) => new(RegKind.DWord, value);

    public static RegValue Dword(uint value) => new(RegKind.DWord, unchecked((int)value));

    public static RegValue Qword(long value) => new(RegKind.QWord, value);

    public static RegValue Str(string value) => new(RegKind.String, value);

    public static RegValue Expand(string value) => new(RegKind.ExpandString, value);

    public static RegValue Bin(params byte[] value) => new(RegKind.Binary, value);

    public static RegValue Multi(params string[] value) => new(RegKind.MultiString, value);

    public bool ValueEquals(RegValue? other)
    {
        if (other is null || other.Kind != Kind)
        {
            return false;
        }

        return Data switch
        {
            byte[] a => a.AsSpan().SequenceEqual((byte[])other.Data),
            string[] a => a.SequenceEqual((string[])other.Data),
            _ => Data.Equals(other.Data),
        };
    }

    /// <summary>Понятная запись значения для предпросмотра и журнала.</summary>
    public string Describe()
    {
        return Data switch
        {
            int i => $"{(uint)i} (0x{(uint)i:X})",
            long l => l.ToString(CultureInfo.InvariantCulture),
            string s => $"«{s}»",
            string[] arr => string.Join("; ", arr.Select(s => $"«{s}»")),
            byte[] b => b.Length == 0 ? "(пусто)" : Convert.ToHexString(b.AsSpan(0, Math.Min(b.Length, 32))) + (b.Length > 32 ? "…" : string.Empty),
            _ => Data.ToString() ?? string.Empty,
        };
    }

    public override string ToString() => $"{Kind}: {Describe()}";
}

/// <summary>Запись значения реестра в журнал отката и обратно (без потерь).</summary>
public static class RegValueCodec
{
    public const string KindKey = "kind";
    public const string ValueKey = "value";
    public const string AbsentKind = "absent";

    public static void Encode(RegValue? value, IDictionary<string, string?> data)
    {
        if (value is null)
        {
            data[KindKey] = AbsentKind;
            data[ValueKey] = null;
            return;
        }

        data[KindKey] = value.Kind.ToString();
        data[ValueKey] = value.Data switch
        {
            int i => i.ToString(CultureInfo.InvariantCulture),
            long l => l.ToString(CultureInfo.InvariantCulture),
            string s => s,
            string[] arr => JsonSerializer.Serialize(arr),
            byte[] b => Convert.ToBase64String(b),
            _ => throw new InvalidOperationException("Неизвестный тип значения реестра"),
        };
    }

    /// <summary>Возвращает null, если значения не было.</summary>
    public static RegValue? Decode(IReadOnlyDictionary<string, string?> data)
    {
        if (!data.TryGetValue(KindKey, out string? kindText) || kindText is null)
        {
            throw new FormatException("В записи нет типа значения реестра");
        }

        if (kindText == AbsentKind)
        {
            return null;
        }

        RegKind kind = Enum.Parse<RegKind>(kindText);
        string raw = data.TryGetValue(ValueKey, out string? v) ? v ?? string.Empty : string.Empty;
        return kind switch
        {
            RegKind.DWord => RegValue.Dword(int.Parse(raw, CultureInfo.InvariantCulture)),
            RegKind.QWord => RegValue.Qword(long.Parse(raw, CultureInfo.InvariantCulture)),
            RegKind.String => RegValue.Str(raw),
            RegKind.ExpandString => RegValue.Expand(raw),
            RegKind.MultiString => RegValue.Multi(JsonSerializer.Deserialize<string[]>(raw) ?? Array.Empty<string>()),
            RegKind.Binary => RegValue.Bin(Convert.FromBase64String(raw)),
            RegKind.None => new RegValue(RegKind.None, Convert.FromBase64String(raw)),
            _ => throw new FormatException("Неизвестный тип значения реестра"),
        };
    }
}
