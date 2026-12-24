using System.Numerics;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Trading;

namespace TradeJobs;

/// <summary>
/// A buyer's errand: the job it serves (its index in the job list), its storage, whether it carries the goods, and the trader it buys from.
/// Not saved: tasks are not, so a loaded buyer plans again.
/// </summary>
public sealed class BuyErrand(int job, string site)
{
    /// <summary>
    /// The job's index in the character's job list.
    /// </summary>
    public int Job { get; } = job;

    /// <summary>
    /// The storage building the job is at.
    /// </summary>
    public string Site { get; set; } = site;

    /// <summary>
    /// Whether the goods are picked up (the walk is to the trader).
    /// </summary>
    public bool Fetched { get; set; }

    /// <summary>
    /// The item (an entry of the buyer's list) this errand buys.
    /// </summary>
    public string Text { get; set; } = "";

    /// <summary>
    /// Unused by the buyer (kept so the errand matches the seller's).
    /// </summary>
    public bool Home { get; set; }

    /// <summary>
    /// The game hours the character rests once the errand ends (on arriving home after a trip that was cut short).
    /// </summary>
    public double Rest { get; set; } = 0.25;

    /// <summary>
    /// Whether the trader was far away when the errand set out: a long trip goes on to the trader even if his shop closes or sells out on the way.
    /// </summary>
    public bool Long { get; set; }

    /// <summary>
    /// Which trip the errand is on (storage, trader, home; -1 before the first look) and the game hour it must be there by.
    /// </summary>
    public int Leg { get; set; } = -1;

    public double LegUntil { get; set; } = double.PositiveInfinity;

    /// <summary>
    /// The trader the goods are bought from.
    /// </summary>
    public CharacterId Trader { get; set; } = CharacterId.None;

    /// <summary>
    /// How many traders the errand has been given so far.
    /// </summary>
    public int Visited { get; set; }

    /// <summary>
    /// The traders this errand has already left (closed, sold out, or moved away): not picked again on the same trip.
    /// </summary>
    public HashSet<CharacterId> Left { get; } = [];

    /// <summary>
    /// Whether the errand reached a trader and could buy nothing from him.
    /// </summary>
    public bool Empty { get; set; }

    /// <summary>
    /// The game hour the work at the stop ends; NaN while walking.
    /// </summary>
    public double WorkUntil { get; set; } = double.NaN;

    /// <summary>
    /// The point the last walk was ordered to.
    /// </summary>
    public Vector3 Walked { get; set; }

    /// <summary>
    /// Where the stop was when the current leg began (a trader who walks off is chased no further than <c>ChaseLimit</c> from here).
    /// </summary>
    public Vector3 Origin { get; set; }

    /// <summary>
    /// Whether the buyer waits outside a closed shop (not entering it) at <see cref="Spot"/>, since when, and whether it already stands there.
    /// </summary>
    public bool Door { get; set; }

    public Vector3 Spot { get; set; }

    public bool Standing { get; set; }

    public double DoorSince { get; set; }

    /// <summary>
    /// The game hour the buyer stops waiting outside the shop (a grace after its usual opening time).
    /// </summary>
    public double DoorUntil { get; set; }

    /// <summary>
    /// The distance to the trader when the trip began and the closest it has been since (a trader who is moving away is not chased).
    /// </summary>
    public float StartDist { get; set; }

    public float BestDist { get; set; }

    /// <summary>
    /// Where the errand began (the retreat after a stop with no way on), whether the character is retreating to <see cref="RetreatTo"/>, and the
    /// reason shown as STOPPED while it does.
    /// </summary>
    public Vector3 Base { get; set; }

    public bool Retreat { get; set; }

    public Vector3 RetreatTo { get; set; }

    public string? Halted { get; set; }

    /// <summary>
    /// Where the character stood when it last made progress, and the game hour it has stood within a few units of there since (NaN: not counting).
    /// </summary>
    public Vector3 StuckAt { get; set; }

    public double StuckSince { get; set; } = double.NaN;

    /// <summary>
    /// How many travel time estimates in a row were over the trip time limit, and the last such estimate in game hours.
    /// </summary>
    public int Slow { get; set; }

    public double Need { get; set; }

    /// <summary>
    /// The game hour the trader is next checked to still be there, open and stocked (not every tick).
    /// </summary>
    public double NextCheck { get; set; }
}

/// <summary>
/// The buyer job: walks to its storage, walks to a trader, buys the goods the setting names at the game's prices
/// (the market's unit price, the shopkeeper's purse and the player's money, as the trade window moves them).
/// </summary>
public sealed class BuySystem(Action<string> log) : ITickSystem, IPausedCommandHandler, IChooserOwner, IJobSource
{
    /// <summary>
    /// The latest world's system, for the debug row.
    /// </summary>
    public static BuySystem? Latest { get; internal set; }

    /// <summary>
    /// Counts the publishes a <see cref="BuyRefreshCommand"/> made, so the interface can tell its asked-for data has arrived.
    /// </summary>
    public int Stamp { get; private set; }

    /// <summary>
    /// What the buyers are doing, written every two game seconds in the tick for the debug row to read.
    /// </summary>
    public string Report { get; private set; } = "no buyers yet";

    /// <summary>
    /// The last reason each buyer could not run, so a change is logged once.
    /// </summary>
    readonly Dictionary<CharacterId, string> _why = [];

    /// <summary>
    /// What buyers are to say next step (the chooser's asks only read the world, so the speech waits for the serial step).
    /// </summary>
    readonly List<(CharacterId Who, string Text)> _say = [];

    /// <summary>
    /// Characters whose errand failed for a reason that will not change by itself: the settings they failed with, and why. The job stays stopped until the settings change.
    /// </summary>
    readonly Dictionary<CharacterId, (string Config, string Text, double Retry)> _fault = [];

    /// <summary>
    /// What each character has spent or made and moved so far (kept until the game is closed).
    /// </summary>
    readonly Dictionary<CharacterId, (long Cats, long Items)> _totals = [];

    /// <summary>
    /// The last position, game hour and walking pace (units per game hour) seen for each character, for the travel time estimate.
    /// </summary>
    readonly Dictionary<CharacterId, (Vector3 Pos, double Hours, double Pace)> _pace = [];
    readonly Dictionary<CharacterId, int> _lastStep = [];

    /// <summary>
    /// The stats window's text for each character with the job, by lasting id; renewed about once a second.
    /// </summary>
    public IReadOnlyDictionary<ulong, TradeStats> Stats { get; private set; } = new Dictionary<ulong, TradeStats>();

    /// <summary>
    /// Trips that ran out of time: the settings and leg they ran out on, and how many times in a row. The first is taken as bad luck (a fight on the way);
    /// the second stops the job.
    /// </summary>
    readonly Dictionary<CharacterId, (string Key, int Count)> _strikes = [];

    /// <summary>
    /// Ticks between the buyers' steps.
    /// </summary>
    public const int StepEveryTicks = 10;

    /// <summary>
    /// How near (ground plane) to a building counts as there, in world units.
    /// </summary>
    public const float BuildingReach = 60;

    /// <summary>
    /// How near (ground plane) to a trader counts as there once the buyer has stopped walking, in world units (a counter keeps him back).
    /// </summary>
    public const float TraderReach = 250;

    /// <summary>
    /// Game hours the buyer works at each stop.
    /// </summary>
    public const double Handling = 0.03;

    /// <summary>
    /// Game hours a buyer waits after an errand that bought nothing, before it tries again.
    /// </summary>
    public const double Cooldown = 0.25;

    /// <summary>
    /// How far a trader may walk off from where a leg began before the character stops chasing him, and the game hours it rests after.
    /// </summary>
    public const float ChaseLimit = 4000;

    public const double ChaseRest = 1;

    /// <summary>
    /// Game hours (5 minutes) between looks at a storage that was full.
    /// </summary>
    public const double EmptyCheck = 5.0 / 60;

    /// <summary>
    /// Each buyer's errand.
    /// </summary>
    readonly SortedDictionary<CharacterId, BuyErrand> _errands = new(Comparer<CharacterId>.Create(Compare));

    /// <summary>
    /// The buyers whose trader has no money, each until the game hour it looks again (the buyer's recheck setting).
    /// </summary>
    readonly Dictionary<CharacterId, (double Until, Block Block)> _waiting = [];

    /// <summary>
    /// The buyers whose chosen trader was found without money, each until the game hour the chosen trader is looked at again (the recheck
    /// setting); until then the buyer buys from the nearest trader that stocks it.
    /// </summary>
    readonly Dictionary<(CharacterId, string), double> _skip = [];

    /// <summary>
    /// What each buyer's last load cost; the buyer waits until the player has that much again before it goes for another.
    /// </summary>
    readonly Dictionary<CharacterId, long> _loadCost = [];

    /// <summary>
    /// The storages found full, each until the game hour a buyer looks again.
    /// </summary>
    readonly Dictionary<string, double> _full = [];

    /// <summary>
    /// The storages whose "full" message was shown and not yet cleared by a deposit, so it is not repeated.
    /// </summary>
    readonly HashSet<string> _told = [];

    /// <summary>
    /// The game hour each buyer may start an errand again.
    /// </summary>
    readonly Dictionary<CharacterId, double> _cool = [];

    /// <summary>
    /// Traders a buyer cannot get to (the game found no path to them again and again) until the game hour: the buyer picks another.
    /// </summary>
    readonly Dictionary<(CharacterId, CharacterId), double> _unreach = [];

    /// <summary>
    /// Open traders a buyer could buy nothing from although they showed the item: (buyer, trader) to his number of restocks and the buyer's money
    /// then. Not tried again until he restocks or the buyer has more money.
    /// </summary>
    static Dictionary<(CharacterId, CharacterId), (int Fills, long Money)> s_nothing = [];

    /// <summary>
    /// Drops what is remembered of traders (see <see cref="SalesSystem.Forget"/>).
    /// </summary>
    public static void Forget() => s_nothing = [];

    /// <summary>
    /// Trips in a row that reached a trader and bought nothing, per buyer (any purchase clears it).
    /// </summary>
    readonly Dictionary<CharacterId, int> _fruitless = [];

    /// <summary>
    /// How many times a buyer has set out for a trader without buying, and the game hour of the last: the game drops a move it finds no path for, so
    /// each drop ends the errand and the next starts it again.
    /// </summary>
    readonly Dictionary<(CharacterId, CharacterId), (int Count, double Hour)> _tries = [];

    /// <summary>
    /// Starts for one trader after which he counts as unreachable.
    /// </summary>
    const int MaxTries = 5;

    /// <summary>
    /// The distance (world units, 100 to the metre) from which a trip counts as long: the buyer keeps walking to the trader though his shop closes.
    /// </summary>
    const float LongTrip = 40000;

    /// <summary>
    /// A stable order of character ids.
    /// </summary>
    static int Compare(CharacterId a, CharacterId b) => a.Slot != b.Slot ? a.Slot.CompareTo(b.Slot) : a.Generation.CompareTo(b.Generation);

    /// <summary>
    /// Registers the job's contributor with the chooser.
    /// </summary>
    public void Register(ChooserRegistry chooser) => chooser.Jobs(BuyJob.Type, this);

