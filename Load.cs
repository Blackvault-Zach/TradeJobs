using Meitou.Simulation;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation.Items;

namespace TradeJobs;

/// <summary>
/// What a buyer has bought and not put away yet, or a seller has fetched and not sold yet: counted per kind of item in a note on the character, not
/// marked on the items. A marked item is another item to the game: it stacks with no other, in a pack or a storage, whoever puts it there. Counted
/// goods stay ordinary goods, so they stack, and units used up on the way drop out of the count.
/// </summary>
sealed class Load(string id)
{
    /// <summary>
    /// The buyers' and the sellers' loads.
    /// </summary>
    public static readonly Load Bought = new("tradejobs.buyload"), Fetched = new("tradejobs.sellload");

    /// <summary>
    /// The last note read of each character and what it says.
    /// </summary>
    readonly Dictionary<CharacterId, (string Note, Dictionary<string, int> Units)> _read = [];

    /// <summary>
    /// What makes two items the same goods.
    /// </summary>
    static string Kind(ItemInstance item) => $"{item.Record}|{item.MaterialId}|{item.CompanyId}|{item.Level.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

    Dictionary<string, int>? Read(World world, CharacterId who)
    {
        if (world.CharacterTags.Get(who, id) is not { Length: > 0 } note) return null;
        if (_read.TryGetValue(who, out var known) && known.Note == note) return known.Units;

        var units = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string part in note.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int at = part.LastIndexOf('*');
            if (at > 0 && int.TryParse(part[(at + 1)..], System.Globalization.CultureInfo.InvariantCulture, out int n) && n > 0) units[part[..at]] = n;
        }

