using Meitou.Simulation;

namespace TradeJobs;

/// <summary>
/// The speech bubbles of buyers and sellers: switched off by a setting, and at most one per character in a set number of game hours.
/// </summary>
static class Chatter
{
    /// <summary>
    /// The game hour each character last spoke.
    /// </summary>
    static readonly Dictionary<CharacterId, double> s_last = [];

    /// <summary>
    /// Makes <paramref name="who"/> say <paramref name="text"/>, unless speech is off or the character spoke too lately.
    /// </summary>
    public static void Say(World world, CharacterId who, string text)
    {
        var settings = SalesSettings.Current;
        if (!settings.Chatter) return;

        double now = world.GameHours;
        if (s_last.TryGetValue(who, out double last) && now >= last && now - last < settings.ChatterGap) return;

        s_last[who] = now;
        world.Bark(who, text);
    }
}
