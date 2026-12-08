using GameHelper;
using GameHelper.Plugin;
using GameHelper.RemoteEnums;
using GameHelper.RemoteObjects.Components;
using GameHelper.RemoteObjects.States.InGameStateObjects;
using GameOffsets.Objects.UiElement;
using GameOffsets.Objects.States.InGameState;
using System.Globalization;
using System.Numerics;

namespace CampaignGearAdvisor;

internal enum Surface { Vendor, Bag }
internal record Marker(nint Node, nint Item, Vector2 Position, Vector2 Size, Change Change, Surface Surface);

internal sealed class Observer(Catalog catalog, AdvisorSettings settings)
{
    internal readonly Dictionary<nint, Marker> Markers = [];
    internal nint VendorRoot;
    internal string[] SkillIds = [];
    internal string[] Titles = [];
    internal int Equipped, Reads, Evaluations, Cycles, KnownSkillCount;
    internal string Selected = "";
    internal Skill? Resolve(string id)
    {
        var canonical = SkillSockets.Canonical(id, sockets);
        return catalog.Skills.GetValueOrDefault(canonical) ?? catalog.Skills.GetValueOrDefault(canonical + "Player");
    }
    internal int VendorCount, VisibleCount;

    internal string[] Baseline = [], Examples = [];
    private readonly Dictionary<nint, (string Item, string Context, Change Result)> cache = [];
    private readonly Dictionary<nint, (ItemStruct Header, long Expiry, Gear? Item)> decoded = [];
    private (nint Inventory, int Revision, long Expires) socketCache;
    private SkillSockets.Entry[] sockets = [];
    internal void Clear() { Markers.Clear(); cache.Clear(); decoded.Clear(); SkillIds = []; Titles = []; Baseline = []; Examples = []; VisibleCount = VendorCount = 0; VendorRoot = 0; socketCache = default; sockets = []; }
    private void RefreshSockets(InventoryArrayStruct[] table)
    {
        var rows = table.Where(r => r.InventoryId == 47).Take(2).ToArray();
        if (rows.Length != 1 || !DevEdReader.TryRead<InventoryStruct>(rows[0].InventoryPtr0, out var header))
        {
            sockets = []; socketCache = default; return;
        }
        var now = Environment.TickCount64;
        if (socketCache.Inventory == rows[0].InventoryPtr0 && socketCache.Revision == header.ServerRequestCounter && now < socketCache.Expires) return;
        sockets = SkillSockets.Read(rows[0], catalog);
        socketCache = (rows[0].InventoryPtr0, header.ServerRequestCounter, now + 1800);
    }
    internal static Surface? PanelType(string title) => title.Trim().ToLowerInvariant() switch
    {
        "buy or sell" or "purchase" or "purchase items" or "buy items" or "buy" => Surface.Vendor,
        "inventory" => Surface.Bag,
        _ => null
    };