        _read[who] = (note, units);
        return units;
    }

    void Write(World world, CharacterId who, Dictionary<string, int> units)
    {
        string note = string.Join(";", units.Where(u => u.Value > 0).Select(u => u.Key + "*" + u.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        world.CharacterTags.Set(who, id, note.Length == 0 ? null : note);
    }

    /// <summary>
    /// Adds <paramref name="units"/> of <paramref name="item"/>'s kind to the character's load (below zero: takes them off).
    /// </summary>
    public void Add(World world, CharacterId who, ItemInstance item, int units)
    {
        if (units == 0) return;

        var next = Read(world, who) is { } now ? new Dictionary<string, int>(now, StringComparer.Ordinal) : new(StringComparer.Ordinal);
        string kind = Kind(item);
        next[kind] = Math.Max(0, next.GetValueOrDefault(kind) + units);
        Write(world, who, next);
    }

    /// <summary>
    /// The units of the character's load it still carries, each stack with the inventory that holds it and how many of it count.
    /// </summary>
    public List<(Inventory Owner, ItemInstance Item, int Units)> Of(World world, int slot)
    {
        var list = new List<(Inventory, ItemInstance, int)>();
        if (Read(world, world.Characters.IdOf(slot)) is not { } noted || world.Characters.Cold(slot)?.Inventory is not { } carried) return list;

        var left = new Dictionary<string, int>(noted, StringComparer.Ordinal);
        foreach (var (owner, item) in Held(carried))
        {
            if (item.Contents is not null || InventoryCommands.IsEquipmentSection(item.Section)) continue;

            string kind = Kind(item);
            int units = Math.Min(item.Quantity, left.GetValueOrDefault(kind));
            if (units <= 0) continue;

            left[kind] -= units;
            list.Add((owner, item, units));
        }

        return list;
    }

    /// <summary>
    /// Takes what is no longer carried (used up, dropped, handed on) out of the character's count.
    /// </summary>
    public void Settle(World world, int slot)
    {
        var who = world.Characters.IdOf(slot);
        if (Read(world, who) is not { } noted) return;

        var carried = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (_, item, units) in Of(world, slot)) carried[Kind(item)] = carried.GetValueOrDefault(Kind(item)) + units;
        if (carried.Count != noted.Count || carried.Any(c => noted.GetValueOrDefault(c.Key) != c.Value)) Write(world, who, carried);
    }

    /// <summary>
    /// Every item of an inventory and of the bags in it, each with the inventory that holds it.
    /// </summary>
    public static IEnumerable<(Inventory Owner, ItemInstance Item)> Held(Inventory root)
    {
        foreach (var item in root.Items.ToList())
        {
            yield return (root, item);
            if (item.Contents is not { } bag) continue;

            foreach (var inner in Held(bag)) yield return inner;
        }
    }

    /// <summary>
    /// Takes the marks earlier versions left on items off, in the player's packs and storages, so those goods stack again; marked goods in a pack
    /// are counted instead. Runs once for each world loaded.
    /// </summary>
    public static int Unmark(World world)
    {
        int cleared = 0;
        var table = world.Characters;
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            if (table.Cold(slot) is not { IsPlayer: true, Inventory: { } carried }) continue;

            foreach (var (_, item) in Held(carried))
            {
                if (item.TagOf(TradeJobsMod.BuyId).Length > 0) Bought.Add(world, table.IdOf(slot), item, item.Quantity);
                if (item.TagOf(TradeJobsMod.Id).Length > 0) Fetched.Add(world, table.IdOf(slot), item, item.Quantity);
                cleared += Clean(item);
            }
        }

        foreach (var machine in world.Machines.All)
        {
            if (machine.Storage is not { } grid) continue;

            foreach (var item in grid.Items) cleared += Clean(item);
        }

        return cleared;
    }

    /// <summary>
    /// Takes this mod's old marks off one item; 1 when it had any.
    /// </summary>
    public static int Clean(ItemInstance item)
    {
        if (item.TagOf(TradeJobsMod.BuyId).Length == 0 && item.TagOf(TradeJobsMod.Id).Length == 0) return 0;

        item.SetTag(TradeJobsMod.BuyId, "");
        item.SetTag(TradeJobsMod.Id, "");
        return 1;
    }

    /// <summary>
    /// What the buyer on row <paramref name="row"/> puts away: what it bought, and materials it carries that no job of its own works with any more.
    /// Goods a job above it needs for production stay in the pack: of those only what was bought past that need is put away, so goods just taken
    /// out for that job never go straight back.
    /// </summary>
    public static List<(Inventory Owner, ItemInstance Item, int Units)> PutAway(World world, int slot, int row, Func<ItemInstance, bool> listed)
    {
        var list = new List<(Inventory, ItemInstance, int)>();
        if (world.Characters.Cold(slot) is not { Inventory: { } carried } cold) return list;

        var bought = Bought.Of(world, slot);
        var selling = Fetched.Of(world, slot);
        var left = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (owner, item) in Held(carried))
        {
            if (item.Contents is not null || InventoryCommands.IsEquipmentSection(item.Section)) continue;

            string kind = Kind(item);
            if (!left.TryGetValue(kind, out int units))
            {
                int mine = bought.Where(b => Kind(b.Item) == kind).Sum(b => b.Units);
                bool material = listed(item) && Material(item);
                if (mine == 0 && !material) continue;

                int all = Held(carried).Where(h => h.Item.Contents is null && !InventoryCommands.IsEquipmentSection(h.Item.Section) && Kind(h.Item) == kind).Sum(h => h.Item.Quantity)
                    - selling.Where(s => Kind(s.Item) == kind).Sum(s => s.Units);
                var (used, need) = Production(world, cold, row, item);
                units = used || !material ? Math.Min(mine, all - need) : all;
                left[kind] = units;
            }

            int take = Math.Min(units, item.Quantity);
            if (take <= 0) continue;

            left[kind] -= take;
            list.Add((owner, item, take));
        }

        return list;
    }

    /// <summary>
    /// Whether an item is a plain material (iron plates, fabrics), not food, medicine or gear a character carries for itself.
    /// </summary>
    static bool Material(ItemInstance item) =>
        item.Type == Meitou.Data.Fcs.FcsRecordType.Item && !item.IsFood && item.ItemFunction is 0 or 7 or 9 or 10;

    /// <summary>
    /// Whether any other job of the character works with <paramref name="item"/>, and how many units the jobs above row <paramref name="row"/> need of
    /// it now: the room in the inputs of the machines it works, and what unfinished buildings still lack.
    /// </summary>
    static (bool Used, int Need) Production(World world, CharacterCold cold, int row, ItemInstance item)
    {
        bool used = false;
        int need = 0;
        if (cold.Jobs is not { } jobs) return (false, 0);

        for (int k = 0; k < jobs.Count; k++)
        {
            var job = jobs[k];
            if (k == row || job.Type == BuyJob.Type || job.Type == SellJob.Type) continue;

            int wants = 0;
            if (job.Type is TaskType.JobBuilder or TaskType.Build)
            {
                foreach (var site in world.Buildings.All)
                {
                    if (site.Complete || site.Paused || site.Owner != cold.Faction) continue;

                    foreach (var material in site.Materials)
                    {
                        if (material.Item == item.Record && material.Delivered < material.Required) wants += (int)MathF.Ceiling(material.Required - material.Delivered);
                    }
                }

                used |= wants > 0;
            }
            else if (job.Site is { } at && world.Machines.Find(at) is { } machine)
            {
                if (machine.Data.IsStorage)
                {
                    // a hauling job carries goods to its storage itself
                    used |= machine.Data.TakesByHand(item.Record, item.Type);
                    continue;
                }

                foreach (var input in machine.Inputs)
                {
                    if (!input.Takes(item.Record)) continue;

                    used = true;
                    wants += Math.Max(0, input.Recipe.Capacity - input.Count);
                }
            }

            if (k < row) need += wants;
        }

        return (used, need);
    }
}
