using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Network;

namespace TradeJobs;

/// <summary>
/// Gives the world the settings its trading reads (<see cref="SalesSettings.GetSynced"/>).
/// </summary>
public sealed record SetSyncedCommand(string[] Values) : SimCommand, IPausedCommand;

/// <summary>
/// What the interface reads of one job system (the seller's or the buyer's): the shopkeepers, the item texts, the stats lines and the clicked
/// trader. Made from the system's own published data and carried to the players of a multiplayer game as a snapshot extra.
/// </summary>
sealed class TradeView
{
    /// <summary>
    /// Tells one world's system from another's, so a window never shows the data of a world it was not opened in.
    /// </summary>
    public int Epoch { get; init; }

    /// <summary>
    /// Counts the publishes a refresh command made.
    /// </summary>
    public int Stamp { get; init; }

    public SalesSystem.TraderInfo[] Traders { get; init; } = [];

    public IReadOnlyDictionary<ulong, string> Items { get; init; } = new Dictionary<ulong, string>();

    public IReadOnlyDictionary<ulong, TradeStats> Stats { get; init; } = new Dictionary<ulong, TradeStats>();

    public CharacterId? InspectedTrader { get; init; }

    /// <summary>
    /// The lasting ids of the sellers whose storage is a Fiefdom town stock.
    /// </summary>
    public ulong[] StockSellers { get; init; } = [];
}

/// <summary>
/// The snapshot extra: both views and the stats panel's log.
/// </summary>
sealed class TradeExtra(TradeView? sell, TradeView? buy, TradeLog.Entry[] log, string[] synced)
{
    public string[] Synced { get; } = synced;

    public TradeView? Sell { get; } = sell;

    public TradeView? Buy { get; } = buy;

    public TradeLog.Entry[] Log { get; } = log;
}

/// <summary>
/// The newest view the interface has seen, from the world snapshot (on the host and on a joined player alike).
/// </summary>
static class TradeViews
{
    static TradeExtra? s_extra;

    /// <summary>
    /// The seller's view; null until a snapshot with one arrived.
    /// </summary>
    public static TradeView? Sell => s_extra?.Sell;

    /// <summary>
    /// The buyer's view; null until a snapshot with one arrived.
    /// </summary>
    public static TradeView? Buy => s_extra?.Buy;

    /// <summary>
    /// Whether this game is a joined player's. The server's own seat is 0 and the host's game is the first remote seat (1), so a seat of 2 or more is a joiner's.
    /// </summary>
    public static bool IsJoiner => s_extra is not null && s_seat >= 2;

    static int s_seat;

    /// <summary>
    /// A character's log lines, newest first.
    /// </summary>
    public static TradeLog.Entry[] LogOf(string who)
    {
        if (s_extra is not { } extra) return [];

        if (s_logWho == who && ReferenceEquals(s_logFrom, extra)) return s_logLines;

        s_logWho = who;
        s_logFrom = extra;
        s_logLines = extra.Log.Where(e => e.Who == who).ToArray();
        return s_logLines;
    }

    static string s_logWho = "";
    static TradeExtra? s_logFrom;
    static TradeLog.Entry[] s_logLines = [];

    /// <summary>
    /// Takes the extra of a snapshot (the interface calls this every frame it has one; it only compares a reference).
    /// </summary>
    public static void Feed(WorldSnapshot snapshot)
    {
        if (snapshot.Extra<TradeExtra>() is not { } extra)
        {
            Note("noextra", "diag: snapshot has no trade extra (seat " + snapshot.Viewer.SeatId + ")");
            return;
        }

        if (s_extra is null) s_context?.Log("diag: trade extra received, seat " + snapshot.Viewer.SeatId + ", sell " + (extra.Sell is null ? "none" : "stamp " + extra.Sell.Stamp) + ", buy " + (extra.Buy is null ? "none" : "stamp " + extra.Buy.Stamp));

        s_extra = extra;
        s_seat = snapshot.Viewer.SeatId;
        SyncSynced(extra.Synced);
        s_inspected = null;
        foreach (var character in snapshot.Characters)
        {
            if (!character.Inspected) continue;

            s_inspected = character.Id;
            break;
        }
    }

