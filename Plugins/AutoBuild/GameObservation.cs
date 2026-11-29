using GameHelper;
using GameHelper.Plugin;
using GameHelper.RemoteEnums;
using GameHelper.RemoteObjects.Components;
using GameHelper.RemoteObjects.States.InGameStateObjects;
using GameOffsets.Objects.Components;
using GameOffsets.Objects.States.InGameState;
using System.Runtime.InteropServices;

namespace AutoBuild;

internal sealed record StashStatus(string Name, StockConfidence Confidence, int Gems, DateTimeOffset ObservedAt,
    bool WasComplete);
internal sealed record PassivePoints(int General, int WeaponSetOne, int WeaponSetTwo, int Ascendancy);
internal sealed record GameObservation(CharacterStats Character, GemStock[] Stock, string[] Tabs, StashStatus[] Stash,
    bool InventoryConfirmed, bool EquipmentRead, bool TabListRead, bool PassiveTreeOpen, int IdentifiedTreeNodes,
    bool GemcuttingOpen, bool SupportCuttingOpen, PassivePoints? Points)
{
    internal bool StockComplete => InventoryConfirmed && EquipmentRead && TabListRead && Stash.Length > 0 &&
        Stash.All(tab => tab.Confidence == StockConfidence.Confirmed) &&
        Stock.All(item => item.Grade != null && (item.Location != GemLocation.Equipped || item.Kind != GemKind.Support || item.InstalledFor != null));
}

internal sealed class GameObserver
{
    // Steam 0.5.5h. The four physical gems in this inventory matched the
    // item pointers in the Skills UI. The inherited SkillSlots1 ID 63 is empty.
    private const int SkillGemInventory = 47;
    private sealed record TabCache(IntPtr View, IntPtr Inventory, GemStashSnapshot Snapshot);
    private readonly Dictionary<(int Index, string Name, uint Color), TabCache> stash = [];
    private (uint Pid, string Name) session;
    private bool tabsConfirmed;
    private IntPtr stashArea;

    internal void Reset()
    {
        session = default;
        stash.Clear();
        tabsConfirmed = false;
        stashArea = IntPtr.Zero;
    }

    internal GameObservation? Read(GemCatalog catalog, bool scan, HashSet<string> excluded)
    {
        var state = Core.States.InGameStateObject;
        if (Core.States.GameCurrentState is GameStateTypes.LoginState or GameStateTypes.SelectCharacterState)
        {
            Reset();
            return null;
        }
        var area = state.CurrentAreaInstance;
        var identity = (Core.Process.Pid, area.Address, area.Player.Address);
        if (identity.Item1 == 0 || identity.Item2 == IntPtr.Zero || identity.Item3 == IntPtr.Zero ||
            Core.States.GameCurrentState != GameStateTypes.InGameState ||
            !area.Player.TryGetComponent<Player>(out var player) || player.Level is < 1 or > 100)
            return null;
        var characterSession = (identity.Item1, player.Name);
        if (string.IsNullOrWhiteSpace(characterSession.Name)) return null;
        if (characterSession != session)
        {
            Reset();
            session = characterSession;
        }
        if (stashArea != area.Address)
        {
            stashArea = area.Address;
            foreach (var key in stash.Keys.ToArray())
                stash[key] = stash[key] with { View = IntPtr.Zero, Inventory = IntPtr.Zero };
        }

        var ui = state.GameUi;
        var points = ReadPassivePoints(ui.Address);
        List<GemStock> stock = [];
        bool tableRead = area.ServerDataObject.TryReadInventoryTable(out var inventories);
        bool backpack = tableRead && ReadNamedInventory(inventories, InventoryName.MainInventory1, catalog,
            stock, GemLocation.Inventory, "Inventory");
        bool equipment = tableRead && ReadEquipped(inventories, catalog, stock);
        var playerStock = stock.ToArray();
        var panel = StashInventoryReader.Panel();
        var observedAt = DateTimeOffset.UtcNow;
        if (scan && StashInventoryReader.ReadTabs(panel) is { } visibleTabs)
        {
            tabsConfirmed = true;
            CaptureVisibleTab(visibleTabs, inventories, excluded, catalog, playerStock, observedAt);
        }

        List<StashStatus> statuses = [];
        foreach (var entry in stash.ToArray())
        {
            var (key, cached) = entry;
            if (excluded.Contains(key.Name)) continue;
            var snapshot = cached.Snapshot;
            StockConfidence confidence;
            if (snapshot.ObservedAt == observedAt)
                confidence = snapshot.WasComplete ? StockConfidence.Confirmed : StockConfidence.Partial;
            else if (scan && cached.Inventory != IntPtr.Zero && tableRead &&
                ReadGemInventory(cached.Inventory, inventories, key.Name, catalog, out var refreshed))
            {
                confidence = StockConfidence.Confirmed;
                snapshot = new(refreshed, observedAt, complete: true, playerStock);
                stash[key] = cached with { Snapshot = snapshot };
            }
            else
                confidence = snapshot.ClosedConfidence(playerStock, backpack && equipment);
            statuses.Add(new(key.Name, confidence, snapshot.Items.Length, snapshot.ObservedAt, snapshot.WasComplete));
            stock.AddRange(snapshot.Items.Select(item => item with { Confidence = confidence }));
        }

        if (statuses.Count != 0 && tableRead)
        {
            List<GemStock> current = [];
            bool latestBackpack = ReadNamedInventory(inventories, InventoryName.MainInventory1, catalog, current,
                GemLocation.Inventory, "Inventory");
            bool latestEquipment = ReadEquipped(inventories, catalog, current);
            if (!latestBackpack || !latestEquipment || !current.SequenceEqual(playerStock))
            {
                // A withdrawal can recreate an entity or alter a stack while
                // the two inventories are read. Drop this mixed observation.
                for (int index = 0; index < statuses.Count; index++)
                    statuses[index] = statuses[index] with { Confidence = StockConfidence.Stale };
                backpack = latestBackpack;
                equipment = latestEquipment;
                stock = current;
            }
        }

        if (identity != (Core.Process.Pid, area.Address, area.Player.Address)) return null;
        var attributes = CharacterAttributes.Read(player.Level, ui.LeftPanel.Address, ui.RightPanel.Address);
        return new(attributes, stock.ToArray(), stash.Keys.Select(t => t.Name).Distinct().ToArray(),
            statuses.ToArray(), backpack, equipment, tabsConfirmed, points != null || ui.IsPassiveSkillTreeOpen,
            ui.IsPassiveSkillTreeOpen ? ui.SkillTreeNodesUiElements.Count : 0,
            ui.GemcuttingPanel.IsVisible, ui.SupportGemcuttingPanel.IsVisible, points);
    }