    internal IEnumerable<int> Scan()
    {
        var state = Core.States.InGameStateObject;
        var ui = state.GameUi;
        var thirdSlot = settings.MainSkill.Length == 0 ? ActionBar.ThirdSkill(ui.Address, catalog) : "";
        if (settings.MainSkill.Length == 0)
        {
            if (thirdSlot.Length > 0 && thirdSlot != Selected) Console.WriteLine($"[CampaignGearAdvisor] HUD slot 3: {thirdSlot}");
            Selected = thirdSlot;
        }
        var panels = new List<(nint Address, string Title)>();
        foreach (var panel in new[] { ui.LeftPanel, ui.RightPanel })
            if (panel.IsVisible) panels.Add((panel.Address, DevEdReader.Text(DevEdReader.At(panel.Address, 1))));
        var vendor = DevEdReader.At(ui.Address, 80);
        if (settings.Vendor && DevEdReader.Visible(vendor) && panels.All(p => p.Address != vendor))
        {
            foreach (var node in Nodes(vendor))
            {
                yield return 0;
                if (node.Address == 0 || PanelType(DevEdReader.Text(node.Address)) != Surface.Vendor) continue;
                panels.Add((vendor, "Buy or Sell")); break;
            }
        }
        Titles = panels.Select(p => p.Title).ToArray();
        VendorRoot = panels.FirstOrDefault(p => PanelType(p.Title) == Surface.Vendor).Address;
        if (!panels.Any(p => PanelType(p.Title) is { } surface && Enabled(surface)))
        {
            Markers.Clear(); cache.Clear(); decoded.Clear(); VisibleCount = VendorCount = 0; Examples = []; yield break;
        }
        var area = state.CurrentAreaInstance;
        var player = area.Player;
        if (!player.TryGetComponent<Player>(out var details) || !player.TryGetComponent<Life>(out var life) ||
            !player.TryGetComponent<Stats>(out var stats) || !DevEdReader.InventoryTable(area.ServerDataObject, out var table))
        { Clear(); yield break; }
        var bag = new HashSet<nint>();
        InventoryItemStruct[] bagSlots = [];
        InventoryArrayStruct bagRow = default;
        if (settings.Bag && panels.Any(p => PanelType(p.Title) == Surface.Bag))
        {
            var backpacks = table.Where(row => row.InventoryId == 1).Take(2).ToArray();
            if (backpacks.Length == 1 && DevEdReader.TryReadSlots(backpacks[0].InventoryPtr0, out var header, out var contents) &&
                header.TotalBoxes.X == 12 && header.TotalBoxes.Y == 5)
            {
                bagSlots = contents;
                bagRow = backpacks[0];
                foreach (var slot in contents) bag.Add(slot.Item);
            }
        }
        var skillMap = player.TryGetComponent<Actor>(out var actor) ? actor.ActiveSkills.ToArray() : [];
        RefreshSockets(table);
        SkillIds = skillMap.Select(p => SkillSockets.Canonical(p.Key, sockets)).Concat(sockets.Select(s => s.Effect))
            .Concat(thirdSlot.Length == 0 ? [] : new[] { thirdSlot }).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        KnownSkillCount = SkillIds.Count(id => Resolve(id) is { } s && (s.Tags.Contains("attack") || s.Tags.Contains("spell") || s.Tags.Contains("minion")));
        string selected = ActionBar.Select(SkillSockets.Canonical(settings.MainSkill, sockets), thirdSlot, SkillIds);
        Selected = selected;
        var totals = new Dictionary<GameStats, int>();
        lock (stats.StatsChangedByItems) foreach (var kv in stats.StatsChangedByItems) totals[kv.Key] = kv.Value;
        // Entity.TryGetStatValue gives the live action/buff snapshot precedence over the equipment snapshot.
        lock (stats.StatsChangedByBuffAndActions) foreach (var kv in stats.StatsChangedByBuffAndActions) totals[kv.Key] = kv.Value;
        int? Stat(GameStats k, int min, int max) => totals.TryGetValue(k, out int n) && n >= min && n <= max ? n : null;
        int?[] res = [Stat(GameStats.uncapped_fire_damage_resistance_percentage,-200,500),Stat(GameStats.uncapped_cold_damage_resistance_percentage,-200,500),
            Stat(GameStats.uncapped_lightning_damage_resistance_percentage,-200,500),Stat(GameStats.uncapped_chaos_damage_resistance_percentage,-200,500)];
        int?[] caps = [Stat(GameStats.maximum_fire_damage_resistance_percentage,1,90),Stat(GameStats.maximum_cold_damage_resistance_percentage,1,90),
            Stat(GameStats.maximum_lightning_damage_resistance_percentage,1,90),Stat(GameStats.maximum_chaos_damage_resistance_percentage,1,90)];
        yield return 0;
        var matches = sockets.Where(s => s.Effect == Selected || s.Effect == Selected + "Player").ToArray();
        var socket = matches.Length == 1 ? matches[0] : default;
        var selectedSkill = Resolve(Selected);
        bool attack = selectedSkill?.Tags.Contains("attack") == true;
        var offense = selectedSkill?.UsesMinionDamage == true ? GameStats.minion_damage_positive_percentage :
            attack ? GameStats.attack_damage_positive_percentage : GameStats.spell_damage_positive_percentage;
        var c = new Character(details.Level, life.Health.Unreserved + life.EnergyShield.Total, Stat(GameStats.strength, 1, 3000),
            Stat(GameStats.dexterity, 1, 3000), Stat(GameStats.intelligence, 1, 3000), res, caps,
            Stat(GameStats.movement_velocity_positive_permyriad, -9000, 30000) / 100d ??
                Stat(GameStats.base_movement_velocity_positive_percentage, -90, 300), selectedSkill,
            settings.ViaTotem || socket.Totem, stats.CurrentWeaponIndex, socket.Level, Stat(offense, -90, 3000),
            Stat(attack ? GameStats.attack_speed_positive_percentage : GameStats.base_cast_speed_positive_percentage, -90, 2000));
        Dictionary<Slot, Gear?> worn = [];
        HashSet<nint> equipped = [];
        foreach (var slot in Enum.GetValues<Slot>())
        {
            int id = (int)slot;
            if (stats.CurrentWeaponIndex == 1 && slot is Slot.Main or Slot.Off) id += 12;
            var rows = table.Where(t => t.InventoryId == id).ToArray();
            if (rows.Length == 1 && DevEdReader.TryReadSlots(rows[0].InventoryPtr0, out _, out var items))
            {
                if (items.Length == 0) worn[slot] = null;
                if (items.Length == 1 && Read(items[0].Item) is { } gear)
                {
                    if (gear.Slot == slot || slot == Slot.Ring2 && gear.Slot == Slot.Ring || slot == Slot.Off && gear.Slot == Slot.Main)
                    { worn[slot] = gear; equipped.Add(items[0].Item); }
                }
            }
            yield return 0;
        }
        Equipped = equipped.Count;
        if (PluginSmokeReport.IsEnabled) Baseline = worn.Select(k => $"{k.Key}:{k.Value?.Base.Class}").Append($"gem={c.GemLevel}, viaTotem={c.Totem}, set={c.WeaponSet}, pool={c.Pool}, attrs={c.Str}/{c.Dex}/{c.Int}, res={string.Join(',', res)}, caps={string.Join(',', caps)}").ToArray();
        var context = string.Join("|", new object?[]{c.Level,c.Pool,c.Str,c.Dex,c.Int,c.Movement,c.WeaponSet,Selected,c.Totem,c.GemLevel,c.TotalDamage,c.TotalSpeed,
            settings.LifeWeight,settings.ShieldWeight,settings.ArmourWeight,settings.EvasionWeight,settings.GemWeight,
            settings.DamageWeight, settings.SkillSpeedWeight, settings.ResistWeight,
            string.Join(',',res),string.Join(',',caps),string.Join('/',skillMap.Select(k=>k.Value.GrantedEffectsPerLevelDatRow)),
            string.Join(';',worn.Select(k=>$"{k.Key}={k.Value?.Signature}"))});
        HashSet<nint> seen = [], live = [];
        int vendorItems = 0, visible = 0;
        var examples = new List<string>();
        foreach (var panel in panels)
        {
            if (PanelType(panel.Title) is not { } surface || !Enabled(surface)) continue;
            if (surface == Surface.Bag)
            {
                var grid = DevEdReader.At(panel.Address, 5, 36);
                if (DevEdReader.Visible(grid) && DevEdReader.MatchesInventory(grid, bagRow) &&
                    PluginUiElementReflection.TryGetAbsoluteRect(grid, out var origin, out var gridSize))
                {
                    var cell = gridSize / new Vector2(12, 5);
                    if (cell.X > 15 && cell.Y > 15 && Math.Abs(cell.X - cell.Y) < 1)
                    {
                        foreach (var slot in bagSlots)
                        {
                            yield return 0;
                            if (!BagRect(origin, cell, slot.SlotStart.X, slot.SlotStart.Y, slot.SlotEnd.X, slot.SlotEnd.Y,
                                out var pos, out var size) || Read(slot.Item) is not { } bagItem) continue;
                            Add(slot.Item, slot.Item, pos, size, bagItem, surface);
                            visible++;
                        }
                        continue;
                    }
                }
            }
            bool clipped = PluginUiElementReflection.TryGetAbsoluteRect(panel.Address, out var corner, out var extent);
            var used = new HashSet<nint>();
            foreach (var node in Nodes(panel.Address))
            {
                yield return 0;
                if (node.Address == 0 || node.Data.UnscaledSize.X is < 12 or > 460 || node.Data.UnscaledSize.Y is < 12 or > 460) continue;
                if (!DevEdReader.TryRead<nint>(node.Address + DevEdReader.ItemOffset, out var ptr) ||
                    ptr == 0 || (surface == Surface.Bag && !bag.Contains(ptr)) || used.Contains(ptr) || equipped.Contains(ptr) || !PluginUiElementReflection.TryGetAbsoluteRect(node.Address, out var pos, out var size)) continue;
                var center = pos + size / 2;
                if (clipped && (center.X < corner.X || center.Y < corner.Y || center.X >= corner.X + extent.X || center.Y >= corner.Y + extent.Y)) continue;
                if (Read(ptr) is not { } item) continue;
                used.Add(ptr); visible++; if (surface == Surface.Vendor) vendorItems++;
                Add(node.Address, ptr, pos, size, item, surface);
                if (PluginSmokeReport.IsEnabled) examples.Add($"{item.Base.Class}: {Markers[node.Address].Change}; {string.Join(',', item.Rolls.Keys.Take(5))}");
            }
        }
        foreach (var key in Markers.Keys.Where(k => !seen.Contains(k)).ToArray()) Markers.Remove(key);
        foreach (var key in cache.Keys.Where(k => !live.Contains(k)).ToArray()) cache.Remove(key);
        foreach (var key in decoded.Where(k => k.Value.Expiry < Environment.TickCount64 - 2000).Select(k => k.Key).ToArray()) decoded.Remove(key);
        Cycles++; VendorCount = vendorItems; VisibleCount = visible;
        Examples = examples.ToArray();
        void Add(nint node, nint ptr, Vector2 pos, Vector2 size, Gear item, Surface surface)
        {
            if (!cache.TryGetValue(ptr, out var row) || row.Context != context || row.Item != item.Signature)
            { row = (item.Signature, context, GearModel.Compare(item, worn, c, settings)); cache[ptr] = row; Evaluations++; }
            seen.Add(node); live.Add(ptr); Markers[node] = new(node, ptr, pos, size, row.Result, surface);
        }
    }

