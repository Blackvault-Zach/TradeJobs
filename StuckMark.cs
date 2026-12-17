using System.Reflection;
using Meitou.Simulation.Ai;

namespace TradeJobs;

/// <summary>
/// Puts the seller's reason in the jobs list's red "no" sign: the engine shows a stuck cause on a job row (a recent engine feature), and a code mod
/// has no way to set one, so the cause is set by reflection on the answer. The engine's cause "Out of X" carries the reasons. A game without the
/// feature shows no sign and the seller works as before.
/// </summary>
static class StuckMark
{
    /// <summary>
    /// The answer's internal stuck property, and the cause's type and its "out of" kind; null when the game has no such feature.
    /// </summary>
    static readonly PropertyInfo? StuckProperty = typeof(DecisionCheck).GetProperty("Stuck", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

    /// <summary>
    /// The cause type.
    /// </summary>
    static readonly Type? CauseType = StuckProperty?.PropertyType;

    /// <summary>
    /// The kind's value for a missing supply.
    /// </summary>
    static readonly object? NoSupplyKind = CauseType?.GetConstructors().FirstOrDefault()?.GetParameters()[0].ParameterType is { IsEnum: true } kind && Enum.IsDefined(kind, "NoSupply")
        ? Enum.Parse(kind, "NoSupply") : null;

    /// <summary>
    /// Whether the game has the feature.
    /// </summary>
    public static bool Available => StuckProperty is not null && CauseType is not null && NoSupplyKind is not null;

    /// <summary>
    /// <paramref name="check"/> marked "Out of <paramref name="item"/>" (the game words it); unchanged when there is no item or no feature.
    /// </summary>
    public static DecisionCheck Apply(DecisionCheck check, string? item)
    {
        if (!Available || string.IsNullOrEmpty(item)) return check;

        try
        {
            object boxed = check;
            StuckProperty!.SetValue(boxed, Activator.CreateInstance(CauseType!, NoSupplyKind, item));
            return (DecisionCheck)boxed;
        }
        catch
        {
            return check;
        }
    }
}