    static CharacterId? s_inspected;
    static readonly Dictionary<string, long> s_noted = [];

    /// <summary>
    /// Logs a diagnostic line at most once in ten seconds per key.
    /// </summary>
    public static void Note(string key, string text)
    {
        long now = Environment.TickCount64;
        if (s_noted.TryGetValue(key, out long at) && now - at < 10_000) return;

        s_noted[key] = now;
        s_context?.Log(text);
    }

    /// <summary>
    /// The shopkeeper this player has clicked (inspected) among a view's traders, for the interface's trader pick. It is read from the player's own
    /// snapshot, since each seat inspects for itself.
    /// </summary>
    public static CharacterId? Inspected(TradeView? view) =>
        s_inspected is { } id && view is not null && view.Traders.Any(t => t.Id == id) ? id : null;

    static string[]? s_appliedSynced;
    static long s_holdSyncedUntil;

    /// <summary>
    /// Keeps this game's menu and the world's settings the same for the ones the world's trading reads: what the world holds is shown in the menu, and a
    /// change made in the menu is sent to the world (then not overwritten for a moment, while it is on its way).
    /// </summary>
    static void SyncSynced(string[] incoming)
    {
        var settings = SalesSettings.Current;
        var local = settings.GetSynced();
        long now = Environment.TickCount64;
        if (s_appliedSynced is not { } applied)
        {
            settings.SetSynced(incoming);
            s_appliedSynced = settings.GetSynced();
            return;
        }

        if (!local.AsSpan().SequenceEqual(applied))
        {
            if (s_context is { } context) context.Enqueue(new SetSyncedCommand(local) { Tick = context.Tick });
            s_appliedSynced = local;
            s_holdSyncedUntil = now + 3000;
            return;
        }

        if (!incoming.AsSpan().SequenceEqual(applied) && now > s_holdSyncedUntil)
        {
            settings.SetSynced(incoming);
            s_appliedSynced = settings.GetSynced();
        }
    }

    static ModContext? s_context;

    /// <summary>
    /// Gives the views the mod's context, to send the settings a player changes in the menu to the world that keeps them.
    /// </summary>
    public static void Bind(ModContext context) => s_context = context;

    /// <summary>
    /// Sends a command made for the current tick (the stats panel's buttons).
    /// </summary>
    public static void Send(Func<long, SimCommand> make)
    {
        if (s_context is { } context) context.Enqueue(make(context.Tick));
    }
}

/// <summary>
/// Publishes the views with every snapshot. It rebuilds them only when the systems' own published data changed.
/// </summary>
sealed class TradeViewSource : ISnapshotSource, IPausedCommandHandler, IModSaveData
{
    string[] _synced = [];

