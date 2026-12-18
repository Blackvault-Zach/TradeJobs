using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Trading;

namespace TradeJobs;

/// <summary>
/// What other code mods may call to tell TradeJobs about their traders, by soft reflection (no reference to TradeJobs.dll needed: find the type
/// <c>TradeJobs.TradeJobsApi</c> in the loaded assemblies, then its static methods).
/// </summary>
/// <remarks>
/// The simplest way needs no call at all: set <c>squad.ModTags["tradejobs"]</c> on the trader's squad to <c>"merchant"</c> (a stationary shopkeeper
/// that belongs to a player faction, or any other shopkeeper that talks no trade dialogue) and/or <c>"caravan"</c> (not a wandering trader the
/// sellers and buyers must refuse: it may be walked to wherever it stands), joined with <c>;</c>. Tags of squads that are not the player's are not
/// saved by the game, so a mod sets them again after a load. A provider (see <see cref="RegisterMerchantProvider"/>) answers the same flags for
/// a character without any tag.
/// </remarks>
public static class TradeJobsApi
{
    /// <summary>
    /// The key of the squad tag (the mod's manifest id).
    /// </summary>
    public const string TagKey = "tradejobs";

    /// <summary>
    /// The tag word / flag for a shopkeeper that sellers and buyers may use though it belongs to a player faction or has no trade dialogue: they stand
    /// in place and are open while alive, awake, not hurt down, not in a fight and not caged.
    /// </summary>
    public const string MerchantWord = "merchant";

    /// <summary>
    /// The tag word / flag for a trader that is not a wandering caravan even when it stands outside any town (a mod's own traders).
    /// </summary>
    public const string CaravanWord = "caravan";

    /// <summary>
    /// The flag bits a provider returns: <see cref="IsMerchant"/> and <see cref="NoWanderRule"/>; 0 for "not mine".
    /// </summary>
    public const int IsMerchant = 1, NoWanderRule = 2;

    static readonly object s_lock = new();
    static (string Id, Func<World, CharacterId, int> Provider)[] s_providers = [];
    static (string Id, Action<World, CharacterId, CharacterId, string, int, long, bool> Listener)[] s_listeners = [];

    /// <summary>
    /// Registers (or replaces) a provider: asked about a character, it answers <see cref="IsMerchant"/> and/or <see cref="NoWanderRule"/> as bits, or 0.
    /// It runs in the simulation's serial phases, often: keep it cheap.
    /// </summary>
    public static void RegisterMerchantProvider(string id, Func<World, CharacterId, int> provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        lock (s_lock)
        {
            s_providers = [.. s_providers.Where(p => p.Id != id), (id, provider)];
        }
    }

    /// <summary>
    /// Registers (or replaces) a listener told of every trade a seller or buyer completes with a merchant: the world, the merchant, the seller or buyer,
    /// a short text of the goods, the units, the cats paid, and whether the merchant sold (a buyer bought) rather than bought.
    /// </summary>
    public static void RegisterTradeListener(string id, Action<World, CharacterId, CharacterId, string, int, long, bool> listener)
    {
        ArgumentNullException.ThrowIfNull(listener);
        lock (s_lock) s_listeners = [.. s_listeners.Where(l => l.Id != id), (id, listener)];
    }

    /// <summary>
    /// Removes a listener.
    /// </summary>
    public static bool UnregisterTradeListener(string id)
    {
        lock (s_lock)
        {
            int before = s_listeners.Length;
            s_listeners = [.. s_listeners.Where(l => l.Id != id)];
            return s_listeners.Length != before;
        }
    }

    /// <summary>
    /// The flags the providers and the squad tag give a character.
    /// </summary>
    internal static int FlagsOf(World world, CharacterCold cold, CharacterId id)
    {
        int flags = 0;
        if (world.Squads.Find(cold.SquadId) is { Dead: false } squad && squad.ModTags.Count > 0)
        {
            if (squad.ModTags.TryGetValue(TagKey, out string? tag))
            {
                foreach (string word in tag.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (word.Equals(MerchantWord, StringComparison.OrdinalIgnoreCase)) flags |= IsMerchant;
                    else if (word.Equals(CaravanWord, StringComparison.OrdinalIgnoreCase)) flags |= NoWanderRule;
                }
            }

            if (squad.ModTags.TryGetValue(FiefdomBridge.ModId, out string? fief) && fief.StartsWith(FiefdomBridge.ShopTag, StringComparison.Ordinal))
                flags |= IsMerchant;
        }

        foreach (var (_, provider) in s_providers)
        {
            try
            {
                flags |= provider(world, id) & (IsMerchant | NoWanderRule);
            }
            catch (Exception)
            {
                // a mod's provider that throws gives no answer; it must not stop the trading
            }
        }

        return flags;
    }

