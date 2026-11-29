using System.Text.Json;

namespace AutoBuild;

internal readonly record struct LevelInterval(uint Min, uint Max)
{
    public static LevelInterval All => new(0, uint.MaxValue);
    public bool Contains(uint level) => level >= Min && level <= Max;
}

internal enum PassiveAttribute { Strength, Dexterity, Intelligence }
internal sealed record BuildPassive(string Id, LevelInterval Levels, uint WeaponSet, string? Text,
    int? GraphId = null, PassiveAttribute? Attribute = null);
internal sealed record BuildSupport(string Id, LevelInterval Levels, string? Text);
internal sealed record BuildSkill(string Id, LevelInterval Levels, string? Text, BuildSupport[] Supports,
    bool SupportOnly = false, bool CheckSupportCompatibility = true);
internal sealed record BuildInventorySlot(string Id, uint X, uint Y, LevelInterval Levels, string? UniqueName, string? Text);

internal sealed record BuildPlan(string Name, string? Author, string? Link, string? Description,
    string? Ascendancy, BuildPassive[] Passives, BuildSkill[] Skills, BuildInventorySlot[] Inventory)
{
    public uint[] ChangeLevels() => Boundaries(Passives.Select(p => p.Levels)
        .Concat(GemIntervals()).Concat(Inventory.Select(i => i.Levels)));

    internal uint[] GemChangeLevels() => Boundaries(GemIntervals());

    private IEnumerable<LevelInterval> GemIntervals() =>
        Skills.SelectMany(s => s.Supports.Select(p => p.Levels).Append(s.Levels));

    private static uint[] Boundaries(IEnumerable<LevelInterval> intervals) => intervals
        .SelectMany(l => l.Max == uint.MaxValue ? new[] { l.Min } : [l.Min, l.Max + 1])
        .Where(l => l is > 0 and <= 100).Distinct().Order().ToArray();
}

internal static class BuildFile
{
    internal const int MaxBytes = 2 * 1024 * 1024;

    internal static BuildPlan Load(string path)
    {
        if (!string.Equals(Path.GetExtension(path), ".build", StringComparison.OrdinalIgnoreCase))
            throw new FormatException("Выберите файл .build.");
        using var input = File.OpenRead(path);
        if (input.Length > MaxBytes) throw new FormatException("Размер файла .build превышает 2 МБ.");
        using var reader = new StreamReader(input);
        return Parse(reader.ReadToEnd());
    }

    internal static BuildPlan Parse(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
        var root = doc.RootElement;
        RequireObject(root);
        return new(Required(root, "name"), Text(root, "author"), Text(root, "link"), Text(root, "description"),
            Text(root, "ascendancy"), ArrayOf(root, "passives", Passive), ArrayOf(root, "skills", Skill),
            ArrayOf(root, "inventory_slots", InventorySlot));
    }

    private static BuildPassive Passive(JsonElement row)
    {
        if (row.ValueKind == JsonValueKind.String) return new(Identifier(row), LevelInterval.All, 0, null);
        RequireObject(row);
        var weapon = Number(row, "weapon_set");
        if (weapon > 2) throw new FormatException("В поле weapon_set должно быть число от 0 до 2.");
        return new(Required(row, "id"), Levels(row), weapon, Text(row, "additional_text"));
    }

    private static BuildSkill Skill(JsonElement row)
    {
        if (row.ValueKind == JsonValueKind.String) return new(Identifier(row), LevelInterval.All, null, []);
        RequireObject(row);
        return new(Required(row, "id"), Levels(row), Text(row, "additional_text"), ArrayOf(row, "support_skills", Support));
    }

    private static BuildSupport Support(JsonElement row)
    {
        if (row.ValueKind == JsonValueKind.String) return new(Identifier(row), LevelInterval.All, null);
        RequireObject(row);
        return new(Required(row, "id"), Levels(row), Text(row, "additional_text"));
    }

    private static BuildInventorySlot InventorySlot(JsonElement row)
    {
        RequireObject(row);
        return new(Required(row, "inventory_id"), Number(row, "slot_x"), Number(row, "slot_y"), Levels(row),
            Text(row, "unique_name"), Text(row, "additional_text"));
    }

    private static LevelInterval Levels(JsonElement row)
    {
        var value = Property(row, "level_interval");
        if (value is null) return LevelInterval.All;
        if (value.Value.ValueKind == JsonValueKind.Number) return new(UInt(value.Value, "level_interval"), uint.MaxValue);
        if (value.Value.ValueKind != JsonValueKind.Array || value.Value.GetArrayLength() is < 1 or > 2)
            throw new FormatException("Поле level_interval должно содержать один или два уровня.");
        uint min = UInt(value.Value[0], "level_interval");
        uint max = value.Value.GetArrayLength() == 2 ? UInt(value.Value[1], "level_interval") : uint.MaxValue;
        if (min > max) throw new FormatException("Начальный уровень в level_interval выше конечного.");
        return new(min, max);
    }

    private static string Identifier(JsonElement value) =>
        value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()!
            : throw new FormatException("Пустой или недопустимый идентификатор в билде.");

    private static T[] ArrayOf<T>(JsonElement row, string name, Func<JsonElement, T> parse)
    {
        var list = Property(row, name);
        if (list is null) return [];
        if (list.Value.ValueKind != JsonValueKind.Array || list.Value.GetArrayLength() > 4096)
            throw new FormatException($"Недопустимое содержимое массива {name}.");
        return list.Value.EnumerateArray().Select(parse).ToArray();
    }

    private static void RequireObject(JsonElement row)
    {
        if (row.ValueKind != JsonValueKind.Object) throw new FormatException("Ожидался объект JSON с данными билда.");
    }

    private static JsonElement? Property(JsonElement row, string name) =>
        row.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;

    private static uint UInt(JsonElement row, string name) =>
        row.ValueKind == JsonValueKind.Number && row.TryGetUInt32(out var result)
            ? result : throw new FormatException($"В поле {name} ожидалось целое неотрицательное число.");

    private static uint Number(JsonElement row, string name) => Property(row, name) is { } value ? UInt(value, name) : 0;

    private static string Required(JsonElement row, string name) =>
        Text(row, name) is { } value && !string.IsNullOrWhiteSpace(value) ? value : throw new FormatException($"Поле {name} отсутствует или пусто.");

    private static string? Text(JsonElement row, string name) => Property(row, name) is { } value
        ? value.ValueKind == JsonValueKind.String ? value.GetString() : throw new FormatException($"В поле {name} ожидалась строка.")
        : null;
}