    private static PassivePoints? ReadPassivePoints(IntPtr ui)
    {
        // On this Steam image the signed/visible panel is the 23rd child.
        // Validate the panel and every label before accepting a point count.
        var panel = StashInventoryReader.At(ui, 23);
        if (!StashInventoryReader.Visible(panel) || StashInventoryReader.Text(StashInventoryReader.At(panel, 4, 0)) != "Passive Skills")
            return null;
        var controls = StashInventoryReader.At(panel, 5);
        if (StashInventoryReader.Text(StashInventoryReader.At(controls, 0, 1)) != "Skill Points:" ||
            StashInventoryReader.Text(StashInventoryReader.At(controls, 1, 1)) != "Weapon Set:" ||
            StashInventoryReader.Text(StashInventoryReader.At(controls, 2, 1)) != "Weapon Set:" ||
            StashInventoryReader.Text(StashInventoryReader.At(controls, 4, 0)) is not ("Ascendancy Points:" or "[AscendancyPoints|Ascendancy Points]:"))
            return null;
        return Number(0, 2) is int general && Number(1, 2, 0) is int first && Number(2, 2, 0) is int second &&
            Number(4, 1) is int ascendancy ? new(general, first, second, ascendancy) : null;

        int? Number(params int[] indices)
        {
            string text = StashInventoryReader.Text(StashInventoryReader.At(controls, indices));
            return int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture,
                out int value) ? value : null;
        }
    }

    private void CaptureVisibleTab(StashInventoryReader.Tab[] visibleTabs, InventoryArrayStruct[] inventories,
        HashSet<string> excluded, GemCatalog catalog, GemStock[] playerStock, DateTimeOffset observedAt)
    {
        if (visibleTabs.Where(tab => StashInventoryReader.Visible(tab.View)).ToArray() is not [var visible] ||
            excluded.Contains(visible.Name)) return;
        var key = (visible.Index, visible.Name, visible.Color);
        if (!GemView(visible.View)) return;
        var items = StashInventoryReader.VisibleItemElements(visible.View, out _);
        if (items == null) return;
        var observedGems = items.Keys.Where(address =>
            PluginUiElementReflection.TryValidateItemAddress(address, out string path, out _) &&
            (catalog.Gems.ContainsKey(path) || catalog.Blanks.ContainsKey(path))).ToArray();
        var visibleWitnesses = observedGems.Select(PhysicalId).ToHashSet(StringComparer.Ordinal);
        var candidates = inventories.Where(row => row.InventoryId >= 128 && row.InventoryPtr0 != IntPtr.Zero &&
            row.InventoryPtr1 == row.InventoryPtr0 - 0x10).Select(row => row.InventoryPtr0).Distinct();
        IntPtr matched = IntPtr.Zero;
        GemStock[]? complete = null;
        stash.TryGetValue(key, out var prior);
        foreach (var candidate in candidates)
        {
            // The full server container has to account for every visible item.
            // A visible subset, even if it happens to be empty, is insufficient.
            bool sameBinding = prior?.View == visible.View && prior.Inventory == candidate;
            if (visibleWitnesses.Count == 0 && !sameBinding ||
                !ReadGemInventory(candidate, inventories, visible.Name, catalog, out var loaded) ||
                !visibleWitnesses.IsSubsetOf(loaded.Select(item => item.Identity))) continue;
            if (matched != IntPtr.Zero)
            {
                matched = IntPtr.Zero;
                complete = null;
                break;
            }
            matched = candidate;
            complete = loaded;
        }
        ReadItems(observedGems, catalog, GemLocation.Stash, visible.Name, StockConfidence.Partial, out var entries);
        stash[key] = new(visible.View, matched, new(complete ?? entries, observedAt, complete != null, playerStock));
    }

    private static bool GemView(IntPtr view)
    {
        if (StashInventoryReader.IsNormalGrid(StashInventoryReader.At(view, 0, 0))) return false;
        var seen = new HashSet<IntPtr>();
        var queue = new Queue<(IntPtr Address, int Depth)>();
        queue.Enqueue((view, 0));
        bool gemLevel = false, quality = false, baseLevel = false;
        while (queue.TryDequeue(out var entry))
        {
            if (!seen.Add(entry.Address) || seen.Count > 1024) continue;
            string label = StashInventoryReader.Text(entry.Address);
            gemLevel |= label is "Gem Level" or "Current Gem Level";
            quality |= label == "Quality";
            baseLevel |= label is "Base Level" or "Required Level" or "Required Character Level";
            if (entry.Depth >= 7) continue;
            foreach (var child in StashInventoryReader.Children(entry.Address)) queue.Enqueue((child, entry.Depth + 1));
        }
        return gemLevel && quality && baseLevel;
    }

    private static bool ReadGemInventory(IntPtr inventory, InventoryArrayStruct[] table, string name, GemCatalog catalog,
        out GemStock[] items)
    {
        items = [];
        return table.Count(row => row.InventoryId >= 128 && row.InventoryPtr0 == inventory &&
                row.InventoryPtr1 == inventory - 0x10) == 1 &&
            Core.Process.Handle.TryReadMemory<InventoryStruct>(inventory, out var candidate) &&
            candidate.ServerRequestCounter > 0 && (long)candidate.TotalBoxes.X * candidate.TotalBoxes.Y == 500 &&
            Inventory.TryReadSlots(inventory, out var header, out var slots) && header.ServerRequestCounter > 0 &&
            (long)header.TotalBoxes.X * header.TotalBoxes.Y == 500 &&
            ReadItems(slots.Select(slot => slot.Item), catalog, GemLocation.Stash, name, StockConfidence.Confirmed, out items) &&
            items.Length == slots.Select(slot => slot.Item).Distinct().Count();
    }

    internal static string PhysicalId(IntPtr address) => $"{address.ToInt64():X}";

    private static bool ReadEquipped(InventoryArrayStruct[] inventories, GemCatalog catalog, List<GemStock> stock)
    {
        if (inventories.Where(row => row.InventoryId == SkillGemInventory).ToArray() is not [var row] ||
            !Inventory.TryReadSlots(row.InventoryPtr0, out var header, out var slots) ||
            header.TotalBoxes.X != 15 || header.TotalBoxes.Y != 1) return false;

        var installed = new List<GemStock>();
        var visited = new HashSet<IntPtr>();
        var copies = new Dictionary<string, int>(StringComparer.Ordinal);
        bool complete = true;
        foreach (var slot in slots.OrderBy(i => i.SlotStart.X))
            complete &= Visit(slot.Item, null, depth: 0);

        stock.AddRange(complete ? installed : installed.Select(i => i with { Confidence = StockConfidence.Partial }));
        return complete;

        bool Visit(IntPtr address, string? parent, int depth)
        {
            if (depth > 3 || !visited.Add(address) ||
                !PluginUiElementReflection.TryValidateItemAddress(address, out var path, out _) ||
                !catalog.Gems.TryGetValue(path, out var gem)) return false;
            var item = new Item(address);
            int? grade = ReadGrade(item, gem);
            installed.Add(new(PhysicalId(address), gem.Kind, gem.Id, gem.Name, grade, 1,
                GemLocation.Equipped, "Equipped", StockConfidence.Confirmed, parent));
            if (gem.Kind == GemKind.Support) return parent != null;

            var socketsPointer = ComponentAddress(item, "Sockets");
            if (socketsPointer == IntPtr.Zero || !Core.Process.Handle.TryReadMemory<GemSockets>(socketsPointer, out var sockets) ||
                sockets.Header.EntityPtr != address) return false;
            int copy = copies.GetValueOrDefault(gem.Id) + 1;
            copies[gem.Id] = copy;
            string owner = $"{gem.Id}/{copy}";
            bool valid = grade.HasValue;
            foreach (var child in sockets.Items())
                if (child != IntPtr.Zero) valid &= Visit(child, owner, depth + 1);
            return valid;
        }
    }

    private static bool ReadNamedInventory(InventoryArrayStruct[] inventories, InventoryName name, GemCatalog catalog,
        List<GemStock> stock, GemLocation location, string container)
    {
        if (inventories.Where(row => row.InventoryId == (int)name).ToArray() is not [var row] ||
            !Inventory.TryReadSlots(row.InventoryPtr0, out var header, out var slots) ||
            (name == InventoryName.MainInventory1 && (header.TotalBoxes.X != 12 || header.TotalBoxes.Y != 5)))
            return false;
        bool complete = ReadItems(slots.Select(s => s.Item), catalog, location, container, StockConfidence.Confirmed, out var gems);
        stock.AddRange(complete ? gems : gems.Select(item => item with { Confidence = StockConfidence.Partial }));
        return complete;
    }

    private static bool ReadItems(IEnumerable<IntPtr> addresses, GemCatalog catalog, GemLocation location,
        string container, StockConfidence confidence, out GemStock[] stock)
    {
        bool complete = true;
        List<GemStock> result = [];
        foreach (var address in addresses.Distinct())
        {
            if (!PluginUiElementReflection.TryValidateItemAddress(address, out var path, out _))
            {
                complete = false;
                continue;
            }
            var definition = catalog.Gems.GetValueOrDefault(path);
            if (definition == null && !catalog.Blanks.ContainsKey(path)) continue;
            int quantity = 1;
            if (definition == null && catalog.Blanks[path].Grade != null)
            {
                var item = new Item(address);
                if (item.TryGetComponent<Stack>(out var stack)) quantity = stack.Count;
                else if (!path.Contains("UncutQuest", StringComparison.Ordinal))
                {
                    complete = false;
                    continue;
                }
            }
            if (quantity <= 0)
            {
                complete = false;
                continue;
            }
            string key = PhysicalId(address);
            if (definition != null)
            {
                int? grade = definition.Kind == GemKind.Support
                    ? definition.CanEngrave ? definition.Minimum : null
                    : ReadGrade(new Item(address), definition);
                result.Add(new(key, definition.Kind, definition.Id, definition.Name, grade, quantity, location, container, confidence));
            }
            else
            {
                var blank = catalog.Blanks[path];
                result.Add(new(key, blank.Kind, null, blank.Name, blank.Grade, quantity, location, container, confidence));
            }
        }
        stock = result.ToArray();
        return complete;
    }

    private static IntPtr ComponentAddress(Item item, string name) =>
        item.GetComponentAddressPairs().FirstOrDefault(entry => entry.Key == name).Value;

    private static int? ReadGrade(Item item, GemDefinition gem)
    {
        if (gem.Kind == GemKind.Support) return gem.CanEngrave ? gem.Minimum : null;
        var address = ComponentAddress(item, "SkillGem");
        if (address == IntPtr.Zero || !Core.Process.Handle.TryReadMemory<GemLevel>(address, out var level) ||
            level.Header.EntityPtr != item.Address || level.Level is < 1 or > 30) return null;
        return level.Level;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct GemLevel
    {
        [FieldOffset(0x00)] internal ComponentHeader Header;
        [FieldOffset(0x24)] internal int Level;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct GemSockets
    {
        [FieldOffset(0x00)] internal ComponentHeader Header;
        [FieldOffset(0x30)] private IntPtr first;
        [FieldOffset(0x38)] private IntPtr second;
        [FieldOffset(0x40)] private IntPtr third;
        [FieldOffset(0x48)] private IntPtr fourth;
        [FieldOffset(0x50)] private IntPtr fifth;
        [FieldOffset(0x58)] private IntPtr sixth;

        internal readonly IntPtr[] Items() => [first, second, third, fourth, fifth, sixth];
    }
}