    internal static bool BagRect(Vector2 origin, Vector2 cell, int x, int y, int endX, int endY, out Vector2 position, out Vector2 size)
    {
        position = origin + cell * new Vector2(x, y);
        size = cell * new Vector2(endX - x, endY - y);
        return x >= 0 && y >= 0 && endX > x && endY > y && endX <= 12 && endY <= 5;
    }

    private Gear? Read(nint ptr)
    {
        if (!DevEdReader.TryRead<ItemStruct>(ptr, out var header)) return null;
        long now = Environment.TickCount64;
        if (decoded.TryGetValue(ptr, out var old) && old.Expiry > now && old.Header.EntityDetailsPtr == header.EntityDetailsPtr &&
            old.Header.ComponentListPtr.First == header.ComponentListPtr.First && old.Header.VTablePtr == header.VTablePtr) return old.Item;
        var gear = Decode(ptr);
        if (decoded.Count < 4096 || decoded.ContainsKey(ptr)) decoded[ptr] = (header, now + 700, gear);
        return gear;
    }

    private Gear? Decode(nint ptr)
    {
        if (!PluginUiElementReflection.TryValidateItemAddress(ptr, out var path, out _) || !catalog.Bases.TryGetValue(path, out var basis)) return null;
        var item = DevEdReader.OpenItem(ptr);
        if (item.Path != path || !item.TryGetComponent<Mods>(out var mods) || !mods.IsParentValid(ptr) || !Enum.IsDefined(mods.Rarity)) return null;
        // PoE2 Mods identification field immediately before the rarity. Accept only the known true value.
        if (mods.Rarity != Rarity.Normal && (!DevEdReader.TryRead<byte>(mods.Address + 0x90, out var identified) || identified != 1)) return null;
        SortedDictionary<string, double> rolls = new(StringComparer.Ordinal);
        foreach (var mod in mods.ImplicitMods.Concat(mods.ExplicitMods).Concat(mods.EnchantMods).Concat(mods.HellscapeMods))
        {
            if (!catalog.Mods.TryGetValue(mod.name, out var ids)) { Add("?*" + mod.name, 1); continue; }
            for (int i = 0; i < ids.Length; i++)
            {
                double value = i == 0 ? mod.values.value0 : i == 1 ? mod.values.value1 : double.NaN;
                if (!double.IsFinite(value)) Add("?" + ids[i], 1); else Add(ids[i], value);
            }
        }
        Reads++;
        if (mods.ExplicitMods.Count > 0)
        {
            int level = mods.ExplicitMods.Max(m => catalog.AffixLevels.GetValueOrDefault(m.name));
            if (level > basis.Level) basis = basis with { Level = level };
        }
        return new(basis, rolls, (int)mods.Rarity, path + "/" + basis.Level + "/" + (int)mods.Rarity + "/" + string.Join(';', rolls.Select(x => x.Key + "=" + x.Value.ToString(CultureInfo.InvariantCulture))));
        void Add(string k, double n) => rolls[k] = rolls.GetValueOrDefault(k) + n;
    }
    private bool Enabled(Surface surface) => surface == Surface.Vendor ? settings.Vendor : settings.Bag;

    private static IEnumerable<(nint Address, UiElementBaseOffset Data)> Nodes(nint root)
    {
        var queue = new Queue<nint>(); var visited = new HashSet<nint>(); queue.Enqueue(root);
        while (queue.TryDequeue(out var address) && visited.Count < 8500)
        {
            if (!visited.Add(address) || !DevEdReader.TryNode(address, out var node) || !UiElementBaseFuncs.IsVisibleChecker(node.Flags))
            { yield return default; continue; }
            foreach (var child in DevEdReader.Children(address)) queue.Enqueue(child);
            yield return (address, node);
        }
    }
}