    /// <summary>
    /// Tells the listeners (the Fiefdom bridge among them) of a completed trade.
    /// </summary>
    internal static void Notify(World world, CharacterId merchant, CharacterId customer, string summary, int units, long cats, bool merchantSold)
    {
        foreach (var (_, listener) in s_listeners)
        {
            try
            {
                listener(world, merchant, customer, summary, units, cats, merchantSold);
            }
            catch (Exception)
            {
                // a listener that throws must not stop the trading
            }
        }
    }
}

/// <summary>
/// Which traders sellers and buyers may use besides the game's own shopkeepers, and what they do to the ones they use.
/// </summary>
static class Merchants
{
    /// <summary>
    /// The trader kinds published to the interface: a game shopkeeper, another mod's merchant, a Fiefdom town merchant.
    /// </summary>
    public const byte Npc = 0, Mod = 1, Fiefdom = 2;

    /// <summary>
    /// The flags (<see cref="TradeJobsApi.IsMerchant"/>, <see cref="TradeJobsApi.NoWanderRule"/>) of the character at <paramref name="slot"/>.
    /// </summary>
    public static int FlagsOf(World world, int slot) =>
        world.Characters.Cold(slot) is { } cold ? TradeJobsApi.FlagsOf(world, cold, world.Characters.IdOf(slot)) : 0;

    /// <summary>
    /// Whether the character is a merchant a mod opted in (stationary, no trade dialogue needed, may belong to a player faction).
    /// </summary>
    public static bool IsMerchant(World world, int slot) => (FlagsOf(world, slot) & TradeJobsApi.IsMerchant) != 0;

    /// <summary>
    /// The kind published to the interface for the character at <paramref name="slot"/>.
    /// </summary>
    public static byte KindOf(World world, int slot)
    {
        if (world.Characters.Cold(slot) is not { } cold) return Npc;

        int flags = TradeJobsApi.FlagsOf(world, cold, world.Characters.IdOf(slot));
        if ((flags & TradeJobsApi.IsMerchant) == 0) return Npc;

        return world.Squads.Find(cold.SquadId) is { } squad && squad.ModTags.TryGetValue(FiefdomBridge.ModId, out string? tag)
            && tag.StartsWith(FiefdomBridge.ShopTag, StringComparison.Ordinal) ? Fiefdom : Mod;
    }

    /// <summary>
    /// Whether a runner (the seller or buyer at <paramref name="me"/>) may use <paramref name="trader"/> at all, before its own switch: a game
    /// shopkeeper (not a player-faction character) always; a merchant a mod opted in only if it is not the runner's own squad. With
    /// <paramref name="auto"/> (a trader the job picks by itself, not one it was told to use) the runner's own faction's merchants are skipped too.
    /// </summary>
    public static bool Usable(World world, int trader, int me, bool auto)
    {
        var table = world.Characters;
        if (me < 0 || table.Cold(trader) is not { } cold) return false;
        if (!cold.IsPlayer) return true;

        if ((FlagsOf(world, trader) & TradeJobsApi.IsMerchant) == 0) return false;
        if (table.Cold(me) is not { } runner || cold.SquadId == runner.SquadId) return false;

        return !auto || cold.Faction != runner.Faction;
    }

    /// <summary>
    /// Whether the trader is open: for a game shopkeeper the game's test (the dialogue offers Trade) with the stand-up checks, for a merchant a mod
    /// opted in only the stand-up checks (alive, awake, not hurt down, not fighting, not caged), as it has no trade dialogue.
    /// </summary>
    public static bool Open(World world, int slot)
    {
        var table = world.Characters;
        if (table.Cold(slot) is not { } c || !table.Next[slot].Alive) return false;

        return c.Medical is not { Incapacitated: true } && !c.InCombat && !c.IsImprisoned
            && !Meitou.Simulation.Carrying.CarrySystem.Asleep(table, slot);
    }

    /// <summary>
    /// Whether the trader is a wandering caravan the jobs refuse: a shopkeeper in no town, unless a mod said it is a merchant that stays or not a
    /// caravan, or it stands in a player's own outpost's town.
    /// </summary>
    public static bool Wanders(World world, int slot, bool inNoTown)
    {
        if (!inNoTown) return false;

        return (FlagsOf(world, slot) & (TradeJobsApi.IsMerchant | TradeJobsApi.NoWanderRule)) == 0;
    }

    /// <summary>
    /// The town of the character at <paramref name="slot"/> for the town rule: a merchant's player outpost when it stands in one, else the game's town.
    /// </summary>
    public static (string Id, string Name) TownOf(World world, int slot)
    {
        var at = world.Characters.Next[slot].Position;
        if (world.Characters.Cold(slot) is { IsPlayer: true } && FiefdomBridge.TownAt(world, at) is { Id.Length: > 0 } outpost) return outpost;

        return SalesSystem.TownOf(world, at);
    }

