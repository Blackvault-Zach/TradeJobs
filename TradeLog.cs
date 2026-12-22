namespace TradeJobs;

/// <summary>
/// The stats panel's log: why a buyer or seller stopped or is waiting, one line each, newest first. Only stop and wait reasons are kept (not
/// working, resting or idle), and a character's reason is logged once until it changes. Written by the systems' tick, read by the interface.
/// </summary>
static class TradeLog
{
    /// <summary>
    /// One line: when (UTC, shown in the player's own time), who, the tag (STOPPED or WAITING), the reason, the whole text for the tooltip, and
    /// whether it is what holds the character up right now.
    /// </summary>
    public readonly record struct Entry(DateTime At, string Who, string Tag, string Reason, string Full, bool Active = false);

    const int Cap = 20; // per character

    /// <summary>
    /// Where each new line is also written (the game's log), so a run can be read afterwards; set by the mod when it starts.
    /// </summary>
    public static Action<string>? Sink { get; set; }
    static readonly object s_lock = new();
    static readonly List<Entry> s_list = [];
    static readonly Dictionary<string, string> s_last = [];

    /// <summary>
    /// The whole text of each character's reason that still holds, by job and name.
    /// </summary>
    static readonly Dictionary<string, string> s_live = [];
    static int s_version;
    static readonly Dictionary<string, (int Version, Entry[] Lines)> s_byWho = [];

    /// <summary>
    /// Changes each time the log does, so a publisher can tell when to send it again.
    /// </summary>
    public static int Version
    {
        get
        {
            lock (s_lock) return s_version;
        }
    }

    /// <summary>
    /// Notes a character's goal text: a new stop or wait reason is added; anything else (working) lets the next one be logged again.
    /// </summary>
    public static void Note(string who, string job, string goal)
    {
        string? tag = goal.StartsWith("Stopped", StringComparison.Ordinal) || goal.Contains("no shopkeeper is loaded around", StringComparison.Ordinal) ? "STOPPED" : goal.StartsWith("Waiting", StringComparison.Ordinal) ? "WAITING" : null;
        string key = job + who;
        lock (s_lock)
        {
            if (tag is null)
            {
                if (s_last.Remove(key)) s_version++;
                s_live.Remove(key);
                return;
            }

            if (s_last.TryGetValue(key, out string? last) && last == goal) return;

            s_last[key] = goal;
            int at = goal.IndexOf(": ", StringComparison.Ordinal);
            string reason = at >= 0 ? goal[(at + 2)..] : goal;
            s_list.Insert(0, new(DateTime.UtcNow, who, tag, reason, $"{job} {who} - {tag.ToLowerInvariant()}: {reason}"));
            s_live[key] = s_list[0].Full;
            Trim(who);
            s_version++;
            Sink?.Invoke($"trade log: {job} {who} - {tag.ToLowerInvariant()}: {reason}");
        }
    }

    /// <summary>
    /// Adds a one-off event line (a chase given up, a trip abandoned), whatever the last reason was.
    /// </summary>
    public static void Add(string who, string job, string tag, string reason)
    {
        lock (s_lock)
        {
            s_list.Insert(0, new(DateTime.UtcNow, who, tag, reason, $"{job} {who} - {tag.ToLowerInvariant()}: {reason}"));
            Trim(who);
            s_version++;
            Sink?.Invoke($"trade log: {job} {who} - {tag.ToLowerInvariant()}: {reason}");
        }
    }

    /// <summary>
    /// One character's entries, newest first: kept until the log changes, so the panel does not copy and filter the log every frame.
    /// </summary>
    public static Entry[] For(string who)
    {
        lock (s_lock)
        {
            if (s_byWho.TryGetValue(who, out var known) && known.Version == s_version) return known.Lines;

            var lines = s_list.Where(e => e.Who == who).ToArray();
            s_byWho[who] = (s_version, lines);
            return lines;
        }
    }

    /// <summary>
    /// Drops <paramref name="who"/>'s oldest lines beyond the cap.
    /// </summary>
    static void Trim(string who)
    {
        int seen = 0;
        for (int i = 0; i < s_list.Count; i++)
        {
            if (s_list[i].Who == who && ++seen > Cap)
            {
                s_list.RemoveAt(i);
                i--;
            }
        }
    }

    /// <summary>
    /// The entries, newest first.
    /// </summary>
    public static Entry[] Snapshot()
    {
        lock (s_lock)
        {
            // the newest line of each reason that still holds is the active one
            var live = new HashSet<string>(s_live.Values, StringComparer.Ordinal);
            return [.. s_list.Select(e => live.Remove(e.Full) ? e with { Active = true } : e)];
        }
    }

    /// <summary>
    /// Empties the log (the reasons now showing are not logged again until they change).
    /// </summary>
    public static void Clear()
    {
        lock (s_lock)
        {
            s_list.Clear();
            s_version++;
        }
    }
}