    /// <summary>
    /// The settings commands of the tick.
    /// </summary>
    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        foreach (var command in commands)
            if (command is SetSyncedCommand synced) SalesSettings.Current.SetSynced(synced.Values);
    }

    /// <summary>
    /// Writes a marker byte into the save (the trader settings are TraderControls' now; a save made before holds them here, and they are left unread).
    /// </summary>
    public void Write(Stream stream) => stream.WriteByte(0);

    /// <summary>
    /// Takes nothing from the save.
    /// </summary>
    public void Read(Stream stream)
    {
    }

    TradeExtra? _last;
    object? _sellFrom, _sellItems, _sellStats;
    object? _buyFrom, _buyItems, _buyStats;
    int _sellStamp, _buyStamp, _logVersion = -1;
    CharacterId? _sellInspected, _buyInspected;

    public object? Publish(World world)
    {
        var sell = SalesSystem.Latest;
        var buy = BuySystem.Latest;
        if (sell is null && buy is null) TradeViews.Note("pubnull", "diag: publish: no sales or buy system");
        int log = TradeLog.Version;
        var synced = SalesSettings.Current.GetSynced();
        if (_last is not null
            && synced.AsSpan().SequenceEqual(_synced)
            && ReferenceEquals(sell, _sellFrom) && ReferenceEquals(sell?.Items, _sellItems) && ReferenceEquals(sell?.Stats, _sellStats)
            && sell?.Stamp == _sellStamp && sell?.InspectedTrader == _sellInspected
            && ReferenceEquals(buy, _buyFrom) && ReferenceEquals(buy?.Items, _buyItems) && ReferenceEquals(buy?.Stats, _buyStats)
            && buy?.Stamp == _buyStamp && buy?.InspectedTrader == _buyInspected
            && log == _logVersion)
            return _last;

        _sellFrom = sell;
        _sellItems = sell?.Items;
        _sellStats = sell?.Stats;
        _sellStamp = sell?.Stamp ?? 0;
        _sellInspected = sell?.InspectedTrader;
        _buyFrom = buy;
        _buyItems = buy?.Items;
        _buyStats = buy?.Stats;
        _buyStamp = buy?.Stamp ?? 0;
        _buyInspected = buy?.InspectedTrader;
        _logVersion = log;
        _synced = synced;
        _last = new TradeExtra(
            sell is null ? null : new TradeView { Epoch = RuntimeHelpers.GetHashCode(sell), Stamp = sell.Stamp, Traders = [.. sell.Traders], Items = sell.Items, Stats = sell.Stats, InspectedTrader = sell.InspectedTrader, StockSellers = sell.StockSellers },
            buy is null ? null : new TradeView { Epoch = RuntimeHelpers.GetHashCode(buy), Stamp = buy.Stamp, Traders = [.. buy.Traders.Select(t => new SalesSystem.TraderInfo(t.Id, t.Lasting, t.Name, t.Position, t.Money, t.TownId, t.TownName, t.Kind))], Items = buy.Items, Stats = buy.Stats, InspectedTrader = buy.InspectedTrader },
            TradeLog.Snapshot(), synced);
        return _last;
    }
}

/// <summary>
/// Writes and reads the extra for the wire.
/// </summary>
sealed class TradeExtraCodec : ISnapshotExtraCodec<TradeExtra>
{
    const int MaxList = 100_000;

    public void Write(BinaryWriter writer, TradeExtra extra)
    {
        WriteView(writer, extra.Sell);
        WriteView(writer, extra.Buy);
        WriteStrings(writer, extra.Synced);
        writer.Write(extra.Log.Length);
        foreach (var e in extra.Log)
        {
            writer.Write(e.Who ?? "");
            writer.Write(e.Tag ?? "");
            writer.Write(e.Reason ?? "");
            writer.Write(e.Full ?? "");
            writer.Write(e.At.Ticks);
            writer.Write(e.Active);
        }
    }

    public TradeExtra Read(BinaryReader reader)
    {
        var sell = ReadView(reader);
        var buy = ReadView(reader);
        var synced = ReadStrings(reader);
        int count = Count(reader);
        var log = new TradeLog.Entry[count];
        for (int i = 0; i < count; i++)
        {
            string who = reader.ReadString(), tag = reader.ReadString(), reason = reader.ReadString(), full = reader.ReadString();
            log[i] = new TradeLog.Entry(new DateTime(Math.Clamp(reader.ReadInt64(), 0, DateTime.MaxValue.Ticks), DateTimeKind.Utc), who, tag, reason, full, reader.ReadBoolean());
        }

        return new TradeExtra(sell, buy, log, synced);
    }

    public static void WriteStrings(BinaryWriter writer, string[] values)
    {
        writer.Write(values.Length);
        foreach (string value in values) writer.Write(value ?? "");
    }

