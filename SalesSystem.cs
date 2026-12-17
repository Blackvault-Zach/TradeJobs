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
/// A seller's errand: the job it serves (its index in the job list), its storage, whether it carries the goods, and the trader it sells to.
/// Not saved: tasks are not, so a loaded seller plans again.
/// </summary>
public sealed class Errand(int job, string site)
{
    /// <summary>
    /// The job's index in the character's job list.
    /// </summary>
    public int Job { get; } = job;

    /// <summary>
    /// The storage building the job is at.
    /// </summary>
    public string Site { get; } = site;

    /// <summary>
    /// Whether the goods are picked up (the walk is to the trader).
    /// </summary>
    public bool Fetched { get; set; }

    /// <summary>
    /// The item (an entry of the seller's list) this errand fetches and sells.
    /// </summary>
    public string Text { get; set; } = "";

    /// <summary>
    /// Whether this is the walk back to the storage after the last goods were sold (nothing to fetch, nothing to sell).
    /// </summary>
    public bool Home { get; set; }

    /// <summary>
    /// The game hours the character rests once the errand ends (on arriving home after a trip that was cut short).
    /// </summary>
    public double Rest { get; set; } = 0.25;

    /// <summary>
    /// Which trip the errand is on (storage, trader, home; -1 before the first look) and the game hour it must be there by.
    /// </summary>
    public int Leg { get; set; } = -1;

    public double LegUntil { get; set; } = double.PositiveInfinity;

    /// <summary>
    /// Where the character stood when it last made progress toward its trader, and the game hour it has stood within a few units of there since
    /// (NaN: not counting). A trader it cannot path to leaves it standing, which gives him up.
    /// </summary>
    public Vector3 StuckAt { get; set; }

    public double StuckSince { get; set; } = double.NaN;

    /// <summary>
    /// The game hour the trader is next checked to still be there, open and able to pay (not every tick).
    /// </summary>
    public double NextCheck { get; set; }

    /// <summary>
    /// Whether the seller is waiting outside a closed shop (not entering it) for it to open, and the point outside its door it waits at.
    /// </summary>
    public bool Door { get; set; }

    public Vector3 Spot { get; set; }

    /// <summary>
    /// Whether the seller already stands idle at <see cref="Spot"/>.
    /// </summary>
    public bool Standing { get; set; }

    /// <summary>
    /// The game hour the seller began waiting outside the shop.
    /// </summary>
    public double DoorSince { get; set; }

    /// <summary>
    /// The game hour the seller stops waiting outside the shop (a grace after its usual opening time).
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
    /// The trader the goods are sold to once fetched.
    /// </summary>
    public CharacterId Trader { get; set; } = CharacterId.None;

    /// <summary>
    /// How many traders the errand has been given so far.
    /// </summary>
    public int Visited { get; set; }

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
}

/// <summary>
/// The seller job: walks to its storage, takes the goods the setting names, walks to the nearest trader and sells them at the game's prices
/// (the market's unit price, the shopkeeper's purse and the player's money, as the trade window moves them).
/// </summary>
public sealed class SalesSystem(Action<string> log) : ITickSystem, IPausedCommandHandler, IChooserOwner, IJobSource
{
    /// <summary>
    /// The latest world's system, for the debug row.
    /// </summary>
    public static SalesSystem? Latest { get; internal set; }

    /// <summary>
    /// Counts the publishes a <see cref="RefreshCommand"/> made, so the interface can tell its asked-for data has arrived.
    /// </summary>
    public int Stamp { get; private set; }

    /// <summary>
    /// What the sellers are doing, written every two game seconds in the tick for the debug row to read.
    /// </summary>
    public string Report { get; private set; } = "no sellers yet";

    /// <summary>
    /// The last reason each seller could not run, so a change is logged once.
    /// </summary>
    readonly Dictionary<CharacterId, string> _why = [];

    /// <summary>
    /// What sellers are to say next step (the chooser's asks only read the world, so the speech waits for the serial step).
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
    /// Trips already warned about as probably too slow (the character and the settings and stop it was on).
    /// </summary>
    readonly HashSet<(CharacterId, string)> _warned = [];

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
    /// Ticks between the sellers' steps.
    /// </summary>
    public const int StepEveryTicks = 10;

    /// <summary>
    /// How near (ground plane) to a building counts as there, in world units.
    /// </summary>
    public const float BuildingReach = 60;

    /// <summary>
    /// How near (ground plane) to a trader counts as there once the seller has stopped walking, in world units (a counter keeps him back).
    /// </summary>
    public const float TraderReach = 250;

    /// <summary>
    /// How close to the point outside a closed shop's door the seller must be to count as arrived, and how far out from the door that point is.
    /// </summary>
    public const float DoorReach = 25;

    public const float DoorGap = 8;

    /// <summary>
    /// Game hours a seller waits outside a closed shop before giving it up, the hours it is then not tried again, and the hours a stopped job waits before it tries again.
    /// </summary>
    public const double DoorGrace = 5;

    public const double DoorRest = 24;

    /// <summary>
    /// The usual opening time of a shop (game hour of the day), and the hours a character may be cut off from its errand before it is stopped.
    /// </summary>
    public const double OpensAt = 6.25;

    public const double InterruptLimit = 4;

    /// <summary>
    /// How far (world units) the distance to a trader may grow past the closest it has been on this trip before he is taken to be on the move.
    /// </summary>
    public const float MovingMargin = 1500;

    public const double FaultRetry = 4;

    /// <summary>
    /// Game hours a seller stands within a few units before he is taken to have no path, on any leg.
    /// </summary>
    public const double NoPathHours = 0.15;

    /// <summary>
    /// Game hours the seller works at each stop.
    /// </summary>
    public const double Handling = 0.03;

    /// <summary>
    /// Game hours a seller waits after an errand that sold nothing, before it tries again.
    /// </summary>
    public const double Cooldown = 0.25;

    /// <summary>
    /// How far a trader may walk off from where a leg began before the character stops chasing him, and the game hours it rests after.
    /// </summary>
    public const float ChaseLimit = 4000;

    public const double ChaseRest = 1;

    /// <summary>
    /// Traders a seller gave up chasing (they keep walking away), not picked again by that seller for a while: (seller, trader) to the game hour.
    /// </summary>
    static readonly Dictionary<(CharacterId, CharacterId), double> s_barred = [];

    /// <summary>
    /// Game hours (5 minutes) between looks at a storage that had nothing to sell.
    /// </summary>
    public const double EmptyCheck = 5.0 / 60;

    /// <summary>
    /// Game hours (5 minutes) between looks at whether an errand's trader is still open and able to pay.
    /// </summary>
    public const double TraderCheck = 5.0 / 60;

    /// <summary>
    /// Each seller's errand.
    /// </summary>
    readonly SortedDictionary<CharacterId, Errand> _errands = new(Comparer<CharacterId>.Create(Compare));

    /// <summary>
    /// The sellers whose trader has no money, each until the game hour it looks again (the seller's recheck setting).
    /// </summary>
    readonly Dictionary<CharacterId, (double Until, Block Block)> _waiting = [];

    /// <summary>
    /// The sellers whose chosen trader was found without money, each until the game hour the chosen trader is looked at again (the recheck
    /// setting); until then the seller sells to the nearest trader that can pay.
    /// </summary>
    readonly Dictionary<CharacterId, double> _skip = [];

    /// <summary>
    /// The game hour each seller may start an errand again.
    /// </summary>
    readonly Dictionary<CharacterId, double> _cool = [];

    /// <summary>
    /// The storages being emptied (the "Empty the storage" setting): once the wait settings let a seller set out, it keeps selling from that storage
    /// (the waits are not asked again) until nothing sellable is left in it.
    /// </summary>
    readonly HashSet<string> _drain = [];

    /// <summary>
    /// A stable order of character ids.
    /// </summary>
    static int Compare(CharacterId a, CharacterId b) => a.Slot != b.Slot ? a.Slot.CompareTo(b.Slot) : a.Generation.CompareTo(b.Generation);

    /// <summary>
    /// Registers the job's contributor with the chooser.
    /// </summary>
    public void Register(ChooserRegistry chooser) => chooser.Jobs(SellJob.Type, this);

