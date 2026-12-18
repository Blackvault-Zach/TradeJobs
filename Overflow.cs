using System.Numerics;
using Meitou.Simulation;

namespace TradeJobs;

/// <summary>
/// The other storages a buyer or seller may use when the job's own cannot take the goods (buyer: it is full) or has nothing to sell (seller).
/// </summary>
static class Overflow
{
    /// <summary>
    /// The distances (world units; the window shows metres, 100 units to the metre) the overflow range steps through.
    /// </summary>
    public static readonly double[] RangeSteps = [1500, 3000, 5000, 10000, 25000, 50000, 100000];

    /// <summary>
    /// The range a switched-on overflow starts at (30 m).
    /// </summary>
    public const double DefaultRange = 3000;

    /// <summary>
    /// The town or player outpost a point stands in (its id); empty for none.
    /// </summary>
    static string TownIdAt(World world, Vector3 at)
    {
        if (FiefdomBridge.TownAt(world, at) is { Id.Length: > 0 } outpost) return outpost.Id;

        return SalesSystem.TownOf(world, at).Id;
    }

    /// <summary>
    /// The place a storage stands in for the same-town rule: the player outpost it belongs to, else the town or Fiefdom outpost its position is in;
    /// empty for none.
    /// </summary>
    static string PlaceOf(World world, Meitou.Simulation.Construction.BuildSite site) =>
        site.Town > 0 ? "outpost:" + site.Town : TownIdAt(world, site.Position);

    /// <summary>
    /// The finished storages of <paramref name="faction"/>, nearest to <paramref name="from"/> first, other than it: of the same building type when
    /// <paramref name="sameType"/>, within <paramref name="range"/> world units (0: any distance), and in its town or player outpost (the player's own, or a Fiefdom one) when
    /// <paramref name="sameTown"/> (a storage outside any town has no neighbours then).
    /// </summary>
    public static List<string> Near(World world, int faction, string from, bool sameType, double range, bool sameTown)
    {
        var result = new List<(float Distance, string Id)>();
        if (world.Buildings.Find(from) is not { } origin) return [];

        string town = sameTown ? PlaceOf(world, origin) : "";
        if (sameTown && town.Length == 0) return [];

        foreach (var site in world.Buildings.All)
        {
            if (site.Id == from || !site.Complete || site.Owner != faction || !TradeJobsMod.Storages.Contains(site.Record)) continue;
            if (sameType && site.Record != origin.Record) continue;
            if (world.Machines.Find(site.Id)?.Storage is null) continue;

            float distance = Vector2.Distance(new(site.Position.X, site.Position.Z), new(origin.Position.X, origin.Position.Z));
            if (range > 0 && distance > range) continue;
            if (sameTown && PlaceOf(world, site) != town) continue;

            result.Add((distance, site.Id));
        }

        result.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        return [.. result.Select(r => r.Id)];
    }
}