    public static string[] ReadStrings(BinaryReader reader)
    {
        var values = new string[Count(reader)];
        for (int i = 0; i < values.Length; i++) values[i] = reader.ReadString();
        return values;
    }

    static int Count(BinaryReader reader)
    {
        int count = reader.ReadInt32();
        if (count < 0 || count > MaxList) throw new InvalidDataException("bad count");
        return count;
    }

    static void WriteView(BinaryWriter writer, TradeView? view)
    {
        writer.Write(view is not null);
        if (view is null) return;

        writer.Write(view.Epoch);
        writer.Write(view.Stamp);
        writer.Write(view.Traders.Length);
        foreach (var t in view.Traders)
        {
            writer.Write(t.Id.Slot);
            writer.Write(t.Id.Generation);
            writer.Write(t.Lasting);
            writer.Write(t.Name ?? "");
            writer.Write(t.Position.X);
            writer.Write(t.Position.Y);
            writer.Write(t.Position.Z);
            writer.Write(t.Money);
            writer.Write(t.TownId ?? "");
            writer.Write(t.TownName ?? "");
            writer.Write(t.Kind);
        }

        writer.Write(view.Items.Count);
        foreach (var (key, text) in view.Items)
        {
            writer.Write(key);
            writer.Write(text ?? "");
        }

        writer.Write(view.Stats.Count);
        foreach (var (key, s) in view.Stats)
        {
            writer.Write(key);
            writer.Write(s.Goal ?? "");
            writer.Write(s.Trader ?? "");
            writer.Write(s.Distance ?? "");
            writer.Write(s.Eta ?? "");
            writer.Write(s.Cats);
            writer.Write(s.Items);
            writer.Write(s.EtaHours);
            writer.Write(s.Step);
            writer.Write(s.Offer ?? "");
        }

        writer.Write(view.InspectedTrader is not null);
        if (view.InspectedTrader is { } id)
        {
            writer.Write(id.Slot);
            writer.Write(id.Generation);
        }

        writer.Write(view.StockSellers.Length);
        foreach (ulong lasting in view.StockSellers) writer.Write(lasting);
    }

    static TradeView? ReadView(BinaryReader reader)
    {
        if (!reader.ReadBoolean()) return null;

        int epoch = reader.ReadInt32();
        int stamp = reader.ReadInt32();
        var traders = new SalesSystem.TraderInfo[Count(reader)];
        for (int i = 0; i < traders.Length; i++)
        {
            var id = new CharacterId(reader.ReadInt32(), reader.ReadInt32());
            ulong lasting = reader.ReadUInt64();
            string name = reader.ReadString();
            var at = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            traders[i] = new SalesSystem.TraderInfo(id, lasting, name, at, reader.ReadInt64(), reader.ReadString(), reader.ReadString(), reader.ReadByte());
        }

        var items = new Dictionary<ulong, string>();
        int itemCount = Count(reader);
        for (int i = 0; i < itemCount; i++) items[reader.ReadUInt64()] = reader.ReadString();

        var stats = new Dictionary<ulong, TradeStats>();
        int statCount = Count(reader);
        for (int i = 0; i < statCount; i++)
        {
            ulong key = reader.ReadUInt64();
            stats[key] = new TradeStats(reader.ReadString(), reader.ReadString(), reader.ReadString(), reader.ReadString(), reader.ReadInt64(), reader.ReadInt64(), reader.ReadDouble(), reader.ReadInt32(), reader.ReadString());
        }

        CharacterId? inspected = reader.ReadBoolean() ? new CharacterId(reader.ReadInt32(), reader.ReadInt32()) : null;
        var stockSellers = new ulong[Count(reader)];
        for (int i = 0; i < stockSellers.Length; i++) stockSellers[i] = reader.ReadUInt64();
        return new TradeView { Epoch = epoch, Stamp = stamp, Traders = traders, Items = items, Stats = stats, InspectedTrader = inspected, StockSellers = stockSellers };
    }
}