    /// <summary>
    /// The seller item commands of the tick: each sets (or, blank, clears) the item a player character sells.
    /// </summary>
    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        foreach (var command in commands)
        {
            if (command is ClearInspectedCommand)
            {
                world.Player.Inspected = CharacterId.None;
                continue;
            }

            if (command is RefreshCommand)
            {
                Items = PublishedItems(world);
                Traders = PublishedTraders(world);
                Stamp++;
                continue;
            }

            if (command is CopySettingsCommand copy)
            {
                CopySettings(world, copy);
                continue;
            }

            if (command is FarAnswerCommand farAnswer)
            {
                FarAnswer(world, farAnswer);
                continue;
            }

            if (command is AssignSellerCommand assign)
            {
                Assign(world, assign);
                continue;
            }

            if (command is not SetItemCommand set) continue;
            if (!world.Characters.TryResolveNext(set.Who, out int slot) || world.Characters.Cold(slot) is not { IsPlayer: true }) continue;

            var config = SellerConfig.Parse(new string(set.Text.Where(c => !char.IsControl(c)).ToArray()));
            if (set.Trader is { IsNone: false } picked) config = config with { Trader = world.LastingIds.GetOrGive(picked).Value };

            string saved = config.Serialize().Trim();
            world.CharacterTags.Set(set.Who, TradeJobsMod.Id, saved.Length == 0 ? null : saved);
            log($"seller {slot} settings set to \"{saved}\"");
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
            && world.Characters.Cold(s) is { IsPlayer: false } shop && TradeSystem.ShopOf(world, shop) is not null ? inspected : (CharacterId?)null;
        if (seen == InspectedTrader) return;

        InspectedTrader = seen;
        if (seen is not null) Traders = PublishedTraders(world);
    }

    /// <summary>
    /// Gives every other player character that has the seller job the settings text of <paramref name="copy"/>.
    /// </summary>
    void CopySettings(World world, CopySettingsCommand copy)
    {
        if (!world.Characters.TryResolveNext(copy.Who, out int from) || world.Characters.Cold(from) is not { IsPlayer: true }) return;

        var table = world.Characters;
        var config = SellerConfig.Parse(new string(copy.Text.Where(c => !char.IsControl(c)).ToArray()));
        int count = 0;
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            if (slot == from || table.Cold(slot) is not { IsPlayer: true, Jobs: { Count: > 0 } jobs } || !table.Next[slot].Alive) continue;
            if (!jobs.Any(j => j.Type == SellJob.Type)) continue;

            var id = table.IdOf(slot);
            string saved = (config with { Trader = ConfigOf(world, id).Trader }).Serialize().Trim();
            world.CharacterTags.Set(id, TradeJobsMod.Id, saved.Length == 0 ? null : saved);
            count++;
        }

