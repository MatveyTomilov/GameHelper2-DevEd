using System.Reflection;
using System.Runtime.CompilerServices;
using GameHelper;
using GameHelper.RemoteObjects.States.InGameStateObjects;
using GameOffsets.Objects.States.InGameState;
using GameOffsets.Objects.UiElement;

namespace CampaignGearAdvisor;

// DevEd's bundled plugins share these validated readers. Binding their managed methods once
// lets the separately distributed plugin use the installed host without replacing its DLL.
internal static class DevEdReader
{
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private static readonly Assembly Host = typeof(Core).Assembly;
    private static readonly Type Grid = Host.GetType("GameHelper.Plugin.StashInventoryReader", true)!;
    internal static readonly int ItemOffset = (int)Grid.GetField("ItemOffset", Static)!.GetRawConstantValue()!;
    private static readonly Type GridLink = Grid.GetNestedType("StashGridInventory", BindingFlags.NonPublic)!;
    private static readonly int LinkedInventory = (int)System.Runtime.InteropServices.Marshal.OffsetOf(GridLink, "Inventory");
    private static readonly int LinkedOwner = (int)System.Runtime.InteropServices.Marshal.OffsetOf(GridLink, "Owner");
    internal static bool MatchesInventory(nint grid, InventoryArrayStruct row) => grid != 0 && row.InventoryPtr0 != 0 &&
        TryRead<nint>(grid + LinkedInventory, out var inv) && inv == row.InventoryPtr0 &&
        TryRead<nint>(grid + LinkedOwner, out var owner) && owner == row.InventoryPtr1;
    internal delegate bool NodeReader(nint ptr, out UiElementBaseOffset node);
    internal delegate bool SlotReader(nint ptr, out InventoryStruct header, out InventoryItemStruct[] slots);
    internal delegate bool TableReader(ServerData server, out InventoryArrayStruct[] rows);
    internal static readonly NodeReader TryNode = FromGrid<NodeReader>("TryNode");
    internal static readonly Func<nint, nint[]> Children = FromGrid<Func<nint, nint[]>>("Children");
    internal static readonly Func<nint, bool> Visible = FromGrid<Func<nint, bool>>("Visible");
    internal static readonly Func<nint, string> Text = FromGrid<Func<nint, string>>("Text");
    internal delegate nint PathReader(nint ptr, params int[] indices);
    internal static readonly PathReader At = FromGrid<PathReader>("At");
    internal static readonly SlotReader TryReadSlots = typeof(Inventory).GetMethods(Static)
        .Single(m => m.Name == "TryReadSlots" && m.GetParameters().Length == 3).CreateDelegate<SlotReader>();
    internal static readonly TableReader InventoryTable = typeof(ServerData).GetMethod("TryReadInventoryTable", Instance)!.CreateDelegate<TableReader>();
    private static T FromGrid<T>(string name) where T : Delegate => Grid.GetMethod(name, Static)!.CreateDelegate<T>();

    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    internal static extern Item OpenItem(nint address);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "GetComponentAddressPairs")]
    internal static extern IEnumerable<KeyValuePair<string, nint>> Components(Entity entity);

    private static readonly PropertyInfo Handle = typeof(GameProcess).GetProperty("Handle", Instance)!;
    internal static object? Reader => Handle.GetValue(Core.Process);
    internal delegate bool ReadValue<T>(nint ptr, out T value) where T : unmanaged;
    private static class Typed<T> where T : unmanaged
    {
        internal static readonly MethodInfo Method = Handle.PropertyType.GetMethod("TryReadMemory", Instance)!.MakeGenericMethod(typeof(T));
        internal static object? Owner;
        internal static ReadValue<T>? Read;
    }
    internal static bool TryRead<T>(nint ptr, out T value) where T : unmanaged
    {
        value = default;
        var handle = Reader;
        if (handle == null) return false;
        if (Typed<T>.Owner != handle)
        {
            Typed<T>.Read = Typed<T>.Method.CreateDelegate<ReadValue<T>>(handle);
            Typed<T>.Owner = handle;
        }
        return Typed<T>.Read!(ptr, out value);
    }
    private static readonly Type Json = Host.GetType("GameHelper.Utils.JsonHelper", true)!;
    internal static readonly Func<FileInfo, AdvisorSettings> LoadSettings = Json.GetMethod("CreateOrLoadJsonFile", Static)!
        .MakeGenericMethod(typeof(AdvisorSettings)).CreateDelegate<Func<FileInfo, AdvisorSettings>>();
    internal static readonly Action<object, FileInfo> SaveSettings = Json.GetMethod("SafeToFile", Static)!.CreateDelegate<Action<object, FileInfo>>();
}
