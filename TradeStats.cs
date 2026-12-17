namespace TradeJobs;

/// <summary>
/// What the stats window shows for one buyer or seller, as text (published every second or so for the interface to read).
/// </summary>
public readonly record struct TradeStats(string Goal, string Trader, string Distance, string Eta, long Cats, long Items, double EtaHours = -1, int Step = -1, string Offer = "")
{
    static long s_at;
    static double s_hours, s_rate;

    /// <summary>
    /// Notes how fast game time runs against real time (game hours per real second, smoothed; a pause leaves it as it was), at most twice a second.
    /// </summary>
    public static void Sample(double gameHours)
    {
        long now = Environment.TickCount64;
        if (s_at == 0 || now < s_at)
        {
            s_at = now;
            s_hours = gameHours;
            return;
        }

        double seconds = (now - s_at) / 1000.0;
        if (seconds < 0.5) return;

        double passed = gameHours - s_hours;
        s_at = now;
        s_hours = gameHours;
        if (passed > 1e-9 && seconds < 10)
        {
            double rate = passed / seconds;
            s_rate = s_rate > 0 ? s_rate * 0.7 + rate * 0.3 : rate;
        }
    }

    /// <summary>
    /// The real seconds that <paramref name="gameHours"/> of game time take at the speed the game runs now; -1 until that is known.
    /// </summary>
    public static double RealSeconds(double gameHours) => s_rate > 0 ? gameHours / s_rate : -1;

    /// <summary>
    /// A game-time span in both clocks: "1 h 2 min game / 4 min real" (real time at the speed the game runs now; the game time alone until it is known).
    /// </summary>
    public static string Both(double gameHours) =>
        s_rate > 0 ? $"{Span(gameHours)} game / {Span(gameHours / s_rate / 3600)} real" : Span(gameHours) + " game";

    /// <summary>
    /// A game-time span for display.
    /// </summary>
    public static string Span(double hours)
    {
        double minutes = hours * 60;
        if (minutes < 1) return Math.Max(1, (int)Math.Ceiling(minutes * 60)) + " s";
        if (minutes < 60) return (int)Math.Ceiling(minutes) + " min";
        return $"{(int)(minutes / 60)} h {(int)(minutes % 60)} min";
    }
}