    /// <summary>
    /// The buyer item commands of the tick: each sets (or, blank, clears) the item a player character buys.
    /// </summary>
    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        foreach (var command in commands)
        {
            if (command is ClearBuyInspectedCommand)
            {
                world.Player.Inspected = CharacterId.None;
                continue;
            }

            if (command is BuyRefreshCommand)
            {
                Items = PublishedItems(world);
                Traders = PublishedTraders(world);
                Stamp++;
                continue;
            }

            if (command is BuyCopySettingsCommand copy)
            {
                CopySettings(world, copy);
                continue;
            }

            if (command is FarAnswerCommand farAnswer)
            {
                FarAnswer(world, farAnswer);
                continue;
            }

            if (command is AssignBuyerCommand assign)
            {
                Assign(world, assign);
                continue;
            }

            if (command is not SetBuyItemCommand set) continue;
            if (!world.Characters.TryResolveNext(set.Who, out int slot) || world.Characters.Cold(slot) is not { IsPlayer: true }) continue;

            var config = BuyerConfig.Parse(new string(set.Text.Where(c => !char.IsControl(c)).ToArray()));
            if (set.Trader is { IsNone: false } picked) config = config with { Trader = world.LastingIds.GetOrGive(picked).Value };

            string saved = config.Serialize().Trim();
            world.CharacterTags.Set(set.Who, TradeJobsMod.BuyId, saved.Length == 0 ? null : saved);
            log($"buyer {slot} settings set to \"{saved}\"");
            Items = PublishedItems(world);
            Traders = PublishedTraders(world);
        }

