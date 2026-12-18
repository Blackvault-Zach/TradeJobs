using HarmonyLib;
using Meitou.Modding;
using Meitou.Simulation.Trading;

namespace TradeJobs;

/// <summary>
/// Tells the sellers and buyers when a trader's shop restocks (the game's <c>DailyRestock.Schedule</c> runs after every fill), so a job that waits
/// for a trader's money or stock can start again when he has some, instead of looking at him every few minutes.
/// </summary>
static class Restocks
{
    const int Size = 1024;
    static readonly Shop?[] s_ring = new Shop?[Size];
    static long s_count;

    /// <summary>
    /// How many restocks there have been (a system starts counting from here).
    /// </summary>
    public static long Count => Volatile.Read(ref s_count);

    /// <summary>
    /// Puts the postfix on the game's restock schedule.
    /// </summary>
    public static void Apply(ModContext context)
    {
        try
        {
            var type = AccessTools.TypeByName("Meitou.Simulation.Trading.DailyRestock");
            if (AccessTools.Method(type, "Schedule") is not { } target)
            {
                context.LogError("tradejobs: DailyRestock.Schedule not found; jobs waiting for a trader's money look again every game hour instead");
                return;
            }

            context.Harmony.Patch(target, postfix: new HarmonyMethod(typeof(Restocks), nameof(After)));
        }
        catch (Exception e)
        {
            context.LogError("tradejobs: restock hook not patched: " + e);
        }
    }

#pragma warning disable IDE1006 // Harmony matches the parameter by this name
    static void After(Shop shop)
#pragma warning restore IDE1006
    {
        long at = Interlocked.Increment(ref s_count) - 1;
        s_ring[at % Size] = shop;
    }

    /// <summary>
    /// The shops that restocked since <paramref name="seen"/> (the count the caller last took); <paramref name="seen"/> is brought up to date.
    /// <paramref name="lost"/>: more restocked than the list keeps, so every shop counts as restocked.
    /// </summary>
    public static HashSet<Shop> Since(ref long seen, out bool lost)
    {
        long now = Volatile.Read(ref s_count);
        lost = now - seen > Size;
        var shops = new HashSet<Shop>();
        for (long k = Math.Max(seen, now - Size); k < now; k++)
        {
            if (s_ring[k % Size] is { } shop) shops.Add(shop);
        }

        seen = now;
        return shops;
    }
}
