using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Construction;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Production;

namespace TradeJobs;

/// <summary>
/// The mod's entry, named by "entry" in meitou.json: adds the seller and buyer jobs to every storage building's right-click menu and runs its system.
/// </summary>
public sealed class TradeJobsMod : IMod
{
    /// <summary>
    /// The mod's manifest id.
    /// </summary>
    public const string Id = "tradejobs";

    /// <summary>
    /// The key the buyer job keeps its settings and its item marks under.
    /// </summary>
    public const string BuyId = "tradejobs.buy";

    /// <summary>
    /// The buyer interface's extension id (the game refuses two extensions with one id).
    /// </summary>
    public const string BuyUiId = "tradejobs.buyer";

    /// <summary>
    /// The record ids of the storage buildings the seller can take from.
    /// </summary>
    public static readonly HashSet<string> Storages = [];

    /// <summary>
    /// The names of the items a seller can handle (goods, weapons, armour, crossbows, limbs), for the item search; sorted.
    /// </summary>
    public static IReadOnlyList<string> ItemNames { get; private set; } = [];

    /// <summary>
    /// The record type of each item name ("Weapon", "Armour", "Crossbow", "LimbReplacement", "Item"), to tell which grades an item has.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ItemKinds { get; private set; } = new Dictionary<string, string>();

    /// <summary>
    /// The records of each item name with their type, to tell which storages take it before any is bought.
    /// </summary>
    public static IReadOnlyDictionary<string, List<(string Id, FcsRecordType Type)>> ItemRecords { get; private set; } = new Dictionary<string, List<(string, FcsRecordType)>>();

    /// <summary>
    /// Registers everything the mod runs.
    /// </summary>
    public void Initialize(ModContext context)
    {
        context.AddSettings(SalesSettings.Current);
        context.AddJobType(SellJob.Type, SellJob.Name);
        context.AddJobType(BuyJob.Type, BuyJob.Name);
        Codecs.Register(context);
        FiefdomBridge.Bind();
        Restocks.Apply(context);

        foreach (var b in context.Data.OfType(FcsRecordType.Building))
        {
            if (MachineData.From(context.Data, b) is { IsStorage: true }) Storages.Add(b.StringId);
        }

        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var kinds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var records = new Dictionary<string, List<(string, FcsRecordType)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var type in new[] { FcsRecordType.Item, FcsRecordType.Weapon, FcsRecordType.Armour, FcsRecordType.Crossbow, FcsRecordType.LimbReplacement })
        {
            foreach (var r in context.Data.OfType(type))
            {
                if (string.IsNullOrWhiteSpace(r.Name)) continue;

                string name = r.Name.Trim();
                names.Add(name);
                kinds.TryAdd(name, type.ToString());
                if (!records.TryGetValue(name, out var same)) records[name] = same = [];
                same.Add((r.StringId, type));
            }
        }

        ItemNames = [.. names];
        ItemKinds = kinds;
        ItemRecords = records;
        context.Log($"{ItemNames.Count} item names for the item search");

        if (Storages.Count == 0) context.Log("No storage building found: the seller job has no button.");

        // every line of the jobs carries the player's own clock, so a line can be matched with when it was seen
        void Timed(string text) => context.Log($"[{DateTime.Now:HH:mm:ss}] {text}");
        context.AddSystem("sales", _ =>
        {
            TradeLog.Sink = Timed;
            SalesSystem.Forget();
            Danger.Forget();
            var system = new SalesSystem(Timed);
            SalesSystem.Latest = system;
            return system;
        }, SystemAnchor.End);
        context.AddSystem("buys", _ =>
        {
            BuySystem.Forget();
            var system = new BuySystem(Timed);
            BuySystem.Latest = system;
            return system;
        }, SystemAnchor.End);
        TradeViews.Bind(context);
        context.AddSystem("tradeview", _ => new TradeViewSource(), SystemAnchor.End);
        context.AddUi(new SellerUi(context));
        var buyers = new BuyerUi(context);
        context.AddUi(buyers);
        context.AddFrame(buyers.PickFrame);
        NativeRowButton.Apply(context);
        context.Log(StuckMark.Available ? "ui: stuck reasons available" : "ui: this game has no stuck reasons for jobs");
        context.AddDebugCommand("TradeJobs: sellers", _ =>
        {
            string answer = SalesSystem.Latest?.Report ?? "no world yet";
            context.Log(answer);
            return answer;
        });
        context.AddDebugCommand("TradeJobs: buyers", _ =>
        {
            string answer = BuySystem.Latest?.Report ?? "no world yet";
            context.Log(answer);
            return answer;
        });
        context.Log("TradeJobs loaded.");
    }
}
