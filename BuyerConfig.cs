namespace TradeJobs;

/// <summary>
/// A buyer's saved settings, one string kept with the character: the trader it buys from, the nearest-trader switches, the trader rules and the item
/// list. A string with no header (an older save) is the list alone.
/// </summary>
/// <param name="Trader">The lasting id of the chosen trader; 0 for none.</param>
/// <param name="Nearest">Whether the nearest trader with money may be used when the chosen one cannot pay.</param>
/// <param name="Recheck">Game hours a buyer waits between looks at whether its chosen trader has money again.</param>
/// <param name="List">The item list: entries separated by commas, a leading <c>!</c> marking one that is switched off.</param>
/// <param name="Trip">Game hours a single trip (to the storage, to the trader, home) may take before the buyer gives up on it.</param>
/// <param name="Nearby">Whether the nearest trader with money is used when no trader is chosen (off: the buyer does nothing until one is chosen).</param>
/// <param name="RecheckOn">Whether the recheck time is used (off: a broke trader is looked at again at the next chance).</param>
/// <param name="TripOn">Whether the trip time limit is used.</param>
/// <param name="MaxTraders">The most traders one errand may try, 0 for no limit.</param>
/// <param name="MaxDistance">The farthest (world units) a trader the buyer picks by itself may be from the buyer, 0 for no limit.</param>
/// <param name="Town">Traders the buyer picks by itself must stand in this town: a town's id (see <see cref="TownKey"/>), <see cref="ChosenTown"/> for the
/// town of the chosen trader, empty for any town.</param>
/// <param name="Waits">The character's own wait settings (null: the values of the mod's settings, until they are changed).</param>
public sealed record BuyerConfig(
    ulong Trader, bool Nearest, string List, double Recheck = 8, bool Nearby = false, double Trip = 2,
    bool RecheckOn = true, bool TripOn = true, int MaxTraders = 0, double MaxDistance = 0, string Town = "", bool KeepGoing = true, WaitSet? Waits = null, int Mod = 0, bool Overflow = false, double OverRange = TradeJobs.Overflow.DefaultRange, bool OverTown = false)
{
    /// <summary>
    /// The <see cref="Town"/> value for the town the chosen trader stands in.
    /// </summary>
    public const string ChosenTown = "*";

    /// <summary>
    /// The settings of an untouched buyer.
    /// </summary>
    public static BuyerConfig Default { get; } = new(0, false, "");

    /// <summary>
    /// A town id as it is saved (the characters of the format left out).
    /// </summary>
    public static string TownKey(string id) => new(id.Where(c => c is not (';' or '|' or '=') && !char.IsControl(c)).ToArray());

    /// <summary>
    /// The settings in a saved string.
    /// </summary>
    public static BuyerConfig Parse(string? saved)
    {
        if (string.IsNullOrEmpty(saved)) return Default;

        int bar = saved.IndexOf('|');
        if (bar < 0 || !saved.StartsWith("t=", StringComparison.Ordinal)) return Default with { List = saved };

        var result = Default;
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        foreach (string part in saved[..bar].Split(';'))
        {
            int eq = part.IndexOf('=');
            if (eq < 1) continue;

            string key = part[..eq], value = part[(eq + 1)..];
            switch (key)
            {
                case "t": if (ulong.TryParse(value, out ulong trader)) result = result with { Trader = trader }; break;
                case "n": result = result with { Nearest = value != "0" }; break;
                case "u": result = result with { Nearby = value == "1" }; break;
                case "m": if (double.TryParse(value, System.Globalization.NumberStyles.Float, culture, out double limit) && limit > 0) result = result with { Trip = limit }; break;
                case "r": if (double.TryParse(value, System.Globalization.NumberStyles.Float, culture, out double hours) && hours > 0) result = result with { Recheck = hours }; break;
                case "ro": result = result with { RecheckOn = value != "0" }; break;
                case "mo": result = result with { TripOn = value != "0" }; break;
                case "x": if (int.TryParse(value, out int count) && count >= 0) result = result with { MaxTraders = count }; break;
                case "d": if (double.TryParse(value, System.Globalization.NumberStyles.Float, culture, out double far) && far >= 0) result = result with { MaxDistance = far }; break;
                case "w": result = result with { Town = value }; break;
                case "k": result = result with { KeepGoing = value != "0" }; break;
                case "ov": result = result with { Overflow = value == "1" }; break;
                case "or": if (double.TryParse(value, System.Globalization.NumberStyles.Float, culture, out double over) && over >= 0) result = result with { OverRange = over }; break;
                case "ot": result = result with { OverTown = value == "1" }; break;
                case "f": if (int.TryParse(value, out int mod) && mod is >= 0 and <= 3) result = result with { Mod = mod }; break;
                case "wt": result = result with { Waits = WaitSet.Parse(value) }; break;
            }
        }

        return result with { List = saved[(bar + 1)..] };
    }

    /// <summary>
    /// The string that is saved; just the list when the other settings are untouched.
    /// </summary>
    public string Serialize()
    {
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        if (Trader == 0 && !Nearest && !Nearby && Recheck == 8 && Trip == 2 && RecheckOn && TripOn && MaxTraders == 0 && MaxDistance == 0 && Town.Length == 0 && KeepGoing && Waits is null && Mod == 0 && !Overflow && OverRange == TradeJobs.Overflow.DefaultRange && !OverTown) return List;

        return $"t={Trader};n={(Nearest ? 1 : 0)};u={(Nearby ? 1 : 0)};r={Recheck.ToString("0.##", culture)};m={Trip.ToString("0.##", culture)}"
            + $";ro={(RecheckOn ? 1 : 0)};mo={(TripOn ? 1 : 0)};x={MaxTraders};d={MaxDistance.ToString("0.#", culture)};w={TownKey(Town)};k={(KeepGoing ? 1 : 0)}"
            + (Mod == 0 ? "" : $";f={Mod}") + (Overflow ? ";ov=1" : "") + (OverRange == TradeJobs.Overflow.DefaultRange ? "" : ";or=" + OverRange.ToString("0.#", culture)) + (OverTown ? ";ot=1" : "") + (Waits is null ? "" : ";wt=" + Waits.Format()) + $"|{List}";
    }

    /// <summary>
    /// The wait settings in force: the character's own, else the mod's settings'.
    /// </summary>
    public WaitSet Wait => Waits ?? WaitSet.From(SalesSettings.Current);

    /// <summary>
    /// The hours the recheck setting steps through.
    /// </summary>
    public static readonly double[] RecheckSteps = [0.25, 0.5, 1, 2, 4, 8, 24];

    /// <summary>
    /// The hours the trip limit steps through.
    /// </summary>
    public static readonly double[] TripSteps = [0.5, 1, 2, 4, 8];

    /// <summary>
    /// The trader counts the limit steps through.
    /// </summary>
    public static readonly int[] TraderSteps = [1, 2, 3, 4, 5, 8];

    /// <summary>
    /// The distances (world units; the window shows them in metres, taking 100 units to the metre) the distance limit steps through.
    /// </summary>
    public static readonly double[] DistanceSteps = [10000, 25000, 50000, 100000, 250000, 500000];

    /// <summary>
    /// The least a recheck takes when it is switched off, game hours.
    /// </summary>
    public const double QuickRecheck = 0.1;

    /// <summary>
    /// The hours between looks at a broke trader.
    /// </summary>
    public double RecheckHours => RecheckOn ? Recheck : QuickRecheck;
}
