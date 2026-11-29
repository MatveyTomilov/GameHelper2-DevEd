using GameHelper;
using GameHelper.Plugin;
using GameHelper.RemoteObjects.Components;
using GameHelper.RemoteObjects.States.InGameStateObjects;
using GameOffsets.Natives;
using GameOffsets.Objects.States.InGameState;
using static ExchangeTrader.ExchangeUi;
using StashTabDescriptor = GameHelper.Plugin.StashInventoryReader.StashTabDescriptor;

namespace ExchangeTrader;

internal sealed partial class GameUiAdapter
{
    private const int TabDescriptorsOffset = StashInventoryReader.TabDescriptorsOffset;
    private const int TabDescriptorSize = StashInventoryReader.TabDescriptorSize;
    private readonly HashSet<IntPtr> confirmedStashInventories = [];
    private readonly Dictionary<StashTab, IntPtr> protectedInventories = [];
    private readonly Dictionary<IntPtr, StockStack> stackCache = new();

    private static IntPtr StashController(IntPtr panel) => StashInventoryReader.StashController(panel);
    private static IntPtr StashList(IntPtr panel) => StashInventoryReader.StashList(panel);
    private static IntPtr StashViews(IntPtr panel) => StashInventoryReader.StashViews(panel);

    public async Task<IReadOnlyList<StashTab>> ReadStashTabs(CancellationToken token)
    {
        var panel = RequireStash();
        if (!Visible(StashList(panel)))
        {
            Click(At(StashController(panel), 2), token);
            await Until(() => Visible(StashList(RequireStash())) ? new object() : null, "Список вкладок сундука не открылся.", token);
        }
        return await Until(() => TryReadTabList(panel), "Не подтверждены дескрипторы вкладок сундука.", token);
    }

    internal static StashTab[]? TryReadTabList(IntPtr panel) =>
        StashInventoryReader.ReadTabs(panel)?.Select(tab =>
            new StashTab(tab.Index, tab.Name, StashTabIdentity.Create(tab.Name, tab.Color), tab.Color)).ToArray();