        log($"seller {from} copied its settings to {count} other sellers");
        world.Post($"{table.NameOf(copy.Who)}'s seller settings copied to {count} other sellers");
        Items = PublishedItems(world);
    }

    /// <summary>
    /// Gives the job to each living player character named, when the site is a finished storage of the player's faction.
    /// </summary>
    void Assign(World world, AssignSellerCommand assign)
    {
        if (world.Buildings.Find(assign.Site) is not { Complete: true } site) return;
        if (site.Owner != world.Player.Faction || !TradeJobsMod.Storages.Contains(site.Record)) return;

        foreach (var id in assign.Who)
        {
            if (!world.Characters.TryResolveNext(id, out int slot) || world.Characters.Cold(slot) is not { IsPlayer: true, DiedTick: < 0 } cold) continue;
            if (Meitou.Simulation.Production.PermaJobs.GiveOffered(cold, SellJob.Type, site.Id)) log($"seller {slot} now sells from {site.Id}");
        }
    }

    /// <summary>
    /// Each seller's own item by lasting id, written every two game seconds in the tick for the interface to read (it must not touch the world).
    /// </summary>
    public IReadOnlyDictionary<ulong, string> Items { get; private set; } = new Dictionary<ulong, string>();

    /// <summary>
    /// A shopkeeper a seller could be given, for the interface.
    /// </summary>
    public readonly record struct TraderInfo(CharacterId Id, ulong Lasting, string Name, Vector3 Position, long Money, string TownId, string TownName);

    /// <summary>
    /// The world's dialogue and population systems, looked up once per world (a LINQ search of the systems for every shopkeeper in a scan is costly).
    /// </summary>
    static World? s_cachedWorld;
    static DialogueSystem? s_dialogue;
    static PopulationSystem? s_population;

    static void Cache(World world)
    {
        if (ReferenceEquals(s_cachedWorld, world)) return;

        s_cachedWorld = world;
        s_dialogue = world.Systems.OfType<DialogueSystem>().FirstOrDefault();
        s_population = world.Systems.OfType<PopulationSystem>().FirstOrDefault();
    }

    public static DialogueSystem? DialogueOf(World world)
    {
        Cache(world);
        return s_dialogue;
    }

    public static PopulationSystem? PopulationOf(World world)
    {
        Cache(world);
        return s_population;
    }

    /// <summary>
    /// The town a point is in (its saved id and its name); empty for none.
    /// </summary>
    public static (string Id, string Name) TownOf(World world, Vector3 at)
    {
        if (PopulationOf(world)?.Data is not { } data) return ("", "");

        int index = data.TownAt(at);
        if (index < 0 || index >= data.Sites.Count) return ("", "");

        var town = data.Sites[index].Town;
        return (SellerConfig.TownKey(town.Id ?? ""), town.Name ?? "");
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
        var dialogue = DialogueOf(world);
        for (int slot = 0; slot < table.HighWater && list.Count < 200; slot++)
        {
            if (table.Cold(slot) is not { IsPlayer: false } cold || !table.Next[slot].Alive) continue;
            if (TradeSystem.ShopOf(world, cold) is null || (dialogue is not null && !dialogue.Trades(world, slot))) continue;

            long money = world.Squads.Find(cold.SquadId)?.Money ?? 0;
            var town = TownOf(world, table.Next[slot].Position);
            list.Add(new(table.IdOf(slot), cold.LastingId.Value, cold.Name, table.Next[slot].Position, money, town.Id, town.Name));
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
            if (world.CharacterTags.Get(cold.LastingId, TradeJobsMod.Id) is { Length: > 0 } text) items[cold.LastingId.Value] = text;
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
            if (!jobs.Any(j => j.Type == SellJob.Type)) continue;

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
                if (e.Text == SellEntry.AllText) item = "everything";
                string name = table.TryResolveNext(e.Trader, out int goalTraderSlot) ? table.NameOf(e.Trader) : "-";
                string inTown = goalTraderSlot >= 0 && name != "-" && TownOf(world, table.Next[goalTraderSlot].Position).Name is { Length: > 0 } placeTown ? $" in {placeTown}" : "";
                goal = e.Retreat && e.Halted is null && _far.TryGetValue(who, out var walkOffer) && walkOffer.State == 1 && walkOffer.Town.Length > 0 ? $"Walking to {walkOffer.Town} to look for traders" : e.Halted is not null ? "Stopped: " + e.Halted : e.Home ? "Going home" : e.Door ? $"Waiting outside {name}{inTown} for the shop to open" : e.Fetched ? $"Selling {item} to {name}{inTown}" : $"Fetching {item} from the storage";
                if (!e.Home) trader = name;
                step = e.Home ? 3 : e.Fetched ? 1 : 0;
                if (StopPoint(world, e) is { } target)
                {
                    float far = Flat(pos, target);
                    distance = ((int)far).ToString();
                    if (!e.Home && e.Fetched && (e.Door ? far <= DoorReach : far <= TraderReach)) step = 2;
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
                    eta = far <= (e.Door ? DoorReach : TraderReach) ? "Arrived" : walking && pace > 1 ? TradeStats.Both(far / pace) : "-";
                    etaHours = far > (e.Door ? DoorReach : TraderReach) && walking && pace > 1 ? far / pace : -1;
                    if (far > TraderReach && !e.Door && walking && pace > 1 && !e.Home && double.IsFinite(e.LegUntil) && SalesSettings.Current.WarnSlowTrips)
                    {
                        double need = far / pace;
                        string leg = e.Fetched ? "trader " + e.Trader : "storage";
                        string warnKey = ConfigOf(world, who).Serialize() + "|" + leg;
                        if (need > e.LegUntil - hours && _warned.Add((who, warnKey)))
                        {
                            string place = e.Fetched ? table.NameOf(e.Trader) : "the storage";
                            world.Post($"{table.NameOf(who)}: the trip to {place} will probably take about {TradeStats.Span(need)}, longer than the {ConfigOf(world, who).Trip:0.##}h trip time limit. It will probably fail: raise the limit or choose a closer trader. (This message can be switched off in the mod's Settings.)");
                            log($"seller {who.Slot}: estimated trip {TradeStats.Span(need)} is over the trip limit");
                        }
                    }
                }
            }
            else
            {
                _pace.Remove(who);
                step = _fault.ContainsKey(who) ? _lastStep.GetValueOrDefault(who) : _why.TryGetValue(who, out string? whyText) && (whyText.Contains("trader", StringComparison.OrdinalIgnoreCase) || whyText.Contains("shopkeeper", StringComparison.OrdinalIgnoreCase) || whyText.Contains("caravan", StringComparison.OrdinalIgnoreCase)) ? 1 : 0;
                goal = _fault.ContainsKey(who) ? "Stopped: " + _fault[who].Text
                    : _cool.TryGetValue(who, out double until) && hours < until ? "Resting before the next trip"
                    : _why.TryGetValue(who, out string? why) ? "Waiting: " + why
                    : "Ready";
            }

            // standing still away from its stop (a walk the game dropped): not "working", whatever the errand says, until the no-path check gives it up
            if (_errands.TryGetValue(who, out var standing) && !walking && !double.IsNaN(standing.StuckSince) && hours - standing.StuckSince > 0.1)
                goal = "Waiting: not moving, probably no path (gives up soon)";

            if (_errands.ContainsKey(who) && step >= 0) _lastStep[who] = step;
            TradeLog.Note(cold.Name, "Seller", goal);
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
    /// The game hour each seller was cut off from its errand (a fight, sleep, hunger, another order): cleared when it starts again; one cut off for
    /// longer than <see cref="InterruptLimit"/> is stopped.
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

            if (hours - since <= InterruptLimit) continue;

            _cutAt.Remove(cut);
            Halt(world, cut, $"cut off from its errand for more than {InterruptLimit:0} h (fighting or another order); stopped", FaultRetry);
        }

        var waiting = _why.Keys.Concat(_waiting.Keys).Concat(_cool.Keys).Concat(_fault.Keys).Distinct().ToList();
        foreach (var gone in _pokeAt.Keys.Except(waiting).ToList()) _pokeAt.Remove(gone);
        foreach (var who in waiting)
        {
            if (_errands.ContainsKey(who)) continue;

            if (!_pokeAt.TryGetValue(who, out double at))
            {
                _pokeAt[who] = hours + EmptyCheck;
                continue;
            }

            if (hours < at) continue;

            _pokeAt[who] = hours + EmptyCheck;
            if (world.Characters.TryResolveNext(who, out int slot) && world.Characters.Cold(slot) is { } cold) DecisionSystem.Request(cold);
        }
    }

    /// <summary>
    /// The serial step: each errand whose character left its row is dropped; an arrived one works; finished work moves on.
    /// </summary>
    public void SlowWorld(World world)
    {
        Latest = this;
        foreach (var (who, text) in _say) Chatter.Say(world, who, text);
        _say.Clear();
        if (world.Tick % StepEveryTicks != 0) return;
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
                _errands.Remove(who);
                if (resolved) _cutAt.TryAdd(who, world.GameHours);
                continue;
            }

            if (world.Characters.Cold(slot) is { } sold && (sold.Orders & CharacterOrders.Jobs) == 0)
            {
                // the jobs switch is off: the chooser will not start the job, and an errand already under way ends here as well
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
    /// Runs while the character works this job's errand; else whether there is something to sell and a trader to sell it to.
    /// </summary>
    public DecisionCheck CanRun(World world, int slot, int k)
    {
        if (JobAt(world, slot, k) is not { Site: { } site } job || job.Type != SellJob.Type) return DecisionCheck.No(null);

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

        var missing = Missing(world, slot, site);
        if (missing is not null && missing.Value.Item == "trader gold")
            _waiting[who] = (world.GameHours + (ChosenClosed(world, who) ? EmptyCheck : ConfigOf(world, who).RecheckHours), missing.Value);
        else if (missing is not null && missing.Value.Item is not null)
            _waiting[who] = (world.GameHours + EmptyCheck, missing.Value);

        if (missing is null)
        {
            if (_why.Remove(who))
            {
                log($"seller {who.Slot}: can run now");
                _say.Add((who, "Seller: ready."));
            }

            return DecisionCheck.Run;
        }

        if (!_why.TryGetValue(who, out string? last) || last != missing.Value.Text)
        {
            _why[who] = missing.Value.Text;
            log($"seller {who.Slot} waits: {missing.Value.Text}");
            _say.Add((who, "Seller waits: " + missing.Value.Text));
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

        if (JobAt(world, slot, k) is not { Site: { } site } || world.Characters.Cold(slot)?.Inventory is not { } carried) return;

        string text = Pick(world, slot, site);
        var errand = new Errand(k, site) { Text = text, Fetched = carried.All().Any(i => FromStorage(i, text)), Base = world.Characters.Next[slot].Position };
        if (errand.Fetched && !PickTrader(world, slot, errand) && !EnterDoor(world, slot, errand)) return;

        _errands[who] = errand;
        _cutAt.Remove(who);
        if (!errand.Fetched && SalesSettings.Current.DrainStorage) _drain.Add(site);
        log($"seller {who.Slot} starts: {(errand.Fetched ? "to the trader" : "to the storage")}");
        Walk(world, slot, errand);
    }

    /// <summary>
    /// The job can no longer run: its errand ends.
    /// </summary>
    public void Stop(World world, int slot, int k)
    {
        var who = world.Characters.IdOf(slot);
        if (!_errands.TryGetValue(who, out var errand) || errand.Job != k) return;

        _errands.Remove(who);
        TaskStart.Stand(world.Characters, slot);
    }

    #endregion

    #region Errands

    /// <summary>
    /// One errand: work on arrival, move on when the work is done.
    /// </summary>
    void StepOne(World world, int slot, CharacterId who, Errand errand)
    {
        if (errand.Door)
        {
            WaitAtDoor(world, slot, who, errand);
            return;
        }

        if (StopPoint(world, errand) is not { } point)
        {
            if (errand.Fetched && !errand.Home && !errand.Retreat)
            {
                string gone = "the trader is dead, gone or no longer loaded";
                Halt(world, who, gone, FaultRetry);
                errand.Halted = gone;
            }

            GoHome(world, slot, who, errand, 0);
            return;
        }

        // the trader closed, left or ran out of money on the way: switch to another one the seller's settings allow
        if (errand.Fetched && !errand.Home && world.GameHours >= errand.NextCheck && (errand.NextCheck = world.GameHours + TraderCheck) >= 0
            && world.Characters.TryResolveNext(errand.Trader, out int traderSlot) && !Pays(world, traderSlot, slot))
        {
            errand.WorkUntil = double.NaN;
            var closed = errand.Trader;
            if (PickTrader(world, slot, errand) && errand.Trader != closed)
            {
                _say.Add((who, "Trader is closed. Trying another."));
                log($"seller {who.Slot} switches trader (the old one cannot pay)");
                errand.Leg = -1;
                Walk(world, slot, errand);
                return;
            }

            if (EnterDoor(world, slot, errand))
            {
                log($"seller {who.Slot} waits outside {world.Characters.NameOf(errand.Trader)}'s shop (closed)");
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
            float reach = errand.Fetched ? TraderReach : BuildingReach;
            ref readonly var hot = ref world.Characters.Next[slot];
            bool walking = hot.Task == (byte)CharacterTask.GoTo;
            if (walking || Flat(hot.Position, point) > reach)
            {
                // a stop that cannot be pathed to (the game logs "no path found" and drops the move): standing still for a while gives it up
                if (double.IsNaN(errand.StuckSince) || Flat(hot.Position, errand.StuckAt) > 10)
                {
                    errand.StuckAt = hot.Position;
                    errand.StuckSince = world.GameHours;
                }
                else if (world.GameHours - errand.StuckSince > NoPathHours)
                {
                    errand.StuckSince = double.NaN;
                    errand.WorkUntil = double.NaN;
                    string mine = world.Characters.NameOf(who);
                    if (errand.Fetched && !errand.Home)
                    {
                        var unreachable = errand.Trader;
                        string unreachableName = world.Characters.NameOf(unreachable);
                        s_barred[(who, unreachable)] = world.GameHours + 2;
                        TradeLog.Add(mine, "Seller", "STOPPED", $"no path to {unreachableName}; not going to him for 2 h");
                        log($"seller {who.Slot} cannot path to its trader {unreachableName}");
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
                        Retreat(world, slot, who, errand, world.Characters.TryResolveNext(errand.Trader, out int lastTrader) ? world.Characters.Next[lastTrader].Position : null, "no path to the storage; went back near the trader");
                        return;
                    }

                    Retreat(world, slot, who, errand, errand.Base, "no path to the storage; went back to where the trip began");
                    return;
                }

                // a trader who is moving away (the distance grows well past the closest it has been) is not chased
                if (errand.Fetched && !errand.Home)
                {
                    float now = Flat(hot.Position, point);
                    if (now < errand.BestDist) errand.BestDist = now;
                    else if (now > errand.BestDist + MovingMargin && now > errand.StartDist)
                    {
                        string mover = world.Characters.NameOf(errand.Trader);
                        s_barred[(who, errand.Trader)] = world.GameHours + 2;
                        TradeLog.Add(world.Characters.NameOf(who), "Seller", "STOPPED", $"{mover} is moving away; not chasing him for 2 h");
                        log($"seller {who.Slot} stopped chasing {mover} (moving away)");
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

                if (errand.Fetched && !errand.Home && Flat(errand.Origin, point) > ChaseLimit)
                {
                    world.Post($"{world.Characters.NameOf(who)} stopped chasing a trader who keeps walking away");
                    _say.Add((who, "He keeps walking off. Going home."));
                    log($"seller {who.Slot} stopped chasing its trader");
                    s_barred[(who, errand.Trader)] = world.GameHours + 2;
                    TradeLog.Add(world.Characters.NameOf(who), "Seller", "STOPPED", $"{world.Characters.NameOf(errand.Trader)} keeps walking away; going home, not chasing him for 2 h");
                    GoHome(world, slot, who, errand, ChaseRest);
                    return;
                }

                if (world.GameHours > errand.LegUntil)
                {
                    bool failed = !errand.Home && Strike(world, who, errand.Fetched ? errand.Trader.ToString() : "storage");
                    if (failed)
                    {
                        Fail(world, who, ConfigOf(world, who).Trip, errand.Fetched ? $"The trip to {world.Characters.NameOf(errand.Trader)}" : "The trip to the storage");
                        errand.Halted = _fault[who].Text;
                    }
                    else world.Post($"{world.Characters.NameOf(who)} gave up a trip that took too long");
                    _say.Add((who, "Too far. Giving up this trip."));
                    log($"seller {who.Slot} gave up its trip (leg {errand.Leg})");
                    if (!errand.Fetched && !errand.Home && failed) Retreat(world, slot, who, errand, errand.Base, null);
                    else if (!errand.Fetched || errand.Home) Finish(world, slot, who, Cooldown);
                    else GoHome(world, slot, who, errand, Math.Max(Cooldown, ConfigOf(world, who).RecheckHours));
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
            int taken = Fetch(world, slot, errand.Site, errand.Text);
            if (Entries(ItemOf(world, who)).Sum(e => StorageUnits(world, errand.Site, e)) == 0) _drain.Remove(errand.Site);
            if (taken == 0 && world.Characters.Cold(slot)?.Inventory is { } have && !have.All().Any(i => FromStorage(i, errand.Text)))
            {
                Halt(world, who, "took nothing out of the storage (nothing left to take, or the seller's inventory is full)", ChaseRest);
                errand.Halted = null;
                Finish(world, slot, who, 0);
                return;
            }

            errand.Fetched = true;
            if (!PickTrader(world, slot, errand) && !EnterDoor(world, slot, errand)) Finish(world, slot, who, Cooldown);
            else Walk(world, slot, errand);
            return;
        }

        int sold = Sell(world, slot, errand.Trader, errand.Text);
        if (world.Characters.Cold(slot)?.Inventory is { } left && left.All().Any(i => FromStorage(i, errand.Text)))
        {
            // goods are left: this trader ran dry, so try the next one that can pay (the trip's time limit still counts)
            var previous = errand.Trader;
            // he could not pay for what is left (he has some money, but not enough): not sold to again until he has had time to restock
            double again = ConfigOf(world, who).RecheckHours;
            s_barred[(who, previous)] = world.GameHours + again;
            _skip[who] = world.GameHours + again;
            TradeLog.Add(world.Characters.NameOf(who), "Seller", "WAITING", $"{world.Characters.NameOf(previous)} {(world.Characters.TryResolveNext(previous, out int previousSlot) && !IsOpen(world, previousSlot) ? "closed while selling" : "cannot afford the rest")}; not selling to him for {TradeStats.Both(again)}");
            int most = ConfigOf(world, who).MaxTraders;
            if ((most == 0 || errand.Visited < most) && PickTrader(world, slot, errand) && errand.Trader != previous)
            {
                _say.Add((who, "Trader is out of money. Trying another."));
                log($"seller {who.Slot} moves on to another trader");
                Walk(world, slot, errand);
                return;
            }

            GoHome(world, slot, who, errand, Cooldown);
            return;
        }

        if (Missing(world, slot, errand.Site) is { Item: not null })
        {
            string name = world.Characters.NameOf(who);
            world.Post($"{name} is out of items to sell, returning home");
            _say.Add((who, "Out of items. Heading home."));
            errand.Home = true;
            errand.Fetched = false;
            Walk(world, slot, errand);
            return;
        }

        Finish(world, slot, who, sold > 0 ? 0 : Cooldown);
    }

    /// <summary>
    /// The game hour a shop closed now is expected to open: the next 06:15 when it is night (22:00 to 06:15), else now.
    /// </summary>
    public static double ExpectedOpen(double hours)
    {
        double hour = hours % 24;
        if (hour >= 22) return hours - hour + 24 + OpensAt;
        return hour < OpensAt ? hours - hour + OpensAt : hours;
    }

    /// <summary>
    /// The chosen trader to wait outside of: when "use the nearest trader" is off and the chosen trader's shop is only closed (asleep or the like: he has
    /// money, is safe, is in a town) and stands in another town than the storage, the seller walks there and waits at the door instead of going
    /// home. Null otherwise (same town as the storage: he waits at home as before).
    /// </summary>
    CharacterId? DoorTrader(World world, int slot, string site)
    {
        var table = world.Characters;
        var me = table.IdOf(slot);
        var config = ConfigOf(world, me);
        if (config.Trader == 0 || config.Nearest) return null;

        var chosen = world.LastingIds.Find(new LastingId(config.Trader));
        if (chosen.IsNone || !table.TryResolveNext(chosen, out int t)) return null;

        return DoorOk(world, t, slot, site) ? chosen : null;
    }

    /// <summary>
    /// Whether the shopkeeper at <paramref name="t"/> is worth waiting outside of: closed only, with money, safe, not walked off from, in a town, and
    /// not in the storage's own town.
    /// </summary>
    static bool DoorOk(World world, int t, int me, string site)
    {
        var table = world.Characters;
        if (table.Cold(t) is not { IsPlayer: false } cold || !table.Next[t].Alive || TradeSystem.ShopOf(world, cold) is null) return false;
        if (DialogueOf(world) is not { } dialogue || CanTrade(world, dialogue, t)) return false;
        if (world.Squads.Find(cold.SquadId) is not { } squad || squad.Money < MinMoney) return false;
        if (s_barred.TryGetValue((table.IdOf(me), table.IdOf(t)), out double until) && world.GameHours < until) return false;
        if (Danger.Reason(world, t, me) is not null) return false;

        string there = TownOf(world, table.Next[t].Position).Id;
        if (there.Length == 0) return false;

        var home = world.Buildings.Find(site)?.Position;
        return home is not { } at || TownOf(world, at).Id != there;
    }

    /// <summary>
    /// Switches the errand to waiting outside its (closed) chosen trader's shop; false when that is not allowed (see <see cref="DoorTrader"/>).
    /// </summary>
    bool EnterDoor(World world, int slot, Errand errand)
    {
        if (errand.Home || DoorTrader(world, slot, errand.Site) is not { } id || !world.Characters.TryResolveNext(id, out int t)) return false;

        errand.Trader = id;
        errand.Door = true;
        errand.Spot = DoorSpot(world, t, world.Characters.Next[slot].Position);
        errand.Standing = false;
        errand.DoorSince = world.GameHours;
        errand.DoorUntil = ExpectedOpen(world.GameHours) + DoorGrace;
        errand.StuckSince = double.NaN;
        errand.Leg = -1;
        errand.WorkUntil = double.NaN;
        errand.NextCheck = world.GameHours + TraderCheck;
        return true;
    }

    /// <summary>
    /// The point outside the shop's door the seller waits at: a few units out from the shop building's nearest door, away from the shopkeeper. With no
    /// door found, a point at the trader's reach on the side the seller comes from (inside the town, outside the shop).
    /// </summary>
    public static Vector3 DoorSpot(World world, int traderSlot, Vector3 from)
    {
        var shopPos = world.Characters.Next[traderSlot].Position;
        string? building = world.Characters.Cold(traderSlot) is { } cold ? TradeSystem.ShopOf(world, cold)?.Building : null;
        if (building is not null)
        {
            Vector3? best = null;
            float bestDistance = float.MaxValue;
            foreach (var door in world.Fixtures.DoorPicks)
            {
                if (door.Building != building) continue;

                float d = Flat(door.Position, from);
                if (d >= bestDistance) continue;

                bestDistance = d;
                best = door.Position;
            }

            if (best is { } leaf)
            {
                var away = new Vector3(leaf.X - shopPos.X, 0, leaf.Z - shopPos.Z);
                if (away.LengthSquared() < 1) away = new Vector3(from.X - leaf.X, 0, from.Z - leaf.Z);
                if (away.LengthSquared() < 1) away = Vector3.UnitX;

                away = Vector3.Normalize(away) * DoorGap;
                return new Vector3(leaf.X + away.X, leaf.Y, leaf.Z + away.Z);
            }
        }

        var back = new Vector3(from.X - shopPos.X, 0, from.Z - shopPos.Z);
        if (back.LengthSquared() < 1) back = Vector3.UnitX;

        back = Vector3.Normalize(back) * TraderReach;
        return new Vector3(shopPos.X + back.X, shopPos.Y, shopPos.Z + back.Z);
    }

    /// <summary>
    /// One step of a seller waiting outside a closed shop: walks to the spot, stands there, and every few game minutes looks whether the shop is open
    /// (then it goes in as on any trip) or no longer worth waiting for (then home).
    /// </summary>
    void WaitAtDoor(World world, int slot, CharacterId who, Errand errand)
    {
        var table = world.Characters;
        if (world.GameHours >= errand.NextCheck)
        {
            errand.NextCheck = world.GameHours + TraderCheck;
            if (!table.TryResolveNext(errand.Trader, out int t) || !table.Next[t].Alive)
            {
                string gone = "the trader is dead, gone or no longer loaded";
                Halt(world, who, gone, FaultRetry);
                errand.Halted = gone;
                errand.Door = false;
                GoHome(world, slot, who, errand, EmptyCheck);
                return;
            }

            if (Pays(world, t, slot))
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
                s_barred[(who, shut)] = world.GameHours + DoorRest;
                errand.Door = false;
                if (PickTrader(world, slot, errand) && errand.Trader != shut)
                {
                    TradeLog.Add(table.NameOf(who), "Seller", "STOPPED", $"{shop}'s shop is still closed {DoorGrace:0} h after its usual opening time; trying another trader, not him for {DoorRest:0} h");
                    errand.Leg = -1;
                    Walk(world, slot, errand);
                    return;
                }

                string reason = $"{shop}'s shop is still closed {DoorGrace:0} h after its usual opening time (about 6:15), so he may be dead or gone; not trying him for {DoorRest:0} h";
                Halt(world, who, reason, FaultRetry);
                errand.Halted = reason;
                GoHome(world, slot, who, errand, EmptyCheck);
                return;
            }
        }

        ref readonly var hot = ref table.Next[slot];
        bool walking = hot.Task == (byte)CharacterTask.GoTo;
        if (Flat(hot.Position, errand.Spot) > DoorReach)
        {
            errand.Standing = false;
            // a door that cannot be pathed to leaves the seller standing: he is given up for a while, as any other trader is
            if (double.IsNaN(errand.StuckSince) || Flat(hot.Position, errand.StuckAt) > 10)
            {
                errand.StuckAt = hot.Position;
                errand.StuckSince = world.GameHours;
            }
            else if (world.GameHours - errand.StuckSince > 0.15)
            {
                errand.StuckSince = double.NaN;
                string shop = table.NameOf(errand.Trader);
                s_barred[(who, errand.Trader)] = world.GameHours + 2;
                TradeLog.Add(table.NameOf(who), "Seller", "STOPPED", $"no path to {shop}'s door; not going there for 2 h");
                log($"seller {who.Slot} cannot path to the door of {shop}");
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
    /// Where the errand is going: its storage before the goods are fetched, then its trader; null when either is gone.
    /// </summary>
    static Vector3? StopPoint(World world, Errand errand)
    {
        if (!errand.Fetched) return world.Buildings.Find(errand.Site)?.Position;
        if (errand.Retreat) return errand.RetreatTo;
        if (errand.Door) return errand.Spot;

        return world.Characters.TryResolveNext(errand.Trader, out int t) ? world.Characters.Next[t].Position : null;
    }

    /// <summary>
    /// Takes every matching item out of the storage into the seller's inventory, as far as it has room.
    /// </summary>
    static int Fetch(World world, int slot, string site, string text)
    {
        if (world.Machines.Find(site)?.Storage is not { } grid || world.Characters.Cold(slot)?.Inventory is not { } carried) return 0;

        // pack what the seller already carries first, so the free cells are one block and the load fits as the wait counted it
        InventoryCommands.Arrange(carried);

        int moved = 0;
        var entry = SellEntry.Cached(text);
        var matching = grid.Items.Where(i => Matches(i, text) && entry.Allows(i)).ToList();
        int allow = Math.Max(0, matching.Sum(i => i.Quantity) - SellEntry.Cached(text).Keep);
        foreach (var item in matching)
        {
            int want = Math.Min(item.Quantity, allow);
            if (want <= 0) break;

            item.SetTag(TradeJobsMod.Id, Taken);
            int got = InventoryCommands.MoveUnits(grid, item, want, carried);
            moved += got;
            allow -= got;
            if (got == 0) break;
        }

        // what stayed in the storage is not marked (the mark goes with the units that moved)
        foreach (var left in grid.Items.Where(i => i.TagOf(TradeJobsMod.Id).Length > 0)) left.SetTag(TradeJobsMod.Id, "");

        if (moved > 0) world.Machines.Touch();
        return moved;
    }

    /// <summary>
    /// Sells every matching item the seller carries to the trader at the market's unit price, as far as the shopkeeper's purse goes; the units
    /// sold.
    /// </summary>
    int Sell(World world, int slot, CharacterId trader, string text)
    {
        var table = world.Characters;
        if (table.Cold(slot) is not { Inventory: { } carried } cold) return 0;
        if (!table.TryResolveNext(trader, out int t) || table.Cold(t) is not { } theirs) return 0;
        if (TradeSystem.ShopOf(world, theirs) is not { } shop || world.Squads.Find(theirs.SquadId) is not { } squad) return 0;
        if (DialogueOf(world) is { } talks && !CanTrade(world, talks, t)) return 0;
        if (world.Systems.OfType<TradeSystem>().FirstOrDefault() is not { } trade) return 0;

        var market = trade.Market(world);
        long total = 0;
        int count = 0;
        foreach (var item in carried.All().Where(i => FromStorage(i, text)).ToList())
        {
            int unit = market.UnitPrice(item, true, shop.Terms, cold.Faction);
            if (unit <= 0) continue;

            int units = (int)Math.Min(item.Quantity, squad.Money / unit);
            int sold = 0;
            while (sold < units && carried.RemoveOne(item)) sold++;

            long price = (long)unit * sold;
            squad.Money -= price;
            world.Player.Money += price;
            total += price;
            count += sold;
        }

        var who = table.IdOf(slot);
        log($"seller {who.Slot} sold {count} for {total}");
        if (count > 0) _totals[who] = (_totals.GetValueOrDefault(who).Cats + total, _totals.GetValueOrDefault(who).Items + count);
        Chatter.Say(world, who, count > 0 ? $"Sold {count} for {total} cats." : "The trader can't afford it.");
        return count;
    }

    /// <summary>
    /// Ends an errand: the seller stands, waits <paramref name="cooldown"/> game hours, and the chooser picks its next job (this one again when
    /// there is more to sell).
    /// </summary>
    void Finish(World world, int slot, CharacterId who, double cooldown)
    {
        _errands.Remove(who);
        _cutAt.Remove(who);
        _cool[who] = world.GameHours + cooldown;
        TaskStart.Stand(world.Characters, slot);
        if (world.Characters.Cold(slot) is { } cold) DecisionSystem.Request(cold);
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
        string text = $"{trip} takes longer than the {limit:0.##}h trip time limit, so this will probably fail again. Raise the time limit, choose a closer trader or turn the limit off. Trying again in {FaultRetry:0} h.";
        _fault[who] = (ConfigOf(world, who).Serialize(), text, world.GameHours + FaultRetry);
        world.Post($"{world.Characters.NameOf(who)} (seller): {text}");
        log($"seller {who.Slot} stopped: {text}");
    }

    /// <summary>
    /// Stops the job with a reason shown as STOPPED in the panel (and kept for <paramref name="hours"/> game hours).
    /// </summary>
    void Halt(World world, CharacterId who, string text, double hours)
    {
        _fault[who] = (ConfigOf(world, who).Serialize(), text, world.GameHours + hours);
        world.Post($"{world.Characters.NameOf(who)} (seller): {text}");
        log($"seller {who.Slot} stopped: {text}");
    }

    /// <summary>
    /// Stops the job (<see cref="Halt"/>) and walks the character to <paramref name="to"/> (the city side, not out in the open) before it rests there; one
    /// already there, or with nowhere to go, just rests.
    /// </summary>
    void Retreat(World world, int slot, CharacterId who, Errand errand, Vector3? to, string? text)
    {
        if (text is not null)
        {
            Halt(world, who, text, ChaseRest);
            errand.Halted = text;
        }

        if (to is not { } point || Flat(world.Characters.Next[slot].Position, point) <= BuildingReach)
        {
            Finish(world, slot, who, 0);
            return;
        }

        errand.Retreat = true;
        errand.RetreatTo = point;
        errand.Home = true;
        errand.Fetched = false;
        errand.Door = false;
        errand.WorkUntil = double.NaN;
        errand.Leg = -1;
        errand.StuckSince = double.NaN;
        errand.Rest = 0;
        Walk(world, slot, errand);
    }

    /// <summary>
    /// A trip cut short away from the storage (the trader is gone, closed, broke or too far): the character walks back to the storage and rests there
    /// for <paramref name="rest"/> game hours; one already at the storage, or whose storage is gone, just rests.
    /// </summary>
    void GoHome(World world, int slot, CharacterId who, Errand errand, double rest)
    {
        errand.Rest = rest;
        var storage = world.Buildings.Find(errand.Site)?.Position;
        if (errand.Home || storage is not { } home || Flat(world.Characters.Next[slot].Position, home) <= BuildingReach)
        {
            Finish(world, slot, who, rest);
            return;
        }

        errand.Home = true;
        errand.Fetched = false;
        errand.WorkUntil = double.NaN;
        Walk(world, slot, errand);
    }

    /// <summary>
    /// Walks the seller to its current stop on the job's row.
    /// </summary>
    static void Walk(World world, int slot, Errand errand)
    {
        if (StopPoint(world, errand) is not { } point) return;

        errand.Walked = point;
        TaskStart.Start(world, slot, new TaskRequest(CharacterTask.GoTo, SellJob.Type, TaskSource.Job) { Point = point, Job = errand.Job });
    }

    /// <summary>
    /// Stands the seller working at its stop on the job's row.
    /// </summary>
    static void Work(World world, int slot, Errand errand) =>
        TaskStart.Start(world, slot, new TaskRequest(CharacterTask.Idle, SellJob.Type, TaskSource.Job) { Job = errand.Job });

    #endregion

    #region Reading

    /// <summary>
    /// Why a seller at a storage cannot run now (no goods, no trader, an empty setting); null when it can.
    /// </summary>
    Block? Missing(World world, int slot, string site)
    {
        var who = world.Characters.IdOf(slot);
        string list = ItemOf(world, who);
        if (list.Length == 0) return new("no item set (use the $ button to access the configuration)", null);
        if (world.Characters.Cold(slot)?.Inventory is null) return new("the seller has no inventory", null);

        var machine = world.Machines.Find(site);
        if (!Has(world, slot, site, Pick(world, slot, site)))
        {
            _drain.Remove(site);
            string text = machine is null ? $"storage {site} not found" : machine.Storage is null ? "that building has no storage grid"
                : $"none of \"{list}\" in the storage or on the seller";
            return new(text, machine?.Storage is null ? null : string.Join(", ", Entries(list).Select(e => SellEntry.Cached(e).Label)));
        }

        var waits = SalesSettings.Current;
        if ((waits.MinItemsOn || waits.MinValueOn || waits.NearlyFullOn || waits.FullLoadOn)
            && !(SalesSettings.Current.DrainStorage && _drain.Contains(site))
            && !(world.Characters.Cold(slot)?.Inventory?.All().Any(i => Entries(list).Any(e => FromStorage(i, e))) ?? false))
        {
            if (waits.MinItemsOn)
            {
                int have = Entries(list).Sum(e => StorageUnits(world, site, e));
                if (have < waits.MinItems) return new($"waiting for {waits.MinItems} items to sell in the storage ({have} now)", "items to sell");
            }

            if (waits.MinValueOn && LoadValue(world, slot, site, list) is var value && value < waits.MinValue)
                return new($"waiting for a load worth {waits.MinValue} cats ({value} now)", "a load worth selling");

            if (waits.FullLoadOn && FullLoadGap(world, slot, site, list) is var gap && gap > 0)
                return new($"waiting for enough items to fill the seller's inventory ({gap} cells short)", "a full load");

            if (waits.NearlyFullOn && FreeSlots(world, site) is var free && free > waits.NearlyFullSlots)
                return new($"waiting until the storage has {waits.NearlyFullSlots} free slots or fewer ({free} now)", "a fuller storage");
        }

        if (ChooseTrader(world, slot, out string why) is not null) return null;
        if (DoorTrader(world, slot, site) is not null) return null;

        return new(why, ConfigOf(world, who).Trader == 0 ? "traders to sell to" : "trader gold");
    }

    /// <summary>
    /// A reason a seller cannot run: its text, and the items it is out of (null: another cause).
    /// </summary>
    readonly record struct Block(string Text, string? Item);

    /// <summary>
    /// The decision answer for a block: no, with the engine's stuck cause set so the jobs list shows it red with the reason on hover.
    /// </summary>
    static DecisionCheck Blocked(Block block) => StuckMark.Apply(DecisionCheck.No(block.Text), block.Item ?? block.Text);

    /// <summary>
    /// The debug row's answer: each seller's job and why it runs or waits.
    /// </summary>
    public string Describe(World world)
    {
        var table = world.Characters;
        var lines = new List<string> { $"default item \"{SalesSettings.Current.ItemText}\"" };
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            if (table.Cold(slot) is not { IsPlayer: true, Jobs: { Count: > 0 } jobs } || !table.Next[slot].Alive) continue;

            for (int k = 0; k < jobs.Count; k++)
            {
                if (jobs[k].Type != SellJob.Type || jobs[k].Site is not { } site) continue;

                var who = table.IdOf(slot);
                lines.Add($"seller {slot} item \"{ItemOf(world, who)}\" at {site}: {Missing(world, slot, site)?.Text ?? "can run"}; errand {(_errands.ContainsKey(who) ? "yes" : "no")}");
            }
        }

        return lines.Count == 1 ? lines[0] + "; no seller has the job" : string.Join("; ", lines);
    }

    /// <summary>
    /// The least money a trader must have for the seller to go to him.
    /// </summary>
    public const long MinMoney = 20;

    /// <summary>
    /// Picks the errand's trader: the chosen one while he has money, else the nearest with money when the seller allows it. False when there is none.
    /// </summary>
    bool PickTrader(World world, int slot, Errand errand)
    {
        if (ChooseTrader(world, slot, out _) is not { } trader) return false;

        if (trader != errand.Trader) errand.Visited++;
        errand.Trader = trader;
        return true;
    }

    /// <summary>
    /// The trader a seller would sell to now: the chosen one while he has money, else the nearest with money when the seller allows it (and the nearest
    /// when none is chosen only if that is switched on); null, with <paramref name="why"/>, when there is none.
    /// </summary>
    CharacterId? ChooseTrader(World world, int slot, out string why)
    {
        var found = ChooseTraderCore(world, slot, out why);
        var me = world.Characters.IdOf(slot);
        // only a seller about to set out is asked about, never one on its way
        if (_errands.ContainsKey(me)) return found;

        return FarTowns.Check(world, slot, me, found, _far, ref why, log);
    }

    readonly Dictionary<CharacterId, FarTowns.Offer> _far = [];

    /// <summary>
    /// The player's answer: walk to the town (the normal search runs when it is there and its people are loaded), or go on to the far trader.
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
                if (JobAt(world, slot, k) is not { Site: { } site } job || job.Type != SellJob.Type) continue;

                var errand = new Errand(k, site) { Base = table.Next[slot].Position };
                _errands[answer.Who] = errand;
                _cutAt.Remove(answer.Who);
                log($"seller {slot} walks to {offer.Town} to look for traders");
                Retreat(world, slot, answer.Who, errand, offer.Pos, null);
                return;
            }
        }

        DecisionSystem.Request(cold);
    }

    CharacterId? ChooseTraderCore(World world, int slot, out string why)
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

            Danger.Start(slot);
            if (NearestTrader(world, slot, from, config, TownRule(world, config, from, null)) is { } any) return any;

            why = Diagnose(world, slot, from, config, TownRule(world, config, from, null));
            return null;
        }

        var chosen = world.LastingIds.Find(new LastingId(config.Trader));
        if (!chosen.IsNone && world.Characters.TryResolveNext(chosen, out int t))
        {
            // the chosen trader is looked at once per recheck interval after he was found broke; in between the nearest trader is used
            if (!_skip.TryGetValue(me, out double until) || world.GameHours >= until)
            {
                if (Pays(world, t, slot))
                {
                    _skip.Remove(me);
                    return chosen;
                }

                // a closed shop is looked at again every few game minutes, so the seller goes back to it as soon as it opens
                _skip[me] = world.GameHours + (IsOpen(world, t) ? config.RecheckHours : EmptyCheck);
            }
        }

        string town = TownRule(world, config, from, chosen.IsNone || !world.Characters.TryResolveNext(chosen, out int c) ? null : world.Characters.Next[c].Position);
        Danger.Start(slot);
        if (config.Nearest && NearestTrader(world, slot, from, config, town) is { } near) return near;

        bool shut = !chosen.IsNone && world.Characters.TryResolveNext(chosen, out int shutSlot) && !IsOpen(world, shutSlot);
        bool caravan = !chosen.IsNone && world.Characters.TryResolveNext(chosen, out int caravanSlot) && SalesSystem.Wanders(world, caravanSlot);
        string? unsafeWhy = !chosen.IsNone && world.Characters.TryResolveNext(chosen, out int unsafeSlot) ? Danger.Reason(world, unsafeSlot, slot) : null;
        bool gone = chosen.IsNone || !world.Characters.TryResolveNext(chosen, out _);
        bool dead = !gone && world.Characters.TryResolveNext(chosen, out int deadSlot) && !world.Characters.Next[deadSlot].Alive;
        why = $"{(chosen.IsNone ? "its trader" : world.Characters.NameOf(chosen))} {(dead ? "is dead, choose another trader" : gone ? "is not loaded or no longer exists, so this waits until he is" : caravan ? "is a wandering caravan, not in any town: it never stands still to be sold to" : unsafeWhy is not null ? "is unsafe: " + unsafeWhy : shut ? "is closed" : "has no money left")}" + (config.Nearest ? " and no other trader can pay" : " (to try another trader meanwhile, switch on \"Chosen trader closed or broke: use the nearest trader\" in the $ configuration)") + (Danger.Summary(slot) is { } skippedNear ? $" ({skippedNear})" : "");
        return null;
    }

    /// <summary>
    /// Whether the character at <paramref name="slot"/> is a living shopkeeper whose shop is open right now.
    /// </summary>
    static bool IsOpen(World world, int slot)
    {
        var table = world.Characters;
        if (table.Cold(slot) is not { IsPlayer: false } cold || !table.Next[slot].Alive) return false;
        if (TradeSystem.ShopOf(world, cold) is null) return false;
        return DialogueOf(world) is not { } dialogue || CanTrade(world, dialogue, slot);
    }

    /// <summary>
    /// Whether the seller's chosen trader exists but is closed now.
    /// </summary>
    static bool ChosenClosed(World world, CharacterId who)
    {
        var chosen = world.LastingIds.Find(new LastingId(ConfigOf(world, who).Trader));
        return !chosen.IsNone && world.Characters.TryResolveNext(chosen, out int t) && !IsOpen(world, t);
    }

    /// <summary>
    /// Whether the character at <paramref name="slot"/> is a shopkeeper who talks trade and has money.
    /// </summary>
    /// <summary>
    /// Whether the shopkeeper is not in any town: a wandering caravan, which never stands still to be sold to.
    /// </summary>
    public static bool Wanders(World world, int slot)
    {
        var (id, name) = TownOf(world, world.Characters.Next[slot].Position);
        return id.Length == 0 && name.Length == 0;
    }

    static bool Pays(World world, int slot, int me)
    {
        var table = world.Characters;
        if (table.Cold(slot) is not { IsPlayer: false } cold || !table.Next[slot].Alive) return false;
        if (TradeSystem.ShopOf(world, cold) is null) return false;
        if (DialogueOf(world) is { } dialogue && !CanTrade(world, dialogue, slot)) return false;

        if (world.Squads.Find(cold.SquadId) is not { } squad || squad.Money < MinMoney) return false;
        if (Wanders(world, slot)) return false;

        return Danger.Allows(world, slot, me);
    }

    /// <summary>
    /// Why no trader can be sold to: the shopkeepers in the loaded world counted by what rules each out (closed, broke, unsafe, too far, in another
    /// town, being avoided), so the wait reason says what is true.
    /// </summary>
    static string Diagnose(World world, int me, Vector3 from, SellerConfig config, string town)
    {
        var table = world.Characters;
        var dialogue = DialogueOf(world);
        int total = 0, closed = 0, broke = 0, wander = 0, unsafeCount = 0, far = 0, other = 0, away = 0;
        string? sample = null;
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            if (table.Cold(slot) is not { IsPlayer: false } cold || !table.Next[slot].Alive || TradeSystem.ShopOf(world, cold) is null) continue;

            total++;
            if (dialogue is not null && !CanTrade(world, dialogue, slot))
            {
                // only characters with a Talk option can trade: guards, animals and the like are not shopkeepers at all, so not counted
                if (!LikelyShopkeeper(world, dialogue, slot)) total--;
                else closed++;
            }
            else if (world.Squads.Find(cold.SquadId) is not { } squad || squad.Money < MinMoney) broke++;
            else if (Wanders(world, slot)) wander++;
            else if (Danger.Reason(world, slot, me) is { } reason)
            {
                unsafeCount++;
                sample ??= reason;
            }
            else if (s_barred.TryGetValue((table.IdOf(me), table.IdOf(slot)), out double until) && world.GameHours < until) away++;
            else if (config.MaxDistance > 0 && Flat(table.Next[slot].Position, from) > config.MaxDistance) far++;
            else if (town.Length > 0 && TownOf(world, table.Next[slot].Position).Id != town) other++;
        }

        if (total == 0) return "no shopkeeper is loaded around, so this will not continue until one is (only shopkeepers in the loaded area can be seen)";

        var parts = new List<string>();
        if (closed > 0) parts.Add($"{closed} closed");
        if (broke > 0) parts.Add($"{broke} without money");
        if (wander > 0) parts.Add($"{wander} caravans");
        if (unsafeCount > 0) parts.Add($"{unsafeCount} unsafe");
        if (away > 0) parts.Add($"{away} walked off");
        if (far > 0) parts.Add($"{far} too far");
        if (other > 0) parts.Add($"{other} in another town");
        return $"no trader to sell to: {(parts.Count > 0 ? string.Join(", ", parts) : "none usable")}" + (sample is not null ? $". Unsafe: {sample}" : "");
    }

    /// <summary>
    /// The id of the town the seller's own picks must stand in (empty for any): the one the seller's town setting names, or for "the chosen trader's
    /// town" the town the chosen trader (else the seller) stands in.
    /// </summary>
    static string TownRule(World world, SellerConfig config, Vector3 seller, Vector3? chosen) => config.Town switch
    {
        "" => "",
        SellerConfig.ChosenTown => TownOf(world, chosen ?? seller).Id,
        var own => own,
    };

    /// <summary>
    /// The nearest trader with money that the seller's rules allow (within its distance limit and in its town).
    /// </summary>
    CharacterId? NearestTrader(World world, int me, Vector3 from, SellerConfig config, string town)
    {
        var table = world.Characters;
        CharacterId? best = null;
        float bestDistance = float.MaxValue;
        var skipped = new List<(float Distance, string Text)>();
        // the list of turned-down shopkeepers is only for the log (at most every half hour), so its texts are only built then
        bool logging = !_skipLogged.TryGetValue(me, out double lastLogged) || world.GameHours >= lastLogged + 0.5;
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            if (!Pays(world, slot, me))
            {
                if (logging && WhyNot(world, slot, me) is { } no) skipped.Add((Flat(table.Next[slot].Position, from), no));
                continue;
            }

            if (s_barred.TryGetValue((table.IdOf(me), table.IdOf(slot)), out double barredUntil) && world.GameHours < barredUntil)
            {
                if (logging) skipped.Add((Flat(table.Next[slot].Position, from), $"{table.NameOf(table.IdOf(slot))} ({TownOf(world, table.Next[slot].Position).Name}): barred after a chase until game hour {barredUntil:0.0}"));
                continue;
            }

            var there = table.Next[slot].Position;
            if (config.MaxDistance > 0 && Flat(there, from) > config.MaxDistance) continue;
            if (town.Length > 0 && TownOf(world, there).Id != town) continue;

            float distance = Flat(table.Next[slot].Position, from);
            if (distance >= bestDistance) continue;

            bestDistance = distance;
            best = table.IdOf(slot);
        }

        LogSkipped(world, me, best, bestDistance, skipped);
        return best;
    }

    /// <summary>
    /// Game hour each seller's skipped-trader list was last logged (at most every half hour).
    /// </summary>
    readonly Dictionary<int, double> _skipLogged = [];

    /// <summary>
    /// Logs the shopkeepers nearer than the pick that the search turned down, and why (diagnosis: "why not the nearer town").
    /// </summary>
    void LogSkipped(World world, int me, CharacterId? best, float bestDistance, List<(float Distance, string Text)> skipped)
    {
        if (_skipLogged.TryGetValue(me, out double last) && world.GameHours < last + 0.5) return;

        _skipLogged[me] = world.GameHours;
        string pick = best is { } b ? $"{world.Characters.NameOf(b)} at {bestDistance:0}" : "nobody";
        var near = skipped.Where(x => x.Distance < bestDistance).OrderBy(x => x.Distance).Take(12).ToList();
        log($"seller {me} nearest search: picked {pick}; {near.Count} nearer shopkeepers skipped" + (near.Count == 0 ? "" : ": " + string.Join(" | ", near.Select(x => $"{x.Distance:0} {x.Text}"))));
    }

    /// <summary>
    /// Whether the character can be traded with right now: the game's own trade test (<c>TradeSystem.CanOpen</c>, which is not public) is that it
    /// offers Trade and is up, awake, not fighting and not caged. A shopkeeper asleep in bed counts as closed (around 23:00 to 06:00, by trader).
    /// </summary>
    public static bool CanTrade(World world, DialogueSystem dialogue, int slot) =>
        dialogue.Trades(world, slot) && world.Characters.Cold(slot) is { } c
        && c.Medical is not { Incapacitated: true } && !c.InCombat && !c.IsImprisoned
        && !Meitou.Simulation.Carrying.CarrySystem.Asleep(world.Characters, slot);

    /// <summary>
    /// Whether a character who does not trade right now is probably a shopkeeper anyway: only characters with a Talk option can trade, and one that
    /// spawns in a building (its squad's home or shop building) is a shopkeeper far more often than the guards, animals and passers-by that talk.
    /// </summary>
    public static bool LikelyShopkeeper(World world, DialogueSystem dialogue, int slot) =>
        dialogue.Trades(world, slot) || dialogue.CanTalk(world, slot) && world.Characters.Cold(slot) is { } cold && world.Squads.Find(cold.SquadId) is { } squad
        && (squad.HomeBuilding is not null || squad.Shop is { Building: not null }) && !Recruitable(world, slot);

    /// <summary>
    /// Whether the character has a dialogue line that makes it join the player's squad (the game's own test, as the debug menu's Recruit row uses it):
    /// mercenaries, bar patrons and the like do, shopkeepers and barmen do not.
    /// </summary>
    static bool Recruitable(World world, int slot)
    {
        if (PopulationOf(world)?.Data is not { } data) return false;

        string? why = DialogueSystem.RecruitRefusal(world, data, world.Characters.IdOf(slot));
        return why is null || why == "you have no squad" || why == "your squad is full";
    }

    /// <summary>
    /// The first check of <see cref="Pays"/> that turns the shopkeeper down, spelled out; null when it is not a shopkeeper at all.
    /// </summary>
    static string? WhyNot(World world, int slot, int me)
    {
        var table = world.Characters;
        if (table.Cold(slot) is not { IsPlayer: false } cold || !table.Next[slot].Alive) return null;
        if (TradeSystem.ShopOf(world, cold) is null) return null;

        string name = $"{table.NameOf(table.IdOf(slot))} ({TownOf(world, table.Next[slot].Position).Name})";
        if (DialogueOf(world) is { } dialogue && !CanTrade(world, dialogue, slot))
            return LikelyShopkeeper(world, dialogue, slot) ? $"{name}: closed{(Meitou.Simulation.Carrying.CarrySystem.Asleep(table, slot) ? " (asleep)" : "")}" : null;
        if (world.Squads.Find(cold.SquadId) is not { } squad) return $"{name}: no squad";
        if (squad.Money < MinMoney) return $"{name}: broke ({squad.Money})";
        if (Wanders(world, slot)) return $"{name}: wandering caravan";

        return Danger.Reason(world, slot, me) is { } why ? $"{name}: unsafe, {why}" : null;
    }

    /// <summary>
    /// Whether an item is one the sellers handle: any loose item (clothing, armour, weapons and goods alike; not worn, not a bag) whose name has the setting's text.
    /// </summary>
    /// <summary>
    /// The mark the seller puts on the units it takes out of a storage, so it sells only those: not what the character wears, nor what it carried
    /// itself.
    /// </summary>
    const string Taken = "1";

    /// <summary>
    /// Whether an item the seller carries is one it took from its storage for <paramref name="text"/> (or, with the setting on, any it carries that the entry sells).
    /// </summary>
    static bool FromStorage(ItemInstance item, string text) =>
        Matches(item, text) && (item.TagOf(TradeJobsMod.Id) == Taken || SalesSettings.Current.SellCarried && SellEntry.Cached(text).Allows(item));

    static bool Matches(ItemInstance item, string text) =>
        text.Length > 0 && item.Contents is null
        && !InventoryCommands.IsEquipmentSection(item.Section)
        && SellEntry.Cached(text).Covers(item)
        && !NeverList.Blocks(item);

    /// <summary>
    /// The seller's list, in priority order: the entries of its item text, separated by commas.
    /// </summary>
    static string[] Entries(string text) =>
        text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(e => e[0] != '!').ToArray();

    /// <summary>
    /// The free cells of what the seller can carry in (an estimate): its main grid, the worn backpack and any bag it carries.
    /// </summary>
    static int CarryRoom(Inventory carried, int fw, int fh) => Space.CarryRoom(carried, fw, fh);

    /// <summary>
    /// The smallest item (width and height) of the storage that the list's entries let the seller sell.
    /// </summary>
    static (int Width, int Height) SellFootprint(Inventory grid, string list) =>
        Space.Footprint(Entries(list).SelectMany(text => { var entry = SellEntry.Cached(text); return grid.Items.Where(i => Matches(i, text) && entry.Allows(i)); }));

    /// <summary>
    /// The cells an item covers in a grid.
    /// </summary>
    static int Cells(ItemInstance item) => Math.Max(1, item.Width) * Math.Max(1, item.Height);

    /// <summary>
    /// The free cells of the storage (an estimate: the grid's cells less the cells its items cover).
    /// </summary>
    static int FreeSlots(World world, string site)
    {
        if (world.Machines.Find(site)?.Storage is not { } grid) return 0;

        var (fw, fh) = Space.Footprint(grid.Items);
        return Space.Usable(grid, fw, fh);
    }

    /// <summary>
    /// How many cells short the sellable stacks in the storage are of filling the seller's free inventory space (0 or less: enough; an estimate).
    /// </summary>
    static int FullLoadGap(World world, int slot, string site, string list)
    {
        if (world.Machines.Find(site)?.Storage is not { } grid || world.Characters.Cold(slot)?.Inventory is not { } carried) return 0;

        var (fw, fh) = SellFootprint(grid, list);
        int room = CarryRoom(carried, fw, fh);
        int cells = 0;
        foreach (string text in Entries(list))
        {
            var entry = SellEntry.Cached(text);
            var matching = grid.Items.Where(i => Matches(i, text) && entry.Allows(i)).ToList();
            int allow = Math.Max(0, matching.Sum(i => i.Quantity) - entry.Keep);
            foreach (var item in matching)
            {
                int want = Math.Min(item.Quantity, allow);
                if (want <= 0) break;

                allow -= want;
                cells += Cells(item);
            }
        }

        return room - cells;
    }

    /// <summary>
    /// What a load is worth: of the sellable stacks in the storage, the best value for their cells first, as many as the seller's free cells hold
    /// (an estimate: the items' plain values, not a trader's prices).
    /// </summary>
    static long LoadValue(World world, int slot, string site, string list)
    {
        if (world.Machines.Find(site)?.Storage is not { } grid || world.Characters.Cold(slot)?.Inventory is not { } carried) return 0;
        if (world.Systems.OfType<TradeSystem>().FirstOrDefault() is not { } trade) return 0;

        var market = trade.Market(world);
        var (fw, fh) = SellFootprint(grid, list);
        int room = CarryRoom(carried, fw, fh);
        var stacks = new List<(double Value, int Cells)>();
        foreach (string text in Entries(list))
        {
            var entry = SellEntry.Cached(text);
            var matching = grid.Items.Where(i => Matches(i, text) && entry.Allows(i)).ToList();
            int allow = Math.Max(0, matching.Sum(i => i.Quantity) - entry.Keep);
            foreach (var item in matching)
            {
                int want = Math.Min(item.Quantity, allow);
                if (want <= 0) break;

                allow -= want;
                stacks.Add((Convert.ToDouble(market.UnitValue(item)) * want, Cells(item)));
            }
        }

        double total = 0;
        foreach (var (value, cells) in stacks.OrderByDescending(s => s.Value / s.Cells))
        {
            if (cells > room) continue;

            room -= cells;
            total += value;
        }

        return (long)total;
    }

    /// <summary>
    /// The units of an entry's items in the storage that may be sold (above the units to keep).
    /// </summary>
    static int StorageUnits(World world, string site, string text)
    {
        var entry = SellEntry.Cached(text);
        int units = world.Machines.Find(site)?.Storage?.Items.Where(i => Matches(i, text) && entry.Allows(i)).Sum(i => i.Quantity) ?? 0;
        return Math.Max(0, units - entry.Keep);
    }

    /// <summary>
    /// Whether the seller or the storage holds an item matching <paramref name="text"/>.
    /// </summary>
    static bool Has(World world, int slot, string site, string text)
    {
        if (text.Length == 0) return false;
        if (world.Characters.Cold(slot)?.Inventory?.All().Any(i => FromStorage(i, text)) ?? false) return true;

        var entry = SellEntry.Cached(text);
        int units = world.Machines.Find(site)?.Storage?.Items.Where(i => Matches(i, text) && entry.Allows(i)).Sum(i => i.Quantity) ?? 0;
        return units > entry.Keep;
    }

    /// <summary>
    /// The first entry of the seller's list that something is left of (on the seller or in the storage); the first entry when none is.
    /// </summary>
    static string Pick(World world, int slot, string site)
    {
        var entries = Entries(ItemOf(world, world.Characters.IdOf(slot)));
        foreach (string entry in entries)
        {
            if (Has(world, slot, site, entry)) return entry;
        }

        return entries.Length > 0 ? entries[0] : "";
    }

    /// <summary>
    /// The text a seller's items must have in their name: the seller's own (saved with the character), else the Item to sell setting.
    /// </summary>
    public static string ItemOf(World world, CharacterId who) =>
        ConfigOf(world, who).List is { Length: > 0 } own ? own : SalesSettings.Current.ItemText;

    /// <summary>
    /// The seller's saved settings.
    /// </summary>
    public static SellerConfig ConfigOf(World world, CharacterId who) => SellerConfig.Parse(world.CharacterTags.Get(who, TradeJobsMod.Id));

    /// <summary>
    /// The character's job <paramref name="k"/>; null past the list.
    /// </summary>
    static Meitou.Simulation.Production.PermaJob? JobAt(World world, int slot, int k) =>
        world.Characters.Cold(slot)?.Jobs is { } jobs && (uint)k < (uint)jobs.Count ? jobs[k] : null;

    /// <summary>
    /// Whether the character's last start was the seller row's, from a job.
    /// </summary>
    static bool OnRow(World world, int slot) =>
        world.Characters.Cold(slot)?.Running is { Source: TaskSource.Job } run && run.Row == SellJob.Type;

    /// <summary>
    /// The distance on the ground plane.
    /// </summary>
    static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));

    #endregion
}