        Latest = this;
        RefreshInspected(world);
    }

    /// <summary>
    /// The shopkeeper the player has inspected now (also while paused, when only the interface's commands run), and the shopkeeper list when it changes.
    /// </summary>
    void RefreshInspected(World world)
    {
        var seen = world.Player.Inspected is { IsNone: false } inspected && world.Characters.TryResolveNext(inspected, out int s)
            && world.Characters.Cold(s) is { } shop && (!shop.IsPlayer || Merchants.IsMerchant(world, s)) && TradeSystem.ShopOf(world, shop) is not null ? inspected : (CharacterId?)null;
        if (seen == InspectedTrader) return;

        InspectedTrader = seen;
        if (seen is not null) Traders = PublishedTraders(world);
    }

    /// <summary>
    /// Gives every other player character that has the buyer job the settings text of <paramref name="copy"/>.
    /// </summary>
    void CopySettings(World world, BuyCopySettingsCommand copy)
    {
        if (!world.Characters.TryResolveNext(copy.Who, out int from) || world.Characters.Cold(from) is not { IsPlayer: true }) return;

        var table = world.Characters;
        var config = BuyerConfig.Parse(new string(copy.Text.Where(c => !char.IsControl(c)).ToArray()));
        int count = 0;
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            if (slot == from || table.Cold(slot) is not { IsPlayer: true, Jobs: { Count: > 0 } jobs } || !table.Next[slot].Alive) continue;
            if (!jobs.Any(j => j.Type == BuyJob.Type)) continue;

            var id = table.IdOf(slot);
            string saved = (config with { Trader = ConfigOf(world, id).Trader }).Serialize().Trim();
            world.CharacterTags.Set(id, TradeJobsMod.BuyId, saved.Length == 0 ? null : saved);
            count++;
        }

        log($"buyer {from} copied its settings to {count} other buyers");
        world.Post($"{table.NameOf(copy.Who)}'s buyer settings copied to {count} other buyers");
        Items = PublishedItems(world);
    }

    /// <summary>
    /// Gives the job to each living player character named, when the site is a finished storage of the player's faction.
    /// </summary>
    void Assign(World world, AssignBuyerCommand assign)
    {
        if (world.Buildings.Find(assign.Site) is not { Complete: true } site) return;
        if (!TradeJobsMod.Storages.Contains(site.Record)) return;

        foreach (var id in assign.Who)
        {
            if (!world.Characters.TryResolveNext(id, out int slot) || world.Characters.Cold(slot) is not { IsPlayer: true, DiedTick: < 0 } cold) continue;
            if (site.Owner != cold.Faction) continue;
            if (Meitou.Simulation.Production.PermaJobs.GiveOffered(cold, BuyJob.Type, site.Id)) log($"buyer {slot} now buys into {site.Id}");
        }
    }

    /// <summary>
    /// Each buyer's own item by lasting id, written every two game seconds in the tick for the interface to read (it must not touch the world).
    /// </summary>
    public IReadOnlyDictionary<ulong, string> Items { get; private set; } = new Dictionary<ulong, string>();

    /// <summary>
    /// A shopkeeper a buyer could be given, for the interface.
    /// </summary>
    public readonly record struct TraderInfo(CharacterId Id, ulong Lasting, string Name, Vector3 Position, long Money, string TownId, string TownName, byte Kind = 0);

    /// <summary>
    /// The town a point is in (its saved id and its name); empty for none.
    /// </summary>
    public static (string Id, string Name) TownOf(World world, Vector3 at)
    {
        if (SalesSystem.PopulationOf(world)?.Data is not { } data) return ("", "");

        int index = data.TownAt(at);
        if (index < 0 || index >= data.Sites.Count) return ("", "");

        var town = data.Sites[index].Town;
        return (BuyerConfig.TownKey(town.Id ?? ""), town.Name ?? "");
    }

    /// <summary>
    /// The shopkeeper the player has clicked (inspected), for the interface's trader pick.
    /// </summary>
    public CharacterId? InspectedTrader { get; private set; }

    /// <summary>
    /// The shopkeepers in the world, written every two game seconds in the tick for the interface to read.
    /// </summary>
    public IReadOnlyList<TraderInfo> Traders { get; private set; } = [];

    /// <summary>
    /// The shopkeepers who talk trade, up to a limit.
    /// </summary>
    static List<TraderInfo> PublishedTraders(World world)
    {
        var table = world.Characters;
        var list = new List<TraderInfo>();
        var dialogue = SalesSystem.DialogueOf(world);
        for (int slot = 0; slot < table.HighWater && list.Count < 200; slot++)
        {
            if (table.Cold(slot) is not { } cold || !table.Next[slot].Alive) continue;
            if (TradeSystem.ShopOf(world, cold) is null) continue;

            byte kind = cold.IsPlayer ? Merchants.KindOf(world, slot) : Merchants.Npc;
            if (cold.IsPlayer ? kind == Merchants.Npc : dialogue is not null && !dialogue.Trades(world, slot)) continue;

            long money = world.Squads.Find(cold.SquadId)?.Money ?? 0;
            var town = Merchants.TownOf(world, slot);
            list.Add(new(table.IdOf(slot), cold.LastingId.Value, cold.Name, table.Next[slot].Position, money, town.Id, town.Name, kind));
        }

        return list;
    }

    /// <summary>
    /// The items the player's characters have of their own, by lasting id.
    /// </summary>
    static Dictionary<ulong, string> PublishedItems(World world)
    {
        var items = new Dictionary<ulong, string>();
        var table = world.Characters;
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            if (table.Cold(slot) is not { IsPlayer: true } cold || cold.LastingId.IsNone) continue;
            if (world.CharacterTags.Get(cold.LastingId, TradeJobsMod.BuyId) is { Length: > 0 } text) items[cold.LastingId.Value] = text;
        }

        return items;
    }

    /// <summary>
    /// The stats text of every player character that has the job.
    /// </summary>
    Dictionary<ulong, TradeStats> PublishedStats(World world)
    {
        var map = new Dictionary<ulong, TradeStats>();
        var table = world.Characters;
        double hours = world.GameHours;
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            if (table.Cold(slot) is not { IsPlayer: true, Jobs: { Count: > 0 } jobs } cold || cold.LastingId.IsNone || !table.Next[slot].Alive) continue;
            if (!jobs.Any(j => j.Type == BuyJob.Type)) continue;

            Load.Bought.Settle(world, slot);
            var who = table.IdOf(slot);
            var pos = table.Next[slot].Position;
            bool walking = table.Next[slot].Task == (byte)CharacterTask.GoTo;
            _totals.TryGetValue(who, out var total);
            string goal, trader = "-", distance = "-", eta = "-";
            double etaHours = -1;
            int step = -1;
            if (_errands.TryGetValue(who, out var e))
            {
                string item = SellEntry.Cached(e.Text).Label;
                string name = table.TryResolveNext(e.Trader, out int goalTraderSlot) ? table.NameOf(e.Trader) : "-";
                string inTown = goalTraderSlot >= 0 && name != "-" && SalesSystem.TownOf(world, table.Next[goalTraderSlot].Position).Name is { Length: > 0 } placeTown ? $" in {placeTown}" : "";
                goal = e.Retreat && e.Halted is null && _far.TryGetValue(who, out var walkOffer) && walkOffer.State == 1 && walkOffer.Town.Length > 0 ? $"Walking to {walkOffer.Town} to look for traders" : e.Halted is not null ? "Stopped: " + e.Halted : e.Home ? "Going home" : e.Fetched ? "Taking the goods to the storage" : e.Door ? $"Waiting outside {name}{inTown} for the shop to open" : $"Buying {item} from {name}{inTown}";
                if (!e.Home) trader = name;
                step = e.Home ? 3 : e.Fetched ? 2 : 0;
                if (StopPoint(world, e) is { } target)
                {
                    float far = Flat(pos, target);
                    distance = ((int)far).ToString();
                    if (!e.Home && !e.Fetched && (e.Door ? far <= SalesSystem.DoorReach : far <= TraderReach)) step = 1;
                    double pace = 0;
                    if (_pace.TryGetValue(who, out var seen))
                    {
                        pace = seen.Pace;
                        if (walking && hours > seen.Hours + 1e-6)
                        {
                            double speed = Flat(seen.Pos, pos) / (hours - seen.Hours);
                            pace = speed < 1 ? 0 : pace > 0 ? pace * 0.6 + speed * 0.4 : speed; // standing still (blocked, no path): no estimate at all
                        }
                    }

                    _pace[who] = (pos, hours, pace);
                    eta = far <= (e.Door ? SalesSystem.DoorReach : TraderReach) ? "Arrived" : walking && pace > 1 ? TradeStats.Both(far / pace) : "-";
                    etaHours = far > (e.Door ? SalesSystem.DoorReach : TraderReach) && walking && pace > 1 ? far / pace : -1;
                    // a trip to a trader that will run over the time limit is broken off by the errand's next step (a few estimates in a row, not one)
                    bool tooLong = !e.Fetched && far > TraderReach && !e.Door && walking && pace > 1 && !e.Home && double.IsFinite(e.LegUntil) && far / pace > e.LegUntil - hours;
                    e.Slow = tooLong ? e.Slow + 1 : 0;
                    if (tooLong) e.Need = far / pace;
                }
            }
            else
            {
                _pace.Remove(who);
                step = _fault.ContainsKey(who) ? _lastStep.GetValueOrDefault(who) : 0;
                goal = _fault.ContainsKey(who) ? "Stopped: " + _fault[who].Text
                    : _cool.TryGetValue(who, out double until) && hours < until ? "Resting before the next trip"
                    : _why.TryGetValue(who, out string? why) ? "Waiting: " + why
                    : "Ready";
            }

            // standing still away from its stop (a walk the game dropped): not "working", whatever the errand says, until the no-path check gives it up
            if (_errands.TryGetValue(who, out var standing) && !walking && !double.IsNaN(standing.StuckSince) && hours - standing.StuckSince > 0.1)
                goal = "Waiting: not moving, probably no path (gives up soon)";

            if (_errands.ContainsKey(who) && step >= 0) _lastStep[who] = step;
            TradeLog.Note(cold.Name, "Buyer", goal);
            string offered = !_errands.ContainsKey(who) && _far.TryGetValue(who, out var pending) && pending.State == 0 ? pending.Town + "|" + pending.Far : "";
            map[cold.LastingId.Value] = new TradeStats(goal, trader, distance, eta, total.Cats, total.Items, etaHours, step, offered);
        }

        return map;
    }

    /// <summary>
    /// When a character's job waits (a resting time, a closed or broke trader, a missing item), the game's chooser only looks at it again when something
    /// asks it to: this asks every few game minutes, so the job starts again by itself once what it waited for has changed.
    /// </summary>
    readonly Dictionary<CharacterId, double> _pokeAt = [];

    /// <summary>
    /// How many shop restocks this system has taken from <see cref="Restocks"/>.
    /// </summary>
    long _restocksSeen = Restocks.Count;

    /// <summary>
    /// Whether any of the shops holds an item the buyer's list asks for.
    /// </summary>
    bool Wanted(World world, CharacterId who, List<Shop> shops)
    {
        foreach (string text in Entries(ItemOf(world, who)))
        {
            var entry = SellEntry.Cached(text);
            if (shops.Exists(shop => StockOf(world, shop).Any(box => box.Items.Any(i => Matches(i, text) && entry.AllowsAtLeast(i))))) return true;
        }

        return false;
    }

    /// <summary>
    /// The game hour each buyer was cut off from its errand (a fight, sleep, hunger, another order): cleared when it starts again; one cut off for
    /// longer than <see cref="SalesSystem.InterruptLimit"/> is stopped.
    /// </summary>
    readonly Dictionary<CharacterId, double> _cutAt = [];

    void Wake(World world)
    {
        double hours = world.GameHours;
        foreach (var (cut, since) in _cutAt.ToList())
        {
            if (_errands.ContainsKey(cut) || !world.Characters.TryResolveNext(cut, out _))
            {
                _cutAt.Remove(cut);
                continue;
            }

            if (hours - since <= SalesSystem.InterruptLimit) continue;

            _cutAt.Remove(cut);
            Halt(world, cut, $"cut off from its errand for more than {SalesSystem.InterruptLimit:0} h (fighting or another order); stopped", SalesSystem.FaultRetry);
        }

        // the shops that restocked since the last look (all of them when more restocked than were kept)
        var restocked = Restocks.Since(ref _restocksSeen, out bool lost);
        List<Shop>? fresh = null;
        if (restocked.Count > 0 || lost)
        {
            fresh = [];
            foreach (var squad in world.Squads.All)
            {
                if (squad.Shop is { } shop && (lost || restocked.Contains(shop))) fresh.Add(shop);
            }
        }

        // a rest that is over is dropped (kept, it would count the buyer as resting for good, and it would be asked about every few minutes)
        foreach (var rested in _cool.Where(c => hours >= c.Value).Select(c => c.Key).ToList()) _cool.Remove(rested);

        var waiting = _why.Keys.Concat(_waiting.Keys).Concat(_cool.Keys).Concat(_fault.Keys).Distinct().ToList();
        foreach (var gone in _pokeAt.Keys.Except(waiting).ToList()) _pokeAt.Remove(gone);
        foreach (var who in waiting)
        {
            if (_errands.ContainsKey(who)) continue;

            // a buyer that waits for a trader's stock is not asked again until a shop that restocked holds what it wants (or the slow look is due)
            bool broke = !_cool.ContainsKey(who) && !_fault.ContainsKey(who) && _waiting.TryGetValue(who, out var wait) && wait.Block.Item is "trader stock" or "traders to buy from";
            bool woken = broke && fresh is not null && Wanted(world, who, fresh);
            if (woken) _waiting.Remove(who);

            if (!woken)
            {
                if (!_pokeAt.TryGetValue(who, out double at))
                {
                    _pokeAt[who] = hours + EmptyCheck;
                    continue;
                }

                if (hours < at) continue;
            }

            _pokeAt[who] = broke && !woken ? Math.Max(hours + EmptyCheck, _waiting[who].Until) : hours + EmptyCheck;
            if (world.Characters.TryResolveNext(who, out int slot) && world.Characters.Cold(slot) is { } cold) DecisionSystem.Request(cold);
        }
    }

    bool _unmarked;

    /// <summary>
    /// The serial step: each errand whose character left its row is dropped; an arrived one works; finished work moves on.
    /// </summary>
    public void SlowWorld(World world)
    {
        Latest = this;
        foreach (var (who, text) in _say) Chatter.Say(world, who, text);
        _say.Clear();
        if (world.Tick % StepEveryTicks != 0) return;
        if (!_unmarked)
        {
            _unmarked = true;
            if (Load.Unmark(world) is > 0 and var cleared) log($"took old marks off {cleared} item stacks, so they stack again");
        }

        RefreshInspected(world);
        if (world.Tick % 60 == 0)
        {
            Report = Describe(world);
            Items = PublishedItems(world);
            TradeStats.Sample(world.GameHours);
            Stats = PublishedStats(world);
            Wake(world);
        }

        foreach (var (who, errand) in _errands.ToList())
        {
            bool resolved = world.Characters.TryResolveNext(who, out int slot);
            if (!resolved || !OnRow(world, slot))
            {
                Holds.ReleaseAll(world, who);
                _errands.Remove(who);
                if (resolved) _cutAt.TryAdd(who, world.GameHours);
                continue;
            }

            if (world.Characters.Cold(slot) is { } sold && (sold.Orders & CharacterOrders.Jobs) == 0)
            {
                // the jobs switch is off: the chooser will not start the job, and an errand already under way ends here as well
                Holds.ReleaseAll(world, who);
                _errands.Remove(who);
                TaskStart.Stand(world.Characters, slot);
                DecisionSystem.Request(sold);
                continue;
            }

            StepOne(world, slot, who, errand);
        }
    }

    #region Chooser

    /// <summary>
    /// Runs while the character works this job's errand; else whether there is something to buy and a trader to buy it from.
    /// </summary>
    public DecisionCheck CanRun(World world, int slot, int k)
    {
        if (JobAt(world, slot, k) is not { Site: { } site } job || job.Type != BuyJob.Type) return DecisionCheck.No(null);

        var who = world.Characters.IdOf(slot);
        if (_errands.TryGetValue(who, out var errand) && errand.Job == k) return DecisionCheck.Runs;
        if (_cool.TryGetValue(who, out double until) && world.GameHours < until) return Blocked(new("resting before the next trip", null));

        if (_fault.TryGetValue(who, out var fault))
        {
            if (ConfigOf(world, who).Serialize() == fault.Config && world.GameHours < fault.Retry) return Blocked(new(fault.Text, "trip time"));

            _fault.Remove(who);
            _strikes.Remove(who);
            _why.Remove(who);
        }

        if (_waiting.TryGetValue(who, out var wait))
        {
            if (world.GameHours < wait.Until) return Blocked(wait.Block);
            _waiting.Remove(who);
        }

        var missing = Missing(world, slot, site, k);
        if (missing is not null && missing.Value.Item is "trader stock" or "traders to buy from")
            _waiting[who] = (world.GameHours + SalesSystem.SlowLook, missing.Value);
        else if (missing is not null && missing.Value.Item is not null)
            _waiting[who] = (world.GameHours + EmptyCheck, missing.Value);

        if (missing is null)
        {
            if (_why.Remove(who))
            {
                log($"buyer {who.Slot}: can run now");
                _say.Add((who, "Buyer: ready."));
            }

            return DecisionCheck.Run;
        }

        if (!_why.TryGetValue(who, out string? last) || last != missing.Value.Text)
        {
            _why[who] = missing.Value.Text;
            log($"buyer {who.Slot} waits: {missing.Value.Text}");
            _say.Add((who, "Buyer waits: " + missing.Value.Text));
        }

        return Blocked(missing.Value);
    }

    /// <summary>
    /// Plans the job's errand and walks to its first stop; an errand under way for it goes on.
    /// </summary>
    public void Start(World world, int slot, int k)
    {
        var who = world.Characters.IdOf(slot);
        if (_errands.TryGetValue(who, out var current) && current.Job == k)
        {
            Walk(world, slot, current);
            return;
        }

        if (JobAt(world, slot, k) is not { Site: { } site } || world.Characters.Cold(slot)?.Inventory is null) return;

        string text = Pick(world, slot, site);
        string? next = Carrying(world, slot, k) ? NextPlace(world, slot, k, out _) : null;
        bool carrying = next is not null;
        string place = next ?? Spill(world, slot, DestinationOf(world, text, site));
        var errand = new BuyErrand(k, place) { Text = text, Fetched = carrying, Base = world.Characters.Next[slot].Position };
        if (!errand.Fetched && !PickTrader(world, slot, errand) && !EnterDoor(world, slot, errand)) return;

        if (!errand.Fetched && !errand.Door && StopPoint(world, errand) is { } first) errand.Long = ConfigOf(world, who).KeepGoing && Flat(world.Characters.Next[slot].Position, first) > LongTrip;

        if (!errand.Fetched && !errand.Door)
        {
            var key = (who, errand.Trader);
            var tries = _tries.TryGetValue(key, out var seen) && world.GameHours - seen.Hour < 3 ? (seen.Count + 1, world.GameHours) : (1, world.GameHours);
            _tries[key] = tries;
            if (tries.Item1 >= MaxTries)
            {
                // the game keeps dropping the walk (no path): leave this trader alone for a while and try another
                _tries.Remove(key);
                _unreach[key] = world.GameHours + 6;
                var bad = errand.Trader;
                Notice.Post(world, $"{world.Characters.NameOf(who)} cannot find a way to the trader");
                _say.Add((who, "No path to the trader."));
                log($"buyer {who.Slot} found no path to its trader {MaxTries} times; skipping him for a while");
                if (!PickTrader(world, slot, errand) || errand.Trader == bad)
                {
                    _cool[who] = world.GameHours + EmptyCheck;
                    return;
                }
            }
        }

        _errands[who] = errand;
        _cutAt.Remove(who);
        log($"buyer {who.Slot} starts: {(errand.Fetched ? "to the storage" : "to the trader")}");
        Walk(world, slot, errand);
    }

    /// <summary>
    /// The job can no longer run: its errand ends.
    /// </summary>
    public void Stop(World world, int slot, int k)
    {
        var who = world.Characters.IdOf(slot);
        if (!_errands.TryGetValue(who, out var errand) || errand.Job != k) return;

        Holds.ReleaseAll(world, who);
        _errands.Remove(who);
        TaskStart.Stand(world.Characters, slot);
    }

    #endregion

    #region Errands

    /// <summary>
    /// One errand: work on arrival, move on when the work is done.
    /// </summary>
    void StepOne(World world, int slot, CharacterId who, BuyErrand errand)
    {
        if (errand.Door)
        {
            WaitAtDoor(world, slot, who, errand);
            return;
        }

        if (StopPoint(world, errand) is not { } point)
        {
            if (!errand.Fetched && !errand.Home && !errand.Retreat)
            {
                string gone = "the trader is dead, gone or no longer loaded";
                Halt(world, who, gone, SalesSystem.FaultRetry);
                errand.Halted = gone;
            }

            GoHome(world, slot, who, errand, 0);
            return;
        }

        if (!errand.Fetched && !errand.Home && !errand.Retreat && !errand.Long) HoldTrader(world, slot, who, errand.Trader);

        // the trader closed, left or ran out of money on the way: switch to another one the buyer's settings allow
        if (!errand.Fetched && !errand.Long && world.GameHours >= errand.NextCheck && (errand.NextCheck = world.GameHours + SalesSystem.TraderCheck) >= 0
            && world.Characters.TryResolveNext(errand.Trader, out int traderSlot) && !Pays(world, traderSlot, errand.Text, slot))
        {
            errand.WorkUntil = double.NaN;
            var closed = errand.Trader;
            if (PickTrader(world, slot, errand) && errand.Trader != closed)
            {
                _say.Add((who, "Trader is closed or sold out. Trying another."));
                log($"buyer {who.Slot} switches trader (the old one is closed or sold out)");
                errand.Leg = -1;
                Walk(world, slot, errand);
                return;
            }

            if (EnterDoor(world, slot, errand))
            {
                log($"buyer {who.Slot} waits outside {world.Characters.NameOf(errand.Trader)}'s shop (closed)");
                Walk(world, slot, errand);
                return;
            }

            GoHome(world, slot, who, errand, EmptyCheck);
            return;
        }

        int leg = (errand.Home ? 2 : 0) + (errand.Fetched ? 1 : 0);
        if (leg != errand.Leg)
        {
            errand.Leg = leg;
            errand.StuckSince = double.NaN;
            errand.Origin = point;
            errand.StartDist = errand.BestDist = Flat(world.Characters.Next[slot].Position, point);
            var legConfig = ConfigOf(world, who);
            errand.LegUntil = legConfig.TripOn ? world.GameHours + legConfig.Trip : double.PositiveInfinity;
        }

        if (double.IsNaN(errand.WorkUntil))
        {
            float reach = errand.Fetched ? BuildingReach : TraderReach;
            ref readonly var hot = ref world.Characters.Next[slot];
            bool walking = hot.Task == (byte)CharacterTask.GoTo;
            if (walking || Flat(hot.Position, point) > reach)
            {
                // too far away: the estimate stays over the trip time limit, so the trip ends now and this trader counts as not available
                if (errand.Slow >= Reach.Samples && !errand.Fetched && !errand.Home && !errand.Retreat)
                {
                    var distant = errand.Trader;
                    string place = world.Characters.NameOf(distant);
                    float away = Flat(hot.Position, point);
                    double limit = ConfigOf(world, who).Trip;
                    Reach.Bar(world, who, distant, limit, away);
                    TradeLog.Add(world.Characters.NameOf(who), "Buyer", "STOPPED", $"{place} is not available: too far away, it would take too long (about {TradeStats.Span(errand.Need)}, the limit is {limit:0.##} h)");
                    log($"buyer {who.Slot} breaks off: {place} is too far away, {TradeStats.Span(errand.Need)} for a limit of {limit:0.##} h");
                    errand.Slow = 0;
                    if (PickTrader(world, slot, errand) && errand.Trader != distant)
                    {
                        errand.Leg = -1;
                        Walk(world, slot, errand);
                        return;
                    }

                    // hardly under way: just stop; well out already: back to the storage, not left standing in the wild
                    if (Flat(hot.Position, errand.Base) < away * 0.25f) Finish(world, slot, who, 0);
                    else GoHome(world, slot, who, errand, 0);
                    return;
                }

                // a stop that cannot be pathed to (the game logs "no path found" and drops the move): standing still for a while gives it up
                if (double.IsNaN(errand.StuckSince) || Flat(hot.Position, errand.StuckAt) > 10)
                {
                    errand.StuckAt = hot.Position;
                    errand.StuckSince = world.GameHours;
                }
                else if (world.GameHours - errand.StuckSince > SalesSystem.NoPathHours)
                {
                    errand.StuckSince = double.NaN;
                    errand.WorkUntil = double.NaN;
                    string mine = world.Characters.NameOf(who);
                    if (!errand.Fetched && !errand.Home)
                    {
                        var unreachable = errand.Trader;
                        string unreachableName = world.Characters.NameOf(unreachable);
                        _unreach[(who, unreachable)] = world.GameHours + 2;
                        TradeLog.Add(mine, "Buyer", "STOPPED", $"no path to {unreachableName}; not going to him for 2 h");
                        log($"buyer {who.Slot} cannot path to its trader {unreachableName}");
                        if (PickTrader(world, slot, errand) && errand.Trader != unreachable)
                        {
                            errand.Leg = -1;
                            Walk(world, slot, errand);
                            return;
                        }

                        GoHome(world, slot, who, errand, ChaseRest);
                        return;
                    }

                    if (errand.Retreat)
                    {
                        Finish(world, slot, who, 0);
                        return;
                    }

                    if (errand.Home)
                    {
                        // no way home: back to the trader's city, which is safer than standing outside
                        Retreat(world, slot, who, errand, world.Characters.TryResolveNext(errand.Trader, out int lastTrader) ? world.Characters.Next[lastTrader].Position : null, "no path to the storage; went back near the trader", ChaseRest);
                        return;
                    }

                    Retreat(world, slot, who, errand, errand.Base, "no path to the storage; went back to where the trip began", ChaseRest);
                    return;
                }

                // a trader who is moving away (the distance grows well past the closest it has been) is not chased
                if (!errand.Fetched && !errand.Home)
                {
                    float now = Flat(hot.Position, point);
                    if (now < errand.BestDist) errand.BestDist = now;
                    else if (now > errand.BestDist + SalesSystem.MovingMargin && now > errand.StartDist)
                    {
                        string mover = world.Characters.NameOf(errand.Trader);
                        _unreach[(who, errand.Trader)] = world.GameHours + 2;
                        TradeLog.Add(world.Characters.NameOf(who), "Buyer", "STOPPED", $"{mover} is moving away; not chasing him for 2 h");
                        log($"buyer {who.Slot} stopped chasing {mover} (moving away)");
                        var chased = errand.Trader;
                        if (PickTrader(world, slot, errand) && errand.Trader != chased)
                        {
                            errand.Leg = -1;
                            Walk(world, slot, errand);
                            return;
                        }

                        GoHome(world, slot, who, errand, ChaseRest);
                        return;
                    }
                }

                if (!errand.Fetched && !errand.Home && Flat(errand.Origin, point) > ChaseLimit)
                {
                    Notice.Post(world, $"{world.Characters.NameOf(who)} stopped chasing a trader who keeps walking away");
                    _say.Add((who, "He keeps walking off. Going home."));
                    log($"buyer {who.Slot} stopped chasing its trader");
                    _unreach[(who, errand.Trader)] = world.GameHours + 2;
                    TradeLog.Add(world.Characters.NameOf(who), "Buyer", "STOPPED", $"{world.Characters.NameOf(errand.Trader)} keeps walking away; going home, not chasing him for 2 h");
                    GoHome(world, slot, who, errand, ChaseRest);
                    return;
                }

                if (world.GameHours > errand.LegUntil)
                {
                    bool failed = !errand.Home && Strike(world, who, !errand.Fetched ? errand.Trader.ToString() : "storage");
                    if (failed)
                    {
                        Fail(world, who, ConfigOf(world, who).Trip, !errand.Fetched ? $"The trip to {world.Characters.NameOf(errand.Trader)}" : "The trip to the storage");
                        errand.Halted = _fault[who].Text;
                    }
                    else Notice.Post(world, $"{world.Characters.NameOf(who)} gave up a trip that took too long");
                    _say.Add((who, "Too far. Giving up this trip."));
                    log($"buyer {who.Slot} gave up its trip (leg {errand.Leg})");
                    if (errand.Fetched && !errand.Home && failed) Retreat(world, slot, who, errand, errand.Base, null, ChaseRest);
                    else if (errand.Fetched) Finish(world, slot, who, Cooldown);
                    else GoHome(world, slot, who, errand, Math.Max(Cooldown, SalesSystem.SlowLook));
                    return;
                }

                // a shopkeeper stands behind a counter the walk cannot reach: standing still near enough is there
                if (!walking || Flat(errand.Walked, point) > 80) Walk(world, slot, errand);
                return;
            }

            errand.StuckSince = double.NaN;
            if (errand.Home)
            {
                Finish(world, slot, who, errand.Rest);
                return;
            }

            _strikes.Remove(who);
            errand.WorkUntil = world.GameHours + Handling;
            Work(world, slot, errand);
        }

        if (world.GameHours < errand.WorkUntil) return;

        errand.WorkUntil = double.NaN;
        if (!errand.Fetched)
        {
            bool got = Buy(world, slot, errand.Trader, errand.Text, errand.Site) > 0;
            Holds.Release(world, errand.Trader, who);
            string? to = NextPlace(world, slot, errand.Job, out _);
            if (got && to is null)
            {
                // all of it is for a job above this one: it stays in the pack for that job
                _tries.Remove((who, errand.Trader));
                s_nothing.Remove((who, errand.Trader));
                _fruitless.Remove(who);
                Finish(world, slot, who, 0);
                return;
            }

            if (to is not null)
            {
                errand.Site = to;
                _tries.Remove((who, errand.Trader));
                s_nothing.Remove((who, errand.Trader));
                _fruitless.Remove(who);
                errand.Fetched = true;
                Walk(world, slot, errand);
                return;
            }

            // nothing could be bought here: try the next trader that stocks it (the trip's time limit still counts)
            var previous = errand.Trader;
            errand.Empty = true;
            NoteNothing(world, slot, who, previous);
            TradeLog.Add(world.Characters.NameOf(who), "Buyer", "WAITING", $"{world.Characters.NameOf(previous)} had nothing to buy (closed, sold out or not for sale to you); not buying from him again until his stock changes; trying another or going home");
            int most = ConfigOf(world, who).MaxTraders;
            if ((most == 0 || errand.Visited < most) && PickTrader(world, slot, errand) && errand.Trader != previous)
            {
                _say.Add((who, "Nothing to buy here. Trying another trader."));
                log($"buyer {who.Slot} moves on to another trader");
                Walk(world, slot, errand);
                return;
            }

            GoHome(world, slot, who, errand, Cooldown);
            return;
        }

        int put = Deposit(world, slot, errand.Job, errand.Site);
        bool rest = Cargo(world, slot, errand.Job).Any(c => PlaceFor(world, slot, errand.Job, c.Item) == errand.Site && Takes(world, errand.Site, c.Item));
        if (rest && ConfigOf(world, who).Overflow)
        {
            // what did not fit goes to the next storage in reach: this one is marked full until it is looked at again
            _full[errand.Site] = world.GameHours + EmptyCheck;
            if (OverflowOf(world, slot, errand.Site) is { } next)
            {
                log($"buyer {who.Slot}: storage {errand.Site} is full, goes on to {next}");
                errand.Site = next;
                errand.Leg = -1;
                Walk(world, slot, errand);
                return;
            }
        }

        if (rest && put == 0)
        {
            _full[errand.Site] = world.GameHours + EmptyCheck;
            if (_told.Add(errand.Site))
            {
                Notice.Post(world, $"{world.Characters.NameOf(who)}: the storage is full");
                _say.Add((who, "Storage is full."));
            }

            // no cooldown: the job shows red (storage space) until the full mark runs out, then looks again
            Finish(world, slot, who, 0);
            return;
        }

        _full.Remove(errand.Site);
        _told.Remove(errand.Site);
        Finish(world, slot, who, 0);
    }

    /// <summary>
    /// The chosen trader to wait outside of: when "use the nearest trader" is off and the chosen trader's shop is only closed, in a town other than the
    /// storage's, the buyer walks there and waits at the door instead of going home. Null otherwise.
    /// </summary>
    CharacterId? DoorTrader(World world, int slot, string site)
    {
        var table = world.Characters;
        var me = table.IdOf(slot);
        var config = ConfigOf(world, me);
        if (config.Trader == 0 || config.Nearest) return null;

        var chosen = world.LastingIds.Find(new LastingId(config.Trader));
        if (chosen.IsNone || !table.TryResolveNext(chosen, out int t)) return null;

        // no walk to wait at a door that cannot be reached inside the time limit either
        return DoorOk(world, t, slot, site) && !Late(world, me, t, table.Next[slot].Position, config) ? chosen : null;
    }

    /// <summary>
    /// Whether the shopkeeper at <paramref name="t"/> is worth waiting outside of: closed only, safe, not walked off from, in a town, and not in the
    /// storage's own town.
    /// </summary>
    bool DoorOk(World world, int t, int me, string site)
    {
        var table = world.Characters;
        if (Merchants.MoneyOf(world, me) < MinMoney) return false;
        if (table.Cold(t) is not { IsPlayer: false } cold || !table.Next[t].Alive || TradeSystem.ShopOf(world, cold) is null) return false;
        if (SalesSystem.DialogueOf(world) is not { } dialogue || SalesSystem.CanTrade(world, dialogue, t)) return false;
        if (_unreach.TryGetValue((table.IdOf(me), table.IdOf(t)), out double until) && world.GameHours < until) return false;
        if (Danger.Reason(world, t, me) is not null) return false;

        string there = SalesSystem.TownOf(world, table.Next[t].Position).Id;
        if (there.Length == 0) return false;

        var home = world.Buildings.Find(site)?.Position;
        return home is not { } at || SalesSystem.TownOf(world, at).Id != there;
    }

    /// <summary>
    /// Switches the errand to waiting outside its (closed) chosen trader's shop; false when that is not allowed.
    /// </summary>
    bool EnterDoor(World world, int slot, BuyErrand errand)
    {
        if (errand.Fetched || errand.Home || DoorTrader(world, slot, errand.Site) is not { } id || !world.Characters.TryResolveNext(id, out int t)) return false;

        errand.Trader = id;
        errand.Door = true;
        errand.Spot = SalesSystem.DoorSpot(world, t, world.Characters.Next[slot].Position);
        errand.Standing = false;
        errand.DoorSince = world.GameHours;
        errand.DoorUntil = SalesSystem.ExpectedOpen(world.GameHours) + SalesSystem.DoorGrace;
        errand.StuckSince = double.NaN;
        errand.Leg = -1;
        errand.WorkUntil = double.NaN;
        errand.NextCheck = world.GameHours + SalesSystem.TraderCheck;
        return true;
    }

    /// <summary>
    /// One step of a buyer waiting outside a closed shop: walks to the spot, stands there, and every few game minutes looks whether the shop is open
    /// (then it goes in as on any trip) or no longer worth waiting for (then home).
    /// </summary>
    void WaitAtDoor(World world, int slot, CharacterId who, BuyErrand errand)
    {
        var table = world.Characters;
        if (world.GameHours >= errand.NextCheck)
        {
            errand.NextCheck = world.GameHours + SalesSystem.TraderCheck;
            if (!table.TryResolveNext(errand.Trader, out int t) || !table.Next[t].Alive)
            {
                string gone = "the trader is dead, gone or no longer loaded";
                Halt(world, who, gone, SalesSystem.FaultRetry);
                errand.Halted = gone;
                errand.Door = false;
                GoHome(world, slot, who, errand, EmptyCheck);
                return;
            }

            if (Pays(world, t, errand.Text, slot))
            {
                errand.Door = false;
                errand.Leg = -1;
                errand.WorkUntil = double.NaN;
                _say.Add((who, "Shop is open."));
                Walk(world, slot, errand);
                return;
            }

            if (!DoorOk(world, t, slot, errand.Site))
            {
                errand.Door = false;
                GoHome(world, slot, who, errand, EmptyCheck);
                return;
            }

            if (world.GameHours > errand.DoorUntil)
            {
                var shut = errand.Trader;
                string shop = table.NameOf(shut);
                _unreach[(who, shut)] = world.GameHours + SalesSystem.DoorRest;
                errand.Door = false;
                if (PickTrader(world, slot, errand) && errand.Trader != shut)
                {
                    TradeLog.Add(table.NameOf(who), "Buyer", "STOPPED", $"{shop}'s shop is still closed {SalesSystem.DoorGrace:0} h after its usual opening time; trying another trader, not him for {SalesSystem.DoorRest:0} h");
                    errand.Leg = -1;
                    Walk(world, slot, errand);
                    return;
                }

                string reason = $"{shop}'s shop is still closed {SalesSystem.DoorGrace:0} h after its usual opening time (about 6:15), so he may be dead or gone; not trying him for {SalesSystem.DoorRest:0} h";
                Halt(world, who, reason, SalesSystem.FaultRetry);
                errand.Halted = reason;
                GoHome(world, slot, who, errand, EmptyCheck);
                return;
            }
        }

        ref readonly var hot = ref table.Next[slot];
        bool walking = hot.Task == (byte)CharacterTask.GoTo;
        if (Flat(hot.Position, errand.Spot) > SalesSystem.DoorReach)
        {
            errand.Standing = false;
            if (double.IsNaN(errand.StuckSince) || Flat(hot.Position, errand.StuckAt) > 10)
            {
                errand.StuckAt = hot.Position;
                errand.StuckSince = world.GameHours;
            }
            else if (world.GameHours - errand.StuckSince > SalesSystem.NoPathHours)
            {
                errand.StuckSince = double.NaN;
                string shop = table.NameOf(errand.Trader);
                _unreach[(who, errand.Trader)] = world.GameHours + 2;
                TradeLog.Add(table.NameOf(who), "Buyer", "STOPPED", $"no path to {shop}'s door; not going there for 2 h");
                log($"buyer {who.Slot} cannot path to the door of {shop}");
                errand.Door = false;
                GoHome(world, slot, who, errand, ChaseRest);
                return;
            }

            if (!walking || Flat(errand.Walked, errand.Spot) > 80) Walk(world, slot, errand);
            return;
        }

        errand.StuckSince = double.NaN;
        if (errand.Standing) return;

        errand.Standing = true;
        Work(world, slot, errand);
    }

    /// <summary>
    /// Where the errand is going: its trader before the goods are bought, then its storage; null when either is gone.
    /// </summary>
    static Vector3? StopPoint(World world, BuyErrand errand)
    {
        if (errand.Fetched) return world.Buildings.Find(errand.Site)?.Position;
        if (errand.Retreat) return errand.RetreatTo;
        if (errand.Door) return errand.Spot;

        return world.Characters.TryResolveNext(errand.Trader, out int t) ? world.Characters.Next[t].Position : null;
    }

    /// <summary>
    /// Puts every unit the buyer bought and carries into the storage, as far as it has room.
    /// </summary>
    int Deposit(World world, int slot, int k, string site)
    {
        if (world.Machines.Find(site)?.Storage is not { } grid || world.Characters.Cold(slot)?.Inventory is null) return 0;

        // marks of earlier versions keep the storage's stacks apart from new goods
        foreach (var item in grid.Items) Load.Clean(item);

        // the units may lie in the worn bag, so each is moved from the inventory that holds it
        var who = world.Characters.IdOf(slot);
        int moved = 0, left = 0;
        string? refused = null;
        foreach (var (owner, item, units) in Cargo(world, slot, k).Where(c => PlaceFor(world, slot, k, c.Item) == site && Takes(world, site, c.Item)))
        {
            int got = InventoryCommands.MoveUnits(owner, item, units, grid);
            Load.Bought.Add(world, who, item, -got);
            moved += got;
            left += units - got;
            if (got < units) refused ??= item.ShownName();
        }

        if (moved > 0) world.Machines.Touch();
        if (left > 0)
            log($"buyer {who.Slot}: storage {site} had no room for {left} units ({refused}); it holds {string.Join(", ", grid.Items.Take(6).Select(i => $"{i.Quantity} {i.ShownName()}{(i.StolenFrom >= 0 ? " (stolen, stacks apart)" : "")}"))}");
        return moved;
    }

    /// <summary>
    /// Whether the storage takes such an item: a resource storage takes only its own kind.
    /// </summary>
    static bool Takes(World world, string site, ItemInstance item) =>
        world.Machines.Find(site) is { Storage: not null } machine && machine.Data.TakesByHand(item.Record, item.Type);

    /// <summary>
    /// The storage a carried item goes to: the one of the list entry that covers it, else the job's (or the overflow storage of that one).
    /// </summary>
    string PlaceFor(World world, int slot, int k, ItemInstance item)
    {
        string entry = Entries(ItemOf(world, world.Characters.IdOf(slot))).FirstOrDefault(e => Matches(item, e)) ?? "";
        return Spill(world, slot, DestinationOf(world, entry, JobAt(world, slot, k)?.Site ?? ""));
    }

    /// <summary>
    /// Where the buyer takes its carried goods next; null, with <paramref name="why"/>, when no storage takes any of them now.
    /// </summary>
    string? NextPlace(World world, int slot, int k, out string why)
    {
        why = "the storage is full";
        foreach (var (_, item, _) in Cargo(world, slot, k))
        {
            string place = PlaceFor(world, slot, k, item);
            if (!Takes(world, place, item)) why = WrongStorage(item.ShownName());
            else if (!IsFull(world, place)) return place;
        }

        return null;
    }

    static string WrongStorage(string goods) => $"the storage does not take {goods}: pick one that does with ... beside it in the buyer's list";

    /// <summary>
    /// Buys every matching item the trader stocks at the market's unit price, as far as the player's money, the buyer's room and the entry's
    /// stock level go; the units bought. They are counted (see <see cref="Load"/>), so only as many are put into the storage.
    /// </summary>
    int Buy(World world, int slot, CharacterId trader, string text, string site)
    {
        var table = world.Characters;
        if (table.Cold(slot) is not { Inventory: { } carried } buyer) return 0;
        if (!table.TryResolveNext(trader, out int t) || table.Cold(t) is not { } theirs) return 0;
        if (TradeSystem.ShopOf(world, theirs) is not { } shop || world.Squads.Find(theirs.SquadId) is not { } squad) return 0;
        if (SalesSystem.DialogueOf(world) is { } talks && !SalesSystem.CanTrade(world, talks, t)) return 0;
        if (world.Systems.OfType<TradeSystem>().FirstOrDefault() is not { } trade) return 0;

        var market = trade.Market(world);
        var entry = SellEntry.Cached(text);
        int room = int.MaxValue;
        if (entry.Keep > 0 && world.Machines.Find(site)?.Storage is { } grid)
        {
            int held = grid.Items.Where(i => Matches(i, text)).Sum(i => i.Quantity) + Load.Bought.Of(world, slot).Where(c => Matches(c.Item, text)).Sum(c => c.Units);
            room = Math.Max(0, entry.Keep - held);
        }

        long total = 0;
        int count = 0;
        foreach (var box in StockOf(world, shop).ToList())
        {
            foreach (var item in box.Items.Where(i => Matches(i, text) && entry.AllowsAtLeast(i) && Takes(world, site, i)).ToList())
            {
                if (room <= 0) break;

                int unit = market.UnitPrice(item, false, shop.Terms, squad.Faction);
                if (unit <= 0) continue;

                int units = (int)Math.Min(Math.Min(item.Quantity, room), Merchants.MoneyOf(world, buyer) / unit);
                if (units <= 0) continue;

                Load.Clean(item);
                int moved = InventoryCommands.MoveUnits(box, item, units, carried);
                if (moved <= 0) continue;

                Load.Bought.Add(world, table.IdOf(slot), item, moved);
                long price = (long)unit * moved;
                Merchants.AddMoney(world, buyer, -price);
                squad.Money += price;
                TradeJobsApi.Notify(world, trader, table.IdOf(slot), item.ShownName(), moved, price, true);
                total += price;
                count += moved;
                room -= moved;
            }
        }

        var who = table.IdOf(slot);
        if (count > 0) _loadCost[who] = total;
        if (count > 0) _totals[who] = (_totals.GetValueOrDefault(who).Cats + total, _totals.GetValueOrDefault(who).Items + count);
        log($"buyer {who.Slot} bought {count} for {total}");
        Chatter.Say(world, who, count > 0 ? $"Bought {count} for {total} cats." : "Nothing to buy here.");
        return count;
    }

    /// <summary>
    /// The inventories that hold a shop's stock: its own stock for a squad's shop, its registered stock containers for a building's.
    /// </summary>
    static IEnumerable<Inventory> StockOf(World world, Shop shop)
    {
        if (shop.Building is null)
        {
            yield return shop.Stock;
            yield break;
        }

        foreach (string id in shop.Containers)
        {
            if (world.Fixtures.Find(id) is { Contents: { } box }) yield return box;
        }
    }

    /// <summary>
    /// The goods the buyer carries and is to put away (see <see cref="Load.PutAway"/>).
    /// </summary>
    static List<(Inventory Owner, ItemInstance Item, int Units)> Cargo(World world, int slot, int k)
    {
        var entries = Entries(ItemOf(world, world.Characters.IdOf(slot)));
        return Load.PutAway(world, slot, k, item => entries.Any(e => Matches(item, e)));
    }

    /// <summary>
    /// Whether the buyer carries goods it is to put away.
    /// </summary>
    static bool Carrying(World world, int slot, int k) => Cargo(world, slot, k).Count > 0;

    /// <summary>
    /// Ends an errand: the buyer stands, waits <paramref name="cooldown"/> game hours, and the chooser picks its next job (this one again when
    /// there is more to buy).
    /// </summary>
    void Finish(World world, int slot, CharacterId who, double cooldown)
    {
        Holds.ReleaseAll(world, who);
        _errands.TryGetValue(who, out var ended);
        _errands.Remove(who);
        _cutAt.Remove(who);
        _cool[who] = world.GameHours + cooldown;
        if (ended is { Empty: true }) CountTrip(world, who);
        TaskStart.Stand(world.Characters, slot);
        if (world.Characters.Cold(slot) is { } cold) DecisionSystem.Request(cold);
    }

    /// <summary>
    /// A trip that reached a trader and bought nothing counts; two in a row (whatever the reason) stop the buyer until a trader's shop restocks (at
    /// most a game day), so no combination of traders can make it walk the same round forever. Any purchase clears the count.
    /// </summary>
    void CountTrip(World world, CharacterId who)
    {
        int count = _fruitless.GetValueOrDefault(who) + 1;
        _fruitless[who] = count;
        if (count < 2) return;

        string text = "bought nothing on the last trips; waits for a trader's shop to restock";
        _waiting[who] = (world.GameHours + 24, new Block(text, ConfigOf(world, who).Trader == 0 ? "traders to buy from" : "trader stock"));
        log($"buyer {who.Slot}: {text}");
    }

    /// <summary>
    /// Counts a trip that ran out of time; true when the same trip, with the same settings, ran out of time twice in a row.
    /// </summary>
    bool Strike(World world, CharacterId who, string leg)
    {
        string key = ConfigOf(world, who).Serialize() + "|" + leg;
        int count = _strikes.TryGetValue(who, out var seen) && seen.Key == key ? seen.Count + 1 : 1;
        _strikes[who] = (key, count);
        return count >= 2;
    }

    /// <summary>
    /// Stops the job after a trip that will always fail with these settings: tells the player why, and keeps the job blocked until the settings change.
    /// </summary>
    void Fail(World world, CharacterId who, double limit, string trip)
    {
        string text = $"{trip} is not available: too far away, it took longer than the {limit:0.##} h trip time limit. Choose a closer trader, or raise or turn off the limit. Trying again in {SalesSystem.FaultRetry:0} h.";
        _fault[who] = (ConfigOf(world, who).Serialize(), text, world.GameHours + SalesSystem.FaultRetry);
        Notice.Post(world, $"{world.Characters.NameOf(who)} (buyer): {text}");
        log($"buyer {who.Slot} stopped: {text}");
    }

    /// <summary>
    /// Stops the job with a reason shown as STOPPED in the panel (and kept for <paramref name="hours"/> game hours).
    /// </summary>
    /// <summary>
    /// Keeps the trader standing while the buyer is near enough to deal with him (see <see cref="Holds"/>).
    /// </summary>
    static void HoldTrader(World world, int slot, CharacterId who, CharacterId trader)
    {
        var table = world.Characters;
        if (trader.IsNone || !table.TryResolveNext(trader, out int t)) return;

        if (Flat(table.Next[slot].Position, table.Next[t].Position) <= Holds.Range) Holds.Hold(world, trader, who);
    }

    void Halt(World world, CharacterId who, string text, double hours)
    {
        _fault[who] = (ConfigOf(world, who).Serialize(), text, world.GameHours + hours);
        Notice.Post(world, $"{world.Characters.NameOf(who)} (buyer): {text}");
        log($"buyer {who.Slot} stopped: {text}");
    }

    /// <summary>
    /// Stops the job (<see cref="Halt"/>) and walks the character to <paramref name="to"/> (the city side, not out in the open) before it rests there; one
    /// already there, or with nowhere to go, just rests.
    /// </summary>
    void Retreat(World world, int slot, CharacterId who, BuyErrand errand, Vector3? to, string? text, double rest = 0)
    {
        if (text is not null)
        {
            Halt(world, who, text, ChaseRest);
            errand.Halted = text;
        }

        if (to is not { } point || Flat(world.Characters.Next[slot].Position, point) <= BuildingReach)
        {
            Finish(world, slot, who, rest);
            return;
        }

        errand.Retreat = true;
        errand.RetreatTo = point;
        errand.Home = true;
        errand.Fetched = true;
        errand.Door = false;
        errand.WorkUntil = double.NaN;
        errand.Leg = -1;
        errand.StuckSince = double.NaN;
        errand.Rest = rest;
        Walk(world, slot, errand);
    }

    /// <summary>
    /// A trip cut short away from the storage (the trader is gone, closed, broke or too far): the character walks back to the storage and rests there
    /// for <paramref name="rest"/> game hours; one already at the storage, or whose storage is gone, just rests.
    /// </summary>
    void GoHome(World world, int slot, CharacterId who, BuyErrand errand, double rest)
    {
        errand.Rest = rest;
        var storage = world.Buildings.Find(errand.Site)?.Position;
        if (errand.Home || storage is not { } home || Flat(world.Characters.Next[slot].Position, home) <= BuildingReach)
        {
            Finish(world, slot, who, rest);
            return;
        }

        errand.Home = true;
        errand.Fetched = true;
        errand.WorkUntil = double.NaN;
        Walk(world, slot, errand);
    }

    /// <summary>
    /// Walks the buyer to its current stop on the job's row.
    /// </summary>
    static void Walk(World world, int slot, BuyErrand errand)
    {
        if (StopPoint(world, errand) is not { } point) return;

        errand.Walked = point;
        TaskStart.Start(world, slot, new TaskRequest(CharacterTask.GoTo, BuyJob.Type, TaskSource.Job) { Point = point, Job = errand.Job });
    }

    /// <summary>
    /// Stands the buyer working at its stop on the job's row.
    /// </summary>
    static void Work(World world, int slot, BuyErrand errand) =>
        TaskStart.Start(world, slot, new TaskRequest(CharacterTask.Idle, BuyJob.Type, TaskSource.Job) { Job = errand.Job });

    #endregion

    #region Reading

    /// <summary>
    /// The free cells of a storage an item can actually take (see <see cref="Space.Usable"/>), for the smallest item the storage holds.
    /// </summary>
    static int UsableFree(Inventory storage)
    {
        var (fw, fh) = Space.Footprint(storage.Items);
        return Space.Usable(storage, fw, fh);
    }

    /// <summary>
    /// Why a buyer at a storage cannot run now (no goods, no trader, an empty setting); null when it can.
    /// </summary>
    Block? Missing(World world, int slot, string site, int k)
    {
        var who = world.Characters.IdOf(slot);
        string list = ItemOf(world, who);
        if (list.Length == 0) return new("no item set (use the $ button to access the configuration)", null);
        if (world.Characters.Cold(slot)?.Inventory is null) return new("the buyer has no inventory", null);

        var machine = world.Machines.Find(site);
        if (machine?.Storage is null) return new(machine is null ? $"storage {site} not found" : "that building has no storage grid", null);
        // goods that no storage takes now stay in the pack and do not stop the rest of the list from being bought
        string stuck = "";
        if (Carrying(world, slot, k) && NextPlace(world, slot, k, out stuck) is not null) return null;

        var waits = ConfigOf(world, who).Wait;
        if (waits.BuySpaceOn)
        {
            int free = UsableFree(machine.Storage);
            if (waits.BuySpace >= SalesSettings.EmptyStorage)
            {
                if (machine.Storage.Items.Count > 0) return new("waiting for the storage to be empty", "storage space");
            }
            else if (free < waits.BuySpace) return new($"waiting for {waits.BuySpace} free slots in the storage ({free} now)", "storage space");
        }

        if (_loadCost.TryGetValue(who, out long load) && Merchants.MoneyOf(world, slot) < load)
            return new($"waiting for {load} cats, the cost of the last load", "money");

        if (waits.BuyFillOn && Pick(world, slot, site) is { Length: > 0 } pick && ChooseTrader(world, slot, pick, out _) is { } trader && Underfilled(world, slot, trader, pick) is { } gap) return gap;

        string why = "";
        var wanted = Wanted(world, slot, site, out var ruledOut);
        foreach (string entry in wanted)
        {
            if (ChooseTrader(world, slot, entry, out why) is not null) return null;
        }

        if (wanted.Count == 0) return stuck.Length > 0 ? new(stuck, "storage space") : ruledOut ?? new("the storage holds enough of everything on the list", null);
        if (DoorTrader(world, slot, site) is not null) return null;

        return new(why, ConfigOf(world, who).Trader == 0 ? "traders to buy from" : "trader stock");
    }

    /// <summary>
    /// Why the trader cannot yet fill the buyer's free inventory space (its main grid and backpack) with the entry's items the player can pay for; null when it can (an estimate by cells).
    /// </summary>
    Block? Underfilled(World world, int slot, CharacterId trader, string text)
    {
        var table = world.Characters;
        if (table.Cold(slot)?.Inventory is not { } carried) return null;
        if (!table.TryResolveNext(trader, out int t) || table.Cold(t) is not { } theirs) return null;
        if (TradeSystem.ShopOf(world, theirs) is not { } shop || world.Squads.Find(theirs.SquadId) is not { } squad) return null;
        if (world.Systems.OfType<TradeSystem>().FirstOrDefault() is not { } trade) return null;

        var market = trade.Market(world);
        var entry = SellEntry.Cached(text);
        var wanted = StockOf(world, shop).SelectMany(box => box.Items).Where(i => Matches(i, text) && entry.AllowsAtLeast(i));
        var (fw, fh) = Space.Footprint(wanted);
        int room = CarryRoom(carried, fw, fh);
        int cells = 0, cellsAny = 0;
        long money = Merchants.MoneyOf(world, slot);
        foreach (var box in StockOf(world, shop))
        {
            foreach (var item in box.Items.Where(i => Matches(i, text) && entry.AllowsAtLeast(i)))
            {
                int unit = market.UnitPrice(item, false, shop.Terms, squad.Faction);
                if (unit <= 0) continue;

                cellsAny += Cells(item);
                int units = (int)Math.Min(item.Quantity, money / unit);
                if (units <= 0) continue;

                money -= (long)unit * units;
                cells += Cells(item);
            }
        }

        if (cells >= room) return null;

        return cellsAny >= room
            ? new("waiting for enough cats to fill the inventory", "money")
            : new("waiting until the trader stocks enough to fill the inventory", "trader stock");
    }

    /// <summary>
    /// The free cells of what the buyer can carry in (an estimate): its main grid, the worn backpack and any bag it carries.
    /// </summary>
    static int CarryRoom(Inventory carried, int fw, int fh) => Space.CarryRoom(carried, fw, fh);

    /// <summary>
    /// The cells an item covers in a grid.
    /// </summary>
    static int Cells(ItemInstance item) => Math.Max(1, item.Width) * Math.Max(1, item.Height);

    /// <summary>
    /// The storage an entry's goods go to: the entry's own storage when it has one that still exists, else the storage of the buyer's job.
    /// </summary>
    static string DestinationOf(World world, string text, string site)
    {
        string own = SellEntry.Cached(text).Site;
        return own.Length > 0 && world.Machines.Find(own)?.Storage is not null && world.Buildings.Find(own) is not null ? own : site;
    }

    /// <summary>
    /// Whether a storage was found full lately (a deposit found no room in it).
    /// </summary>
    bool IsFull(World world, string site) => _full.TryGetValue(site, out double until) && world.GameHours < until;

    /// <summary>
    /// The storage the goods go to when <paramref name="site"/> is full and the buyer's overflow is on: the nearest storage of the same type, within
    /// the buyer's range and town rule, that was not found full; null when overflow is off or none is left.
    /// </summary>
    string? OverflowOf(World world, int slot, string site)
    {
        if (world.Characters.Cold(slot) is not { } cold) return null;

        var config = ConfigOf(world, world.Characters.IdOf(slot));
        if (!config.Overflow) return null;

        foreach (string other in Overflow.Near(world, cold.Faction, site, true, config.OverRange, config.OverTown))
        {
            if (!IsFull(world, other)) return other;
        }

        return null;
    }

    /// <summary>
    /// <paramref name="site"/>, or the overflow storage when it was found full and the buyer's overflow is on.
    /// </summary>
    string Spill(World world, int slot, string site) => IsFull(world, site) && OverflowOf(world, slot, site) is { } other ? other : site;

    /// <summary>
    /// The entries of the buyer's list to buy now: not those the storage holds enough of (an entry with no stock level is always wanted), nor those
    /// their storage does not take or has no room for. With none left, <paramref name="why"/> says what ruled the last one out (empty: the storage holds enough).
    /// </summary>
    List<string> Wanted(World world, int slot, string site, out Block? why)
    {
        why = null;
        var list = new List<string>();
        foreach (string text in Entries(ItemOf(world, world.Characters.IdOf(slot))))
        {
            var entry = SellEntry.Cached(text);
            string place = DestinationOf(world, text, site);
            var machine = world.Machines.Find(place);
            if (entry.Keep > 0 && machine?.Storage is { } grid && grid.Items.Where(i => Matches(i, text)).Sum(i => i.Quantity) >= entry.Keep) continue;

            if (machine is not null && !entry.IsType && TradeJobsMod.ItemRecords.TryGetValue(entry.Text, out var records) && !records.Any(r => machine.Data.TakesByHand(r.Id, r.Type)))
                why = new(WrongStorage(entry.Label), null);
            else if (IsFull(world, place) && OverflowOf(world, slot, place) is null) why = new("the storage is full", "storage space");
            else list.Add(text);
        }

        return list;
    }

    /// <summary>
    /// A reason a buyer cannot run: its text, and the items it is out of (null: another cause).
    /// </summary>
    readonly record struct Block(string Text, string? Item);

    /// <summary>
    /// The decision answer for a block: no, with the engine's stuck cause set so the jobs list shows it red with the reason on hover.
    /// </summary>
    static DecisionCheck Blocked(Block block) => StuckMark.Apply(DecisionCheck.No(block.Text), block.Item ?? block.Text);

    /// <summary>
    /// The debug row's answer: each buyer's job and why it runs or waits.
    /// </summary>
    public string Describe(World world)
    {
        var table = world.Characters;
        var lines = new List<string> { $"default item \"{SalesSettings.Current.BuyItemText}\"" };
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            if (table.Cold(slot) is not { IsPlayer: true, Jobs: { Count: > 0 } jobs } || !table.Next[slot].Alive) continue;

            for (int k = 0; k < jobs.Count; k++)
            {
                if (jobs[k].Type != BuyJob.Type || jobs[k].Site is not { } site) continue;

                var who = table.IdOf(slot);
                lines.Add($"buyer {slot} item \"{ItemOf(world, who)}\" at {site}: {Missing(world, slot, site, k)?.Text ?? "can run"}; errand {(_errands.ContainsKey(who) ? "yes" : "no")}");
            }
        }

        return lines.Count == 1 ? lines[0] + "; no buyer has the job" : string.Join("; ", lines);
    }

    /// <summary>
    /// The least money a trader must have for the buyer to go to him.
    /// </summary>
    public const long MinMoney = 20;

    /// <summary>
    /// Picks the errand's trader: the chosen one while he has money, else the nearest with money when the buyer allows it. False when there is none.
    /// </summary>
    bool PickTrader(World world, int slot, BuyErrand errand)
    {
        if (ChooseTrader(world, slot, errand.Text, out _) is not { } trader || errand.Left.Contains(trader)) return false;

        if (trader != errand.Trader)
        {
            if (!errand.Trader.IsNone) errand.Left.Add(errand.Trader);
            errand.Visited++;
        }

        errand.Trader = trader;
        return true;
    }

    /// <summary>
    /// Notes that an open trader gave the buyer nothing (see <see cref="s_nothing"/>). A closed one needs no note: a closed shop is not picked anyway.
    /// </summary>
    static void NoteNothing(World world, int slot, CharacterId who, CharacterId trader)
    {
        if (!world.Characters.TryResolveNext(trader, out int t) || !IsOpen(world, t)) return;
        if (world.Characters.Cold(t) is not { } cold || TradeSystem.ShopOf(world, cold) is not { } shop) return;

        s_nothing[(who, trader)] = (shop.Fills, Merchants.MoneyOf(world, slot));
    }

    /// <summary>
    /// The trader a buyer would buy from now: the chosen one while he stocks the item, else the nearest that does when the buyer allows it (and the nearest
    /// when none is chosen only if that is switched on); null, with <paramref name="why"/>, when there is none.
    /// </summary>
    CharacterId? ChooseTrader(World world, int slot, string text, out string why)
    {
        var found = ChooseTraderCore(world, slot, text, out why);
        var me = world.Characters.IdOf(slot);
        // only a buyer about to set out is asked about, never one on its way
        if (_errands.ContainsKey(me)) return found;

        return FarTowns.Check(world, slot, me, found, _far, ref why, log);
    }

    readonly Dictionary<CharacterId, FarTowns.Offer> _far = [];

    /// <summary>
    /// The player's answer to the far-trader offer: walk to the closer town (the normal search runs when it is there and its people are loaded), or go on.
    /// </summary>
    void FarAnswer(World world, FarAnswerCommand answer)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(answer.Who, out int slot) || table.Cold(slot) is not { IsPlayer: true } cold) return;
        if (!_far.TryGetValue(answer.Who, out var offer) || offer.State != 0) return;

        offer.State = 1;
        _waiting.Remove(answer.Who);
        _why.Remove(answer.Who);
        if (answer.Choice == 3) SalesSettings.Current.AskFarTrader = false;
        if (answer.Choice == 1)
        {
            for (int k = 0; k < (cold.Jobs?.Count ?? 0); k++)
            {
                if (JobAt(world, slot, k) is not { Site: { } site } job || job.Type != BuyJob.Type) continue;

                var errand = new BuyErrand(k, site) { Base = table.Next[slot].Position };
                _errands[answer.Who] = errand;
                log($"buyer {slot} walks to {offer.Town} to look for traders");
                Retreat(world, slot, answer.Who, errand, offer.Pos, null);
                return;
            }
        }

        DecisionSystem.Request(cold);
    }

    CharacterId? ChooseTraderCore(World world, int slot, string text, out string why)
    {
        var me = world.Characters.IdOf(slot);
        var config = ConfigOf(world, me);
        var from = world.Characters.Next[slot].Position;
        why = "";
        if (config.Trader == 0)
        {
            if (!config.Nearby)
            {
                why = "no trader chosen (use the $ button to choose one, or switch on the nearest trader there)";
                return null;
            }

            if (world.Characters.TryResolveNext(me, out int meNow)) Danger.Start(meNow);
            if (NearestTrader(world, me, from, config, TownRule(world, config, from, null), text) is { } any) return any;

            why = Diagnose(world, me, from, config, TownRule(world, config, from, null), text);
            return null;
        }

        var chosen = world.LastingIds.Find(new LastingId(config.Trader));
        if (!chosen.IsNone && world.Characters.TryResolveNext(chosen, out int t))
        {
            // the chosen trader is looked at once per recheck interval after he was found broke; in between the nearest trader is used
            if (!_skip.TryGetValue((me, text), out double until) || world.GameHours >= until)
            {
                if (Pays(world, t, text, slot) && !(_unreach.TryGetValue((me, chosen), out double barred) && world.GameHours < barred)
                    && !Late(world, me, t, from, config))
                {
                    _skip.Remove((me, text));
                    return chosen;
                }

                // a closed shop is looked at again every few game minutes so the buyer leaves as soon as it opens; a sold-out one per recheck interval
                _skip[(me, text)] = world.GameHours + EmptyCheck;
            }
        }

        string town = TownRule(world, config, from, chosen.IsNone || !world.Characters.TryResolveNext(chosen, out int c) ? null : world.Characters.Next[c].Position);
        if (config.Town == BuyerConfig.ChosenTown && !chosen.IsNone && world.Characters.TryResolveNext(chosen, out int chosenSlot)) town = Merchants.TownOf(world, chosenSlot).Id;
        if (world.Characters.TryResolveNext(me, out int meNear)) Danger.Start(meNear);
        if (config.Nearest && NearestTrader(world, me, from, config, town, text) is { } near) return near;

        bool shut = !chosen.IsNone && world.Characters.TryResolveNext(chosen, out int shutSlot) && !IsOpen(world, shutSlot);
        bool caravan = !chosen.IsNone && world.Characters.TryResolveNext(chosen, out int caravanSlot) && SalesSystem.Wanders(world, caravanSlot);
        string? unsafeWhy = !chosen.IsNone && world.Characters.TryResolveNext(chosen, out int unsafeSlot) ? Danger.Reason(world, unsafeSlot, slot) : null;
        bool gone = chosen.IsNone || !world.Characters.TryResolveNext(chosen, out _);
        bool late = !gone && !shut && world.Characters.TryResolveNext(chosen, out int lateSlot) && Late(world, me, lateSlot, from, config);
        bool dead = !gone && world.Characters.TryResolveNext(chosen, out int deadSlot) && !world.Characters.Next[deadSlot].Alive;
        why = $"{(chosen.IsNone ? "its trader" : world.Characters.NameOf(chosen))} {(dead ? "is dead, choose another trader" : gone ? "is not loaded or no longer exists, so this waits until he is" : caravan ? "is a wandering caravan, not in any town: it never stands still to be bought from" : unsafeWhy is not null ? "is unsafe: " + unsafeWhy : shut ? "is closed" : late ? "is too far away, it would take too long" : "has nothing of it to sell")}" + (config.Nearest ? " and no other open trader stocks it" : " (to try another trader meanwhile, switch on \"Chosen trader closed or lacks it: use nearest that has it\" in the $ configuration)") + (world.Characters.TryResolveNext(me, out int meSkip) && Danger.Summary(meSkip) is { } skippedNear ? $" ({skippedNear})" : "");
        return null;
    }

    /// <summary>
    /// Whether the character at <paramref name="slot"/> is a living shopkeeper whose shop is open right now.
    /// </summary>
    static bool IsOpen(World world, int slot)
    {
        var table = world.Characters;
        if (table.Cold(slot) is not { } cold || !table.Next[slot].Alive) return false;
        if (cold.IsPlayer && !Merchants.IsMerchant(world, slot)) return false;
        if (TradeSystem.ShopOf(world, cold) is null) return false;
        return SalesSystem.DialogueOf(world) is not { } dialogue || SalesSystem.CanTrade(world, dialogue, slot);
    }

    /// <summary>
    /// Whether the character at <paramref name="slot"/> is an open shopkeeper who stocks something matching <paramref name="text"/> that the player
    /// can pay for.
    /// </summary>
    static bool Pays(World world, int slot, string text, int me, int autoMod = -1)
    {
        var table = world.Characters;
        if (text.Length == 0 || Merchants.MoneyOf(world, me) < MinMoney) return false;
        if (!table.Next[slot].Alive || !SalesSystem.Fits(world, slot, me, autoMod) || table.Cold(slot) is not { } cold) return false;
        if (TradeSystem.ShopOf(world, cold) is not { } shop) return false;
        if (SalesSystem.DialogueOf(world) is { } dialogue && !SalesSystem.CanTrade(world, dialogue, slot)) return false;

        var key = (table.IdOf(me), table.IdOf(slot));
        if (s_nothing.TryGetValue(key, out var nothing))
        {
            if (shop.Fills == nothing.Fills && Merchants.MoneyOf(world, me) <= nothing.Money) return false;

            s_nothing.Remove(key);
        }

        var entry = SellEntry.Cached(text);
        return !SalesSystem.Wanders(world, slot) && StockOf(world, shop).Any(box => box.Items.Any(i => Matches(i, text) && entry.AllowsAtLeast(i))) && Danger.Allows(world, slot, me);
    }

    /// <summary>
    /// Why no trader can be bought from: the shopkeepers in the loaded world counted by what rules each out, so the wait reason says what is true.
    /// </summary>
    string Diagnose(World world, CharacterId me, Vector3 from, BuyerConfig config, string town, string text)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(me, out int meSlot)) meSlot = -1;
        var dialogue = SalesSystem.DialogueOf(world);
        var entry = SellEntry.Cached(text);
        int total = 0, closed = 0, lacks = 0, wander = 0, unsafeCount = 0, far = 0, other = 0, away = 0, slow = 0;
        string? sample = null;
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            if (table.Cold(slot) is not { } cold || !table.Next[slot].Alive || !SalesSystem.Fits(world, slot, meSlot, config.Mod) || TradeSystem.ShopOf(world, cold) is not { } shop) continue;

            total++;
            if (dialogue is not null && !SalesSystem.CanTrade(world, dialogue, slot))
            {
                // only characters with a Talk option can trade: guards, animals and the like are not shopkeepers at all, so not counted
                if (!SalesSystem.LikelyShopkeeper(world, dialogue, slot)) total--;
                else closed++;
            }
            else if (!StockOf(world, shop).Any(box => box.Items.Any(i => Matches(i, text) && entry.AllowsAtLeast(i)))) lacks++;
            else if (SalesSystem.Wanders(world, slot)) wander++;
            else if (Danger.Reason(world, slot, meSlot) is { } reason)
            {
                unsafeCount++;
                sample ??= reason;
            }
            else if (_unreach.TryGetValue((me, table.IdOf(slot)), out double until) && world.GameHours < until) away++;
            else if (config.MaxDistance > 0 && Flat(table.Next[slot].Position, from) > config.MaxDistance) far++;
            else if (town.Length > 0 && Merchants.TownOf(world, slot).Id != town) other++;
            else if (Late(world, me, slot, from, config)) slow++;
        }

        if (total == 0) return "no shopkeeper is loaded around, so this will not continue until one is (only shopkeepers in the loaded area can be seen)";

        var parts = new List<string>();
        if (closed > 0) parts.Add($"{closed} closed");
        if (lacks > 0) parts.Add($"{lacks} without it");
        if (wander > 0) parts.Add($"{wander} caravans");
        if (unsafeCount > 0) parts.Add($"{unsafeCount} unsafe");
        if (away > 0) parts.Add($"{away} unreachable or walked off");
        if (slow > 0) parts.Add($"{slow} too far away (would take too long)");
        if (far > 0) parts.Add($"{far} over the distance limit");
        if (other > 0) parts.Add($"{other} in another town");
        return $"no trader available for \"{entry.Label}\": {(parts.Count > 0 ? string.Join(", ", parts) : "none usable")}" + (sample is not null ? $". Unsafe: {sample}" : "");
    }

    /// <summary>
    /// The id of the town the buyer's own picks must stand in (empty for any): the one the buyer's town setting names, or for "the chosen trader's
    /// town" the town the chosen trader (else the buyer) stands in.
    /// </summary>
    static string TownRule(World world, BuyerConfig config, Vector3 buyer, Vector3? chosen) => config.Town switch
    {
        "" => "",
        BuyerConfig.ChosenTown => TownOf(world, chosen ?? buyer).Id,
        var own => own,
    };

    /// <summary>
    /// Whether the trader at <paramref name="slot"/> is too far away to reach inside the buyer's trip time limit.
    /// </summary>
    static bool Late(World world, CharacterId me, int slot, Vector3 from, BuyerConfig config) =>
        Reach.Late(world, me, world.Characters.IdOf(slot), Flat(world.Characters.Next[slot].Position, from), config.TripOn ? config.Trip : double.PositiveInfinity);

    /// <summary>
    /// The nearest trader with money that the buyer's rules allow (within its distance limit and in its town).
    /// </summary>
    CharacterId? NearestTrader(World world, CharacterId me, Vector3 from, BuyerConfig config, string town, string text)
    {
        var table = world.Characters;
        CharacterId? best = null;
        float bestDistance = float.MaxValue;
        if (!table.TryResolveNext(me, out int meSlot)) meSlot = -1;
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            if (!Pays(world, slot, text, meSlot, config.Mod)) continue;
            if (_unreach.TryGetValue((me, table.IdOf(slot)), out double barred) && world.GameHours < barred) continue;

            var there = table.Next[slot].Position;
            if (config.MaxDistance > 0 && Flat(there, from) > config.MaxDistance) continue;
            if (town.Length > 0 && Merchants.TownOf(world, slot).Id != town) continue;
            if (Late(world, me, slot, from, config)) continue;

            float distance = Flat(table.Next[slot].Position, from);
            bool merchant = table.Cold(slot) is { IsPlayer: true };
            // "merchants first": the nearest merchant wins over any nearer game shopkeeper
            if (config.Mod == 2 && !merchant && best is { } have && table.Cold(have.Slot) is { IsPlayer: true }) continue;
            bool beatsKind = config.Mod == 2 && merchant && best is { } held && table.Cold(held.Slot) is { IsPlayer: false };
            if (!beatsKind && distance >= bestDistance) continue;

            bestDistance = distance;
            best = table.IdOf(slot);
        }

        return best;
    }

    /// <summary>
    /// Whether an item is one the buyers handle: any loose item (clothing, armour, weapons and goods alike; not worn, not a bag) whose name has the setting's text.
    /// </summary>
    static bool Matches(ItemInstance item, string text) =>
        text.Length > 0 && item.Contents is null
        && !InventoryCommands.IsEquipmentSection(item.Section)
        && SellEntry.Cached(text).Covers(item);

    /// <summary>
    /// The buyer's list, in priority order: the entries of its item text, separated by commas.
    /// </summary>
    static string[] Entries(string text) =>
        text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(e => e[0] != '!').ToArray();

    /// <summary>
    /// The first entry of the buyer's list that a trader can supply now; the first wanted entry when none can.
    /// </summary>
    string Pick(World world, int slot, string site)
    {
        var wanted = Wanted(world, slot, site, out _);
        foreach (string entry in wanted)
        {
            if (ChooseTrader(world, slot, entry, out _) is not null) return entry;
        }

        return wanted.FirstOrDefault() ?? "";
    }

    /// <summary>
    /// The first entry of the buyer's list that something is left of (on the buyer or in the storage); the first entry when none is.
    /// </summary>
    

    /// <summary>
    /// The text a buyer's items must have in their name: the buyer's own (saved with the character), else the Item to buy setting.
    /// </summary>
    public static string ItemOf(World world, CharacterId who) =>
        ConfigOf(world, who).List is { Length: > 0 } own ? own : SalesSettings.Current.BuyItemText;

    /// <summary>
    /// The buyer's saved settings.
    /// </summary>
    public static BuyerConfig ConfigOf(World world, CharacterId who) => BuyerConfig.Parse(world.CharacterTags.Get(who, TradeJobsMod.BuyId));

    /// <summary>
    /// The character's job <paramref name="k"/>; null past the list.
    /// </summary>
    static Meitou.Simulation.Production.PermaJob? JobAt(World world, int slot, int k) =>
        world.Characters.Cold(slot)?.Jobs is { } jobs && (uint)k < (uint)jobs.Count ? jobs[k] : null;

    /// <summary>
    /// Whether the character's last start was the buyer row's, from a job.
    /// </summary>
    static bool OnRow(World world, int slot) =>
        world.Characters.Cold(slot)?.Running is { Source: TaskSource.Job } run && run.Row == BuyJob.Type;

    /// <summary>
    /// The distance on the ground plane.
    /// </summary>
    static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));

    #endregion
}