    internal static IReadOnlyList<TradeProduct> ReadVisibleStashProducts(IntPtr panel)
    {
        if (Children(StashViews(panel)).Where(Visible).ToArray() is not [var view]) return [];
        return ReadVisibleSlots(view).Items.Keys.Select(address => new Item(address))
            .Where(item => item.IsValid && !string.IsNullOrEmpty(item.Path))
            .Select(item => (Item: item, Name: item.TryGetComponent<Base>(out var itemBase) ? itemBase.BaseItemName : string.Empty))
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Name))
            .Select(entry => new TradeProduct(entry.Item.Path, entry.Name)).Distinct().ToArray();
    }

    public async Task<TabStock> ReadTab(StashTab tab, CancellationToken token)
    {
        ValidateSession(token);
        var panel = RequireStash();
        int index = checked((int)tab.Key - 1);
        var row = At(StashList(panel), index);
        var view = At(StashViews(panel), index);
        var reader = Core.Process.Handle;
        if (!Visible(row) || view == IntPtr.Zero || Text(At(row, 0, 1)) != tab.Name ||
            !reader.TryReadMemory<StdVector>(StashController(panel) + TabDescriptorsOffset, out var descriptors) ||
            descriptors.First == IntPtr.Zero || descriptors.Last.ToInt64() - descriptors.First.ToInt64() < (index + 1L) * TabDescriptorSize ||
            !reader.TryReadMemory<StashTabDescriptor>(descriptors.First + index * TabDescriptorSize, out var descriptor) ||
            descriptor.View != view || descriptor.Color != tab.Color || reader.ReadStdWString(descriptor.Name) != tab.Name)
            throw new TradeBlockedException($"Вкладка {tab.Name} изменилась до открытия.");
        if (!Visible(view)) Click(At(row, 0, 1), token);
        await Until(() => RequireStash() == panel && Visible(view) && Children(view).Length > 0 &&
            Children(At(view, 0)).Length > 0 ? new object() : null, $"Вкладка {tab.Name} не загрузилась.", token);
        var grid = At(view, 0, 0);
        if (StashInventoryReader.IsNormalGrid(grid))
        {
            var loaded = await Until(() =>
            {
                if (RequireStash() != panel || !Visible(view)) throw new TradeBlockedException("Открытая вкладка изменилась.");
                return ReadStashGrid(grid);
            }, $"ServerData не подтвердил загрузку вкладки «{tab.Name}».", token);
            if (excludedTabs.Contains(tab.Id)) protectedInventories[tab] = loaded.Inventory;
            return new(tab, loaded.Stacks, true);
        }
        var result = new Dictionary<long, StockStack>();
        await CaptureView(view, tab.Name, result, token);
        return new(tab, result.Values.ToArray(), false);
    }

    private GridStock? ReadStashGrid(IntPtr grid)
    {
        if (!StashInventoryReader.ReadGrid(grid, InventoryTable(), out var inventory, out var slots)) return null;
        confirmedStashInventories.Add(inventory);
        return new(inventory, ReadStacks(slots.Select(slot => slot.Item)));
    }

    private void ValidateProtectedStock(TradeProduct product)
    {
        if (excludedTabs.Count == 0) return;
        if (!excludedTabs.SetEquals(protectedInventories.Keys.Select(tab => tab.Id)))
            throw new TradeBlockedException("Защищённые вкладки не подтверждены в этой сессии.");
        var live = InventoryTable().Select(row => row.InventoryPtr0).ToHashSet();
        foreach (var entry in protectedInventories)
        {
            if (!live.Contains(entry.Value) || !Inventory.TryReadSlots(entry.Value, out _, out var inventory))
                throw new TradeBlockedException($"Потеряна связь с исключённой вкладкой «{entry.Key.Name}».");
            foreach (var slot in inventory)
            {
                if (!PluginUiElementReflection.TryValidateItemAddress(slot.Item, out string metadata, out _))
                    throw new TradeBlockedException($"Нельзя проверить предмет в исключённой вкладке «{entry.Key.Name}».");
                if (metadata == product.Id)
                    throw new MarketUnavailableException($"Товар есть в исключённой вкладке «{entry.Key.Name}». Источник списания выбрать нельзя.");
            }
        }
    }

    private async Task CaptureView(IntPtr view, string name, Dictionary<long, StockStack> result, CancellationToken token)
    {
        SlotWitness? last = null;
        int repeats = 0;
        var stable = await Until(() =>
        {
            RequireStash();
            if (!Visible(view)) throw new TradeBlockedException("Выбранная вкладка сундука изменилась.");
            var witness = ReadVisibleSlots(view);
            if (witness.Tiles == 0) return null;
            if (last == null || witness.Tiles != last.Tiles || !witness.Items.Keys.ToHashSet().SetEquals(last.Items.Keys))
            {
                last = witness;
                repeats = 0;
                return null;
            }
            // Empty slots need a longer stable window than an occupied, identified inventory.
            return ++repeats >= (witness.Items.Count > 0 ? 2 : 12) ? witness : null;
        }, $"Не удалось подтвердить загрузку ячеек вкладки «{name}».", token, 4300);

        foreach (var stack in ReadBoundInventory(stable)) result.TryAdd(stack.Identity, stack);
    }

    private IReadOnlyList<StockStack> ReadBoundInventory(SlotWitness witness)
    {
        if (witness.Items.Count == 0) return [];
        var table = InventoryTable();
        var candidates = table.Where(entry => entry.InventoryPtr0 != IntPtr.Zero).Select(entry => entry.InventoryPtr0).Distinct();
        InventoryItemStruct[]? match = null;
        IntPtr inventory = IntPtr.Zero;
        foreach (var address in candidates)
        {
            if (!Inventory.TryReadSlots(address, out _, out var slots) || slots.Length < witness.Items.Count) continue;
            if (!witness.Items.Keys.All(key => slots.Any(slot => slot.Item == key))) continue;
            if (match != null && !match.Select(slot => slot.Item).ToHashSet().SetEquals(slots.Select(slot => slot.Item)))
                throw new TradeBlockedException("Видимые ячейки указывают на несколько разных серверных контейнеров.");
            match = slots;
            inventory = address;
        }
        if (match == null) return ReadStacks(witness.Items.Keys);
        confirmedStashInventories.Add(inventory);
        return ReadStacks(match.Select(slot => slot.Item));
    }

    public Task<IReadOnlyList<StockStack>> ReadBackpack(CancellationToken token)
        => Task.FromResult<IReadOnlyList<StockStack>>(ReadStacks(ReadBackpackSlots(token, out _).Select(slot => slot.Item), false));

    public bool HasBackpackSpace(CancellationToken token)
    {
        ReadBackpackSlots(token, out int freeCells);
        return freeCells > 0;
    }

    private InventoryItemStruct[] ReadBackpackSlots(CancellationToken token, out int freeCells)
    {
        ValidateSession(token);
        var inventory = InventoryTable().Where(entry => entry.InventoryId == 1).ToArray();
        if (inventory.Length != 1 || !Inventory.TryReadSlots(inventory[0].InventoryPtr0, out var header, out var slots, out freeCells) ||
            header.TotalBoxes.X != 12 || header.TotalBoxes.Y != 5)
            throw new TradeBlockedException("Указатель или сетка рюкзака не подтверждены.");
        return slots;
    }

    private IReadOnlyList<StockStack> ReadStacks(IEnumerable<IntPtr> pointers, bool useCache = true)
    {
        var stacks = new List<StockStack>();
        foreach (var address in pointers.Distinct())
        {
            if (useCache && stackCache.TryGetValue(address, out var previous))
            {
                stacks.Add(previous);
                continue;
            }
            var item = new Item(address);
            if (!item.IsValid || string.IsNullOrEmpty(item.Path))
                throw new TradeBlockedException("Игровой предмет изменился во время чтения контейнера.");
            if (!item.TryGetComponent<Base>(out var itemBase) || string.IsNullOrWhiteSpace(itemBase.BaseItemName)) continue;
            long quantity = item.TryGetComponent<Stack>(out var stack) ? stack.Count : 1;
            if (quantity <= 0) throw new TradeBlockedException("Размер стека не подтверждён.");
            var info = new StockStack(address.ToInt64(), item.Path, itemBase.BaseItemName, quantity);
            stacks.Add(info);
            if (useCache) stackCache.TryAdd(address, info);
        }
        return stacks;
    }

    private static SlotWitness ReadVisibleSlots(IntPtr view)
    {
        var items = StashInventoryReader.VisibleItemElements(view, out int tiles) ??
            throw new TradeBlockedException("Дерево игровой панели изменилось или превысило лимит чтения.");
        return new(tiles, items);
    }

    public async Task<DepositResult> Deposit(IReadOnlyDictionary<string, long> proceeds, CancellationToken token)
    {
        RequireStash();
        var after = await ReadBackpack(token);
        int transferred = 0;
        var pending = new List<string>();
        foreach (var entry in proceeds)
        {
            long remaining = entry.Value;
            var stacks = after.Where(item => item.Metadata == entry.Key).OrderByDescending(item => item.Quantity).ToArray();
            long inBackpack = stacks.Sum(item => item.Quantity);
            if (entry.Key == Settlements.ExaltedMetadata)
            {
                if (stacks.Length > 0 && inBackpack >= remaining && await MoveToStash(stacks[0], inBackpack, token, bulk: true))
                    transferred += stacks.Length;
                else
                    pending.Add("Не подтверждён групповой перенос Exalted Orb из рюкзака в сундук.");
                continue;
            }
            if (stacks.Length > 1 && entry.Key.StartsWith("Metadata/Items/Currency/", StringComparison.Ordinal) &&
                inBackpack == remaining &&
                await MoveToStash(stacks[0], remaining, token, bulk: true))
            {
                transferred += stacks.Length;
                continue;
            }
            foreach (var item in stacks)
            {
                if (remaining <= 0) break;
                if (item.Quantity > remaining) continue;
                if (!await MoveToStash(item, item.Quantity, token)) continue;
                transferred++;
                remaining -= item.Quantity;
            }
            if (remaining > 0)
            {
                var current = await ReadBackpack(token);
                var source = current.Where(item => item.Metadata == entry.Key && item.Quantity > remaining)
                    .MinBy(item => item.Quantity);
                if (source != null && await SplitBackpackStack(source, remaining, token) is { } split &&
                    await MoveToStash(split, split.Quantity, token))
                {
                    transferred++;
                    remaining = 0;
                }
            }
            if (remaining > 0) pending.Add($"{entry.Key} — {remaining} единиц выручки остались в рюкзаке.");
        }
        return new(transferred, pending);
    }

    private async Task<bool> MoveToStash(StockStack item, long quantityToMove, CancellationToken token, bool bulk = false)
    {
        var stash = RequireStash();
        var current = await ReadBackpack(token);
        if (!current.Contains(item)) return false;
        long beforeQuantity = current.Where(stack => stack.Metadata == item.Metadata).Sum(stack => stack.Quantity);
        if (bulk && (beforeQuantity != quantityToMove || current.Any(stack => stack.Name == item.Name && stack.Metadata != item.Metadata)))
            return false;
        var slot = BackpackSlot(item);
        long? stashBefore = ConfirmedStashCount(item.Metadata);
        if (slot == IntPtr.Zero || stashBefore == null) return false;
        if (RequireStash() != stash || ReadCursorStack() != null) throw new TradeBlockedException("Окно сундука или курсор изменились.");
        Click(slot, token, GameInput.Control, rightClick: bulk);
        for (int attempt = 0; attempt < 24; attempt++)
        {
            await Task.Delay(75, token);
            if (RequireStash() != stash) throw new TradeBlockedException("Сундук закрылся при проверке переноса.");
            var updated = await ReadBackpack(token);
            long quantity = updated.Where(stack => stack.Metadata == item.Metadata).Sum(stack => stack.Quantity);
            if (beforeQuantity - quantity == quantityToMove && ConfirmedStashCount(item.Metadata) == stashBefore + quantityToMove)
                return true;
        }
        throw new TradeBlockedException($"Перенос {item.Name} не подтвердился одновременно в рюкзаке и сундуке.");
    }

    private static IntPtr BackpackSlot(StockStack item)
    {
        var right = Core.States.InGameStateObject.GameUi.RightPanel;
        return right.IsVisible ? ReadVisibleSlots(At(right.Address, 5, 36)).Items.GetValueOrDefault(new IntPtr(item.Identity)) : IntPtr.Zero;
    }

    private long? ConfirmedStashCount(string metadata)
    {
        if (confirmedStashInventories.Count == 0) return null;
        var addresses = InventoryTable().Select(entry => entry.InventoryPtr0).ToHashSet();
        var items = new HashSet<IntPtr>();
        foreach (var inventory in confirmedStashInventories)
        {
            if (!addresses.Contains(inventory) || !Inventory.TryReadSlots(inventory, out _, out var slots)) return null;
            foreach (var slot in slots) items.Add(slot.Item);
        }
        return ReadStacks(items, false).Where(item => item.Metadata == metadata).Sum(item => item.Quantity);
    }

    private sealed record SlotWitness(int Tiles, Dictionary<IntPtr, IntPtr> Items);
    private sealed record GridStock(IntPtr Inventory, IReadOnlyList<StockStack> Stacks);
}
