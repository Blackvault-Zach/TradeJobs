using System.Runtime.CompilerServices;
using Meitou.Simulation;
using Meitou.Simulation.Movement;

namespace TradeJobs;

/// <summary>
/// Which traders are too far away for a character to reach inside its trip time limit: from the top speed the game gives it now (athletics, load,
/// wounds, gear and sneaking all in it) and its speed setting, before it sets out; and from the trips it broke off because the way took longer than
/// that. Such a trader counts as not available. Asked in the tick's serial phases only.
/// </summary>
static class Reach
{
    /// <summary>
    /// Game hours a trader whose trip was broken off counts as too far (a fight or a detour may have been the cause).
    /// </summary>
    const double Keep = 6;

    /// <summary>
    /// Estimates over the limit in a row (about a game minute apart) before a trip under way is broken off, so one slow moment does not end it.
    /// </summary>
    public const int Samples = 3;

    static readonly ConditionalWeakTable<World, Dictionary<(CharacterId Who, CharacterId Trader), (double Until, double Limit, float Distance)>> s_far = [];

    static Dictionary<(CharacterId Who, CharacterId Trader), (double Until, double Limit, float Distance)> Of(World world) => s_far.GetValue(world, static _ => []);

    /// <summary>
    /// Notes that a trip to a trader <paramref name="distance"/> away was broken off as too long for the limit of <paramref name="limit"/> game hours.
    /// </summary>
    public static void Bar(World world, CharacterId who, CharacterId trader, double limit, float distance) =>
        Of(world)[(who, trader)] = (world.GameHours + Keep, limit, distance);

    /// <summary>
    /// How far the character gets in a game hour, in world units, at its top speed and speed setting; 0 when the game has none for it yet.
    /// </summary>
    public static double Pace(World world, int slot)
    {
        float top = world.Characters.Next[slot].MaxSpeed;
        if (world.Characters.Cold(slot) is { } cold) top = MathF.Min(top, SpeedMode.Cap(cold.RunSpeed, world.Characters.Next[slot].WalkSpeed));
        return top * World.SecondsPerGameHour;
    }

    /// <summary>
    /// Whether a trader <paramref name="distance"/> away is too far for the character's limit of <paramref name="limit"/> game hours (infinite: never).
    /// The distance is the straight line, so a trader is only ruled out when even that cannot be done in time.
    /// </summary>
    public static bool Late(World world, CharacterId who, CharacterId trader, float distance, double limit)
    {
        if (!double.IsFinite(limit)) return false;

        var known = Of(world);
        if (known.TryGetValue((who, trader), out var far))
        {
            // a longer limit, or a start from much nearer, is a new question
            if (world.GameHours < far.Until && limit <= far.Limit && distance > far.Distance * 0.8f) return true;
            if (world.GameHours >= far.Until) known.Remove((who, trader));
        }

        return world.Characters.TryResolveNext(who, out int slot) && Pace(world, slot) is > 1 and var pace && distance / pace > limit;
    }
}