    /// <summary>
    /// The money of the clan the character belongs to: its own faction's (a multiplayer game's other clans have their own), else the first player's.
    /// </summary>
    public static long MoneyOf(World world, CharacterCold cold) => world.Players.Of(cold.Faction)?.Money ?? world.Player.Money;

    /// <summary>
    /// Adds to (or takes from) the money of the clan the character belongs to.
    /// </summary>
    public static void AddMoney(World world, CharacterCold cold, long cats)
    {
        if (world.Players.Of(cold.Faction) is { } clan) clan.Money += cats;
        else world.Player.Money += cats;
    }

    /// <summary>
    /// The money of the clan of the character at <paramref name="slot"/>.
    /// </summary>
    public static long MoneyOf(World world, int slot) =>
        world.Characters.Cold(slot) is { } cold ? MoneyOf(world, cold) : world.Player.Money;
}

/// <summary>
/// Keeps a trader standing while a seller or buyer deals with him: the walk he is on is stopped (the way the game stops an AI walk), and stopped
/// again each time he sets off, until the deal is done; then he is let go at once, to decide what to do next.
/// </summary>
static class Holds
{
    /// <summary>
    /// How near (world units) a seller or buyer must be to a trader to hold him.
    /// </summary>
    public const float Range = 1200;

    /// <summary>
    /// The most game hours one runner holds one trader in a row; after that he is let go and not held again until the runner has another stop.
    /// </summary>
    public const double MaxHours = 0.25;

    /// <summary>
    /// A hold nobody asserted for this many game hours is let go by <see cref="Sweep"/> (its runner stopped, died or lost the job).
    /// </summary>
    public const double StaleHours = 0.03;

    sealed class Held
    {
        public double Since;
        public double Seen;
    }

    static readonly Dictionary<CharacterId, Dictionary<CharacterId, Held>> s_by = [];

    /// <summary>
    /// Holds the trader for the runner (once per step is enough): false when the runner has held him the most time already.
    /// </summary>
    public static bool Hold(World world, CharacterId trader, CharacterId runner)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(trader, out int slot) || !table.Next[slot].Alive) return false;

        double now = world.GameHours;
        if (!s_by.TryGetValue(trader, out var runners)) s_by[trader] = runners = [];
        if (!runners.TryGetValue(runner, out var held)) runners[runner] = held = new Held { Since = now };
        if (now - held.Since > MaxHours) return false;

        held.Seen = now;
        // a trader on a walk is stopped where he is; one that stands is left alone
        if (table.Next[slot].Task == (byte)CharacterTask.GoTo) TaskStart.Stand(table, slot);
        return true;
    }

    /// <summary>
    /// Lets the runner's hold of the trader go; the trader decides again at once unless another runner still holds him.
    /// </summary>
    public static void Release(World world, CharacterId trader, CharacterId runner)
    {
        if (!s_by.TryGetValue(trader, out var runners) || !runners.Remove(runner)) return;

        if (runners.Count > 0) return;

        s_by.Remove(trader);
        if (world.Characters.TryResolveNext(trader, out int slot) && world.Characters.Cold(slot) is { } cold && world.Characters.Next[slot].Alive)
            DecisionSystem.Request(cold);
    }

    /// <summary>
    /// Lets every hold of the runner go.
    /// </summary>
    public static void ReleaseAll(World world, CharacterId runner)
    {
        if (s_by.Count == 0) return;

        foreach (var trader in s_by.Where(p => p.Value.ContainsKey(runner)).Select(p => p.Key).ToList()) Release(world, trader, runner);
    }

    /// <summary>
    /// Lets go the holds nobody has asserted lately.
    /// </summary>
    public static void Sweep(World world)
    {
        if (s_by.Count == 0) return;

        double now = world.GameHours;
        foreach (var (trader, runners) in s_by.ToList())
        {
            foreach (var runner in runners.Where(r => now - r.Value.Seen > StaleHours).Select(r => r.Key).ToList()) Release(world, trader, runner);
        }
    }
}

/// <summary>
/// The soft link to Fiefdom (no reference to Fiefdom.dll): whether it is installed, and the report of a trade with one of its town merchants so
/// Fiefdom can take the town owner's cut, record the takings and post the town news.
/// </summary>
static class FiefdomBridge
{
    /// <summary>
    /// Fiefdom's manifest id (the key of its squad tag) and the start of the tag value of a town merchant's squad (followed by the counter's building id).
    /// </summary>
    public const string ModId = "fiefdom";

    public const string ShopTag = "shop:";

    delegate bool NotifyDelegate(World world, CharacterId merchant, CharacterId customer, string itemSummary, int units, long totalCats, bool merchantSoldToCustomer);

    static NotifyDelegate? s_notify;
    static bool s_resolved;

