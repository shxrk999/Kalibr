using Kalibr.Core.Registry;
using Kalibr.Core.Rollback;

namespace Kalibr.Core.Changes;

/// <summary>Установить значение реестра.</summary>
public sealed class RegistryValueChange : IChange
{
    public const string KindName = "registry";
    internal const string CreatedRootKey = "createdRoot";

    private readonly IRegistry registry;

    public RegistryValueChange(IRegistry registry, string keyPath, string name, RegValue value, string title)
    {
        this.registry = registry;
        KeyPath = RegPath.Normalize(keyPath);
        Name = name;
        Value = value;
        Title = title;
    }

    public string Kind => KindName;

    public string KeyPath { get; }

    public string Name { get; }

    public RegValue Value { get; }

    public string Target => RegPath.ValueTarget(KeyPath, Name);

    public string Title { get; }

    public bool IsApplied() => Value.ValueEquals(registry.GetValue(KeyPath, Name));

    public RollbackEntry Capture()
    {
        var entry = new RollbackEntry { Kind = Kind, Target = Target, Title = Title };
        RegValueCodec.Encode(registry.GetValue(KeyPath, Name), entry.Data);

        // Самый верхний из разделов, которых ещё нет: при откате пустые созданные разделы удаляются.
        string? createdRoot = null;
        for (string? key = KeyPath; key != null && key.Contains('\\', StringComparison.Ordinal); key = RegPath.Parent(key))
        {
            if (registry.KeyExists(key))
            {
                break;
            }

            createdRoot = key;
        }

        entry.Data[CreatedRootKey] = createdRoot;
        return entry;
    }

    public bool IsUnchanged(RollbackEntry before) => before.SameData(Capture());

    public void Apply()
    {
        registry.SetValue(KeyPath, Name, Value);
        if (!IsApplied())
        {
            throw new InvalidOperationException("Windows не подтвердила новое значение реестра.");
        }
    }

    public string DescribeCurrent() => registry.GetValue(KeyPath, Name)?.Describe() ?? "нет значения";

    public string DescribeTarget() => Value.Describe();

    public override string ToString() => $"{KeyPath}\\{Name} = {Value.Describe()}";
}

/// <summary>Возвращает значение реестра (или его отсутствие) и удаляет пустые созданные разделы.</summary>
public sealed class RegistryRestorer : IRestorer
{
    private readonly IRegistry registry;

    public RegistryRestorer(IRegistry registry)
    {
        this.registry = registry;
    }

    public string Kind => RegistryValueChange.KindName;

    public void Restore(RollbackEntry entry)
    {
        (string keyPath, string name) = RegPath.ParseValueTarget(entry.Target);
        RegValue? original = RegValueCodec.Decode(entry.Data);
        if (original != null)
        {
            registry.SetValue(keyPath, name, original);
            if (!original.ValueEquals(registry.GetValue(keyPath, name)))
            {
                throw new InvalidOperationException("Windows не подтвердила возврат исходного значения реестра.");
            }
            return;
        }

        registry.DeleteValue(keyPath, name);
        if (registry.GetValue(keyPath, name) != null)
        {
            throw new InvalidOperationException("Windows не удалила добавленное значение реестра.");
        }
        if (entry.Data.TryGetValue(RegistryValueChange.CreatedRootKey, out string? createdRoot) && !string.IsNullOrEmpty(createdRoot))
        {
            string root = RegPath.Normalize(createdRoot);
            for (string? key = keyPath; key != null; key = RegPath.Parent(key))
            {
                if (!registry.DeleteKeyIfEmpty(key) || key.Equals(root, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }
            }
        }
    }
}