    /// <summary>
    /// Whether Fiefdom's API is loaded in this game.
    /// </summary>
    public static bool Installed
    {
        get
        {
            Resolve();
            return s_notify is not null;
        }
    }

    static void Resolve()
    {
        if (s_resolved) return;

        s_resolved = true;
        try
        {
            var api = AppDomain.CurrentDomain.GetAssemblies()
                .Select(a => a.GetType("Fiefdom.FiefdomApi", throwOnError: false))
                .FirstOrDefault(t => t is not null);
            var method = api?.GetMethod("NotifyExternalMerchantTrade", [typeof(World), typeof(CharacterId), typeof(CharacterId), typeof(string), typeof(int), typeof(long), typeof(bool)]);
            if (method is not null) s_notify = method.CreateDelegate<NotifyDelegate>();
        }
        catch (Exception)
        {
            s_notify = null;
        }
    }

    /// <summary>
    /// Prefix of the town ids the bridge gives (Fiefdom's own town key follows): a player outpost, kept apart from the game's towns.
    /// </summary>
    public const string TownPrefix = "fief:";

    static System.Reflection.MethodInfo? s_getTowns;
    static double s_townsAt = -1;
    static (string Id, string Name, System.Numerics.Vector2 Centre, float Radius)[] s_townList = [];

    /// <summary>
    /// Fiefdom's towns as (id, "Player outpost: name", centre, radius), looked up again at most every few game minutes.
    /// </summary>
    static (string Id, string Name, System.Numerics.Vector2 Centre, float Radius)[] Towns(World world)
    {
        Resolve();
        if (s_notify is null) return [];

        double now = world.GameHours;
        if (s_townsAt >= 0 && now >= s_townsAt && now - s_townsAt < 0.1) return s_townList;

        var list = new List<(string Id, string Name, System.Numerics.Vector2 Centre, float Radius)>();
        try
        {
            s_getTowns ??= AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("Fiefdom.FiefdomApi", false)).FirstOrDefault(t => t is not null)
                ?.GetMethod("GetTowns", [typeof(World)]);
            if (s_getTowns?.Invoke(null, [world]) is System.Collections.IEnumerable all)
            {
                foreach (object info in all)
                {
                    var type = info.GetType();
                    string key = type.GetProperty("Key")?.GetValue(info) as string ?? "", name = type.GetProperty("Name")?.GetValue(info) as string ?? key;
                    if (key.Length == 0 || type.GetProperty("Centre")?.GetValue(info) is not System.Numerics.Vector2 centre) continue;

                    float radius = type.GetProperty("Radius")?.GetValue(info) is float r ? r : 0;
                    list.Add((SellerConfig.TownKey(TownPrefix + key), "Player outpost: " + name, centre, radius));
                }
            }
        }
        catch (Exception)
        {
            // a Fiefdom that changed its API: no outposts are named, the merchants are still used
        }

        s_townsAt = now;
        s_townList = list.ToArray();
        return s_townList;
    }

    static System.Reflection.MethodInfo? s_getStock;

    /// <summary>
    /// The building ids of the boxes and shelves that are Fiefdom town stock (its towns' stock sites together).
    /// </summary>
    public static HashSet<string> StockSites(World world)
    {
        var sites = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            s_getStock ??= AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("Fiefdom.FiefdomApi", false)).FirstOrDefault(t => t is not null)
                ?.GetMethod("GetTownStock", [typeof(World), typeof(string)]);
            if (s_getStock is null) return sites;

            foreach (var (id, _, _, _) in Towns(world))
            {
                if (s_getStock.Invoke(null, [world, id[TownPrefix.Length..]]) is IEnumerable<string> list) sites.UnionWith(list);
            }
        }
        catch (Exception)
        {
            // a Fiefdom that changed its API: no town stock is known
        }

        return sites;
    }

    /// <summary>
    /// The player outpost (id and name) a point stands in; empty for none.
    /// </summary>
    public static (string Id, string Name) TownAt(World world, System.Numerics.Vector3 at)
    {
        foreach (var (id, name, centre, radius) in Towns(world))
        {
            if (System.Numerics.Vector2.DistanceSquared(new(at.X, at.Z), centre) <= radius * radius) return (id, name);
        }

        return ("", "");
    }

    /// <summary>
    /// Hooks the bridge up as one of the trade listeners (once, at start-up; it does nothing while Fiefdom is not installed).
    /// </summary>
    public static void Bind() => TradeJobsApi.RegisterTradeListener("fiefdom", Report);

    static void Report(World world, CharacterId merchant, CharacterId customer, string itemSummary, int units, long totalCats, bool merchantSold)
    {
        Resolve();
        s_notify?.Invoke(world, merchant, customer, itemSummary, units, totalCats, merchantSold);
    }
}
