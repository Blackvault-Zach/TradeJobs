using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui;
using Meitou.Modding;
using Meitou.Simulation;

namespace TradeJobs;

/// <summary>
/// The trade stats panel, shared by buyers and sellers. This is its Meitou (native HUD) version; the faithful HUD's is built by <see cref="BuyerUi"/>.
/// The native version is the dock (what the character is doing, where it is going, what it has
/// bought or sold), its folded tab, and the log of stops and waits. Host thread.
/// </summary>
public static class StatsPanel
{
    /// <summary>
    /// Whether the stats panel is folded to its title bar, and whether it asks to be switched off (kept until the game closes).
    /// </summary>
    internal static bool s_statsFolded, s_statsAsk;
    internal static Vector2 s_statsFrom;

    /// <summary>
    /// The native HUD's own dock for the stats (HUD Edit Mode moves, scales and hides it), and a small one that stands in while it is folded:
    /// only one shows, picked each frame by <see cref="NativeRowButton"/>.
    /// </summary>
    internal static bool AddDocks(ModContext context)
    {
        // by default on the right, above the outpost card (which sits at the middle of the right edge)
        var anchor = Meitou.Game.Ui.Hud.HudAnchor.TopRight;
        context.MeitouUi.AddHudDock("tradejobs-panel", new MeitouDockOptions("TradeJobs stats", Width: 500, Height: 276, Anchor: anchor, OffsetX: -16, OffsetY: 190),
            (c, ui) => NativeDock(c, ui, false));
        context.MeitouUi.AddHudDock("tradejobs-panel-tab", new MeitouDockOptions("TradeJobs stats (folded)", Width: 140, Height: 30, Anchor: anchor, OffsetX: -16, OffsetY: 190),
            (c, ui) => NativeDock(c, ui, true));
        return true;
    }

    /// <summary>
    /// Whether the stats panel shows for <paramref name="who"/>: the selected player character with the buyer or seller job, unless switched off.
    /// </summary>
    public static bool StatsWanted(CharacterSnapshot? who) =>
        who is { IsPlayer: true, Selected: true } && SalesSettings.Current.ShowStats
        && who.Jobs.Any(j => j.Type == BuyJob.Type || j.Type == SellJob.Type);

    /// <summary>
    /// Whether the panel is folded to its small button (not while it asks about switching off).
    /// </summary>
    public static bool StatsFolded => s_statsFolded && !s_statsAsk;

    /// <summary>
    /// Draws the native HUD's stats dock (<paramref name="tab"/>: the folded button).
    /// </summary>
    static void NativeDock(MeitouHudContext ctx, IMeitouCanvas ui, bool tab)
    {
        if (!StatsWanted(ctx.Lead) || ctx.Lead is not { } who) return;

        var r = NativeRowButton.DockBounds(tab);
        if (r.Width <= 0) return;

        float s = ui.Scale, pad = 10 * s;
        var gold = new Vector4(0.95f, 0.85f, 0.35f, 1f);
        if (tab)
        {
            if (ui.Button("stats-show", new UiRect(r.X + 4 * s, r.Y + 3 * s, r.Width - 8 * s, r.Height - 6 * s), "TRADEJOBS: SHOW", tooltip: "Opens the TradeJobs stats panel again.")) s_statsFolded = false;
            return;
        }

        float lw = r.Width;
        // header: HIDE and OFF at the left, the character's name in the middle, and the config windows' tag (brass spaced capitals over a brass
        // rule and stud) at the outer right
        var brass = new Vector4(0.77f, 0.63f, 0.38f, 1f);
        const string brand = "T R A D E J O B S";
        float brandWidth = Measure(ui, brand, 13f), brandLeft = r.X + r.Width - pad - brandWidth;
        ui.Text(brand, brandLeft, r.Y + 8 * s, 13f, brass);
        if (!Skin.Fill(ui, new UiRect(brandLeft, r.Y + 30 * s, brandWidth, MathF.Max(1f, MathF.Round(s))), brass)) ui.Rule(brandLeft, r.Y + 30 * s, brandWidth);
        // the stud sits at the left end of the rule, solid brass, as in the config windows
        var stud = new UiRect(brandLeft - 2 * s, r.Y + 28 * s, 5 * s, 5 * s);
        if (!Skin.Fill(ui, stud, brass)) ui.Plate(stud, 0f);
        ui.Text(who.Name, r.X + (r.Width - Measure(ui, who.Name, 12f)) * 0.5f, r.Y + 9 * s, 12f);
        if (s_statsAsk)
        {
            ui.Text("If you disable this you can re-enable it later", r.X + pad, r.Y + 44 * s, 11f);
            ui.Text("in the settings.", r.X + pad, r.Y + 62 * s, 11f);
            if (ui.Button("stats-yes", new UiRect(r.X + pad, r.Y + r.Height - 40 * s, 120 * s, 28 * s), "DISABLE"))
            {
                SalesSettings.Current.ShowStats = false;
                s_statsAsk = false;
            }

            if (ui.Button("stats-no", new UiRect(r.X + lw - pad - 120 * s, r.Y + r.Height - 40 * s, 120 * s, 28 * s), "CANCEL")) s_statsAsk = false;
            return;
        }

        if (ui.Button("stats-hide", new UiRect(r.X + pad, r.Y + 5 * s, 56 * s, 22 * s), "HIDE", tooltip: "Folds the panel to a small button, or opens it again.")) s_statsFolded = true;
        if (ui.Button("stats-off", new UiRect(r.X + pad + 56 * s + 6 * s, r.Y + 5 * s, 44 * s, 22 * s), "OFF", tooltip: "Switches this panel off. It can be switched on again in the mod's Settings.")) s_statsAsk = true;

        bool buyer = who.Jobs.Any(j => j.Type == BuyJob.Type);
        var stats = (buyer ? TradeViews.Buy?.Stats : TradeViews.Sell?.Stats)?.GetValueOrDefault(who.LastingId.Value) ?? default;
        var number = System.Globalization.CultureInfo.InvariantCulture;
        string goal = stats.Goal ?? "-";
        var halt = Halt(goal);

        // the status strip: at a glance, working or doing nothing, and for what
        bool idle = halt is not null;
        string reason = idle ? (goal.StartsWith("Stopped", StringComparison.Ordinal) || goal.StartsWith("Waiting", StringComparison.Ordinal)) && goal.IndexOf(": ", StringComparison.Ordinal) is var at and >= 0
            ? goal[(at + 2)..] : goal == "Ready" ? "nothing to do right now" : goal : "";
        // a reason too wide for one line goes on two, centered and using the panel's whole width, and the rows under it move down
        var wrapped = new List<string>();
        float maxWidth = lw - 2 * pad - 20 * s;
        bool cut2 = false;
        if (idle)
        {
            // measured, not guessed: words are added to a line until it would not fit; two lines at most, the rest cut and shown whole on hover
            var line = "";
            foreach (string word in reason.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                string tryLine = line.Length == 0 ? word : line + " " + word;
                if (Measure(ui, tryLine, 11f) <= maxWidth || line.Length == 0)
                {
                    line = tryLine;
                    continue;
                }

                if (wrapped.Count == 1) { cut2 = true; break; }

                wrapped.Add(line);
                line = word;
            }

            if (cut2) line = line.Length > 3 ? line[..^2] + "\u2026" : line;
            wrapped.Add(line);
        }

        int lines = Math.Max(1, wrapped.Count);
        float extra = (idle && lines > 1 ? (lines - 1) * 12 * s : 0) + 22 * s;
        var strip = new UiRect(r.X + pad, r.Y + 36 * s, lw - 2 * pad, 64 * s + extra);
        string tag = halt?.Tag ?? "WORKING";
        // one dark card for working, waiting and stopped: a banded tag in the state's colour, the job's steps (the one that failed or waits in the
        // state's colour), and under them the reason or the goal
        var tone = halt?.Colour ?? new Vector4(0.55f, 0.92f, 0.45f, 1f);
        float beat = idle ? 0.78f + 0.22f * MathF.Sin(Environment.TickCount64 / 260f) : 1f;
        var sand = new Vector4(0.851f, 0.808f, 0.722f, 1f);
        // no card of its own colour: the strip sits on the panel, between two rules, so it does not look like a floating box
        ui.Rule(strip.X, strip.Y, strip.Width);
        ui.Rule(strip.X, strip.Y + 1 * s, strip.Width, soft: true);
        ui.Rule(strip.X, strip.Y + strip.Height - 6 * s, strip.Width);
        ui.Rule(strip.X, strip.Y + strip.Height - 5 * s, strip.Width, soft: true);
        float tagWidth = Measure(ui, tag, 14f, true);
        ui.Text(tag, strip.X + (strip.Width - tagWidth) * 0.5f, strip.Y + 7 * s, 14f, new Vector4(tone.X * beat, tone.Y * beat, tone.Z * beat, 1f), uppercase: true);

        string[] names = buyer ? ["TRADER", "BUY", "STORAGE", "HOME"] : ["STORAGE", "TRADER", "SELL", "HOME"];
        // one joined bar: finished steps faded green, the current one bright (red when stopped, amber when waiting), the rest dim
        var bar = new UiRect(strip.X + 8 * s, strip.Y + 29 * s, strip.Width - 16 * s, 17 * s);
        bool skinned = Skin.Fill(ui, bar, Skin.Hex(0x0e0c09), 0f, Skin.Hex(0x050403));
        if (!skinned) ui.Well(bar, 3 * s);
        float cell = (bar.Width - 2 * s) / 4;
        for (int i = 0; i < 4; i++)
        {
            var c = new UiRect(bar.X + 1 * s + i * cell, bar.Y + 1 * s, cell, bar.Height - 2 * s);
            bool now = i == stats.Step, done = i < stats.Step;
            var ink = new Vector4(sand.X, sand.Y, sand.Z, 0.4f);
            if (skinned && (now || done))
            {
                if (done)
                {
                    Skin.Gradient(ui, c, Skin.Hex(0x24421f), Skin.Hex(0x172a15));
                    ink = Skin.Hex(0x8fb883);
                }
                else
                {
                    bool stopped = halt?.Tag == "STOPPED";
                    var top = halt is null ? Skin.Hex(0x3a7a2c) : stopped ? Skin.Hex(0x7a2e28) : Skin.Hex(0x8a4c1c);
                    var bottom = halt is null ? Skin.Hex(0x275a1f) : stopped ? Skin.Hex(0x4e1b17) : Skin.Hex(0x5a3212);
                    Skin.Gradient(ui, c, top, bottom);
                    Skin.Fill(ui, c, new Vector4(0f, 0f, 0f, 0f), 0f, stopped ? Skin.Hex(0xb0483f, 0.85f) : halt is null ? Skin.Hex(0x6fbf5c, 0.8f) : Skin.Hex(0xc07430, 0.85f));
                    Skin.Line(ui, c.X + 1 * s, c.Y + 1 * s, c.Width - 2 * s, new Vector4(1f, 1f, 1f, 0.28f));
                    ink = new Vector4(0.92f, 0.9f, 0.84f, 1f);
                }
            }
            else if (now)
            {
                ui.Well(c, 3 * s);
                ink = tone;
            }
            else if (done) ink = sand;

            ui.Text(names[i], c.X + (c.Width - Measure(ui, names[i], 10f)) * 0.5f, c.Y + 1 * s, 10f, ink);
        }

        if (idle)
        {
            // why it is not working, under the steps
            for (int i = 0; i < wrapped.Count; i++)
                ui.Text(wrapped[i], strip.X + Math.Max(4 * s, (strip.Width - Measure(ui, wrapped[i], 11f)) * 0.5f), strip.Y + (64 + 12 * i) * s, 11f, sand);
            if (cut2) ui.Tooltip(strip, reason);
        }
        else
        {
            // the goal; it slides when it is wider than the card
            var goalRect = new UiRect(strip.X + 8 * s, strip.Y + 64 * s, strip.Width - 16 * s, 14 * s);
            float goalWidth = Measure(ui, goal, 11f);
            if (goalWidth > goalRect.Width)
            {
                ui.Tooltip(goalRect, goal);
                ui.Text(Slide(goal, Math.Max(20, (int)(goal.Length * goalRect.Width / goalWidth))), goalRect.X, goalRect.Y, 11f, sand);
            }
            else ui.Text(goal, goalRect.X + (goalRect.Width - goalWidth) * 0.5f, goalRect.Y, 11f, sand);
        }

        if (stats.Offer is { Length: > 0 } offerText)
        {
            // a much closer town is not loaded: the seller waits for the player's choice
            string[] pair = offerText.Split('|');
            string town = pair[0], far = pair.Length > 1 ? pair[1] : "the far trader";
            float bw = lw - 2 * pad, bh = 26 * s, by = r.Y + 111 * s + extra;
            if (ui.Button("far-walk", new UiRect(r.X + pad, by, bw, bh), ("WALK TO " + town).ToUpperInvariant(), tooltip: "Walks there, so the town loads, then looks for traders again."))
                TradeViews.Send(t => new FarAnswerCommand(who.Id, 1) { Tick = t });
            if (ui.Button("far-go", new UiRect(r.X + pad, by + bh + 6 * s, bw, bh), ("GO TO " + far + " ANYWAY").ToUpperInvariant(), tooltip: "Goes to the far trader as before."))
                TradeViews.Send(t => new FarAnswerCommand(who.Id, 2) { Tick = t });
            if (ui.Button("far-never", new UiRect(r.X + pad, by + 2 * (bh + 6 * s), bw, bh), "GO ANYWAY, DON'T ASK AGAIN", tooltip: "Never asks this again. It can be switched on again in the mod's Settings."))
            {
                SalesSettings.Current.AskFarTrader = false;
                TradeViews.Send(t => new FarAnswerCommand(who.Id, 3) { Tick = t });
            }

            return;
        }

        string[][] rows =
        [
            ["Trader target", stats.Trader ?? "-"],
            ["Distance to trade", stats.Distance ?? "-"],
            [buyer ? "Cats spent" : "Cats made", stats.Cats.ToString("N0", number)],
            [buyer ? "Items bought" : "Items sold", stats.Items.ToString("N0", number)],
        ];
        // the goal and status stand apart from the stats under them
        ui.Rule(r.X + pad, r.Y + 105 * s + extra, lw - 2 * pad, soft: true);
        float y = r.Y + 111 * s + extra;
        for (int i = 0; i < rows.Length; i++)
        {
            string text = rows[i][1];
            var row = new UiRect(r.X + pad, y, lw - 2 * pad, 19 * s);
            // the value close beside its label, not at the far edge
            ui.Text(rows[i][0], row.X, row.Y + 2 * s, 11f);
            ui.Text(text.Length > 22 ? text[..21] + "\u2026" : text, row.X + 135 * s, row.Y + 2 * s, 11f, new Vector4(0.851f, 0.808f, 0.722f, 1f));
            if (text.Length > 22) ui.Tooltip(new UiRect(row.X, row.Y, 250 * s, row.Height), text);
            if (i < rows.Length - 1) ui.Rule(row.X, y + 19 * s - 1 * s, 245 * s, soft: true);
            y += 19 * s;
        }
        // the ETA at the very bottom of the stats: two wells, each with a lighter window holding a countdown as hours:minutes:seconds
        float gap = 6 * s, boxWidth = (245 * s - gap) / 2, boxHeight = 38 * s;
        string Clock(double seconds) => seconds < 0 ? "--:--:--" : $"{(int)(seconds / 3600):00}:{(int)(seconds % 3600 / 60):00}:{(int)(seconds % 60):00}";
        double gameSeconds = stats.EtaHours >= 0 ? stats.EtaHours * 3600 : -1;
        double realSeconds = stats.EtaHours >= 0 ? TradeStats.RealSeconds(stats.EtaHours) : -1;
        void Eta(float left, string caption, string value)
        {
            var well = new UiRect(left, y + 3 * s, boxWidth, boxHeight);
            var window = new UiRect(well.X + 6 * s, well.Y + 17 * s, well.Width - 12 * s, 17 * s);
            bool lit = Skin.Gradient(ui, well, Skin.Hex(0x12100d), Skin.Hex(0x171410), 3 * s);
            if (lit)
            {
                Skin.Fill(ui, well, new Vector4(0f, 0f, 0f, 0f), 3 * s, Skin.Hex(0x352f27));
                Skin.Line(ui, well.X + 3 * s, well.Y + 1 * s, well.Width - 6 * s, Skin.Hex(0x4a4237));
                Skin.Line(ui, well.X + 3 * s, well.Y + well.Height - 2 * s, well.Width - 6 * s, Skin.Hex(0x0a0806));
                Skin.Fill(ui, window, Skin.Hex(0x0b0906), 2 * s, Skin.Hex(0x2f291f));
                Skin.Line(ui, window.X + 2 * s, window.Y + 1 * s, window.Width - 4 * s, Skin.Hex(0x000000));
                Skin.Line(ui, window.X + 2 * s, window.Y + window.Height - 2 * s, window.Width - 4 * s, Skin.Hex(0x383128));
            }
            else
            {
                ui.Plate(well, 4 * s);
                ui.Well(window, 3 * s);
            }

            var cap = lit ? Skin.Hex(0xc4a061) : gold;
            ui.Text(caption, well.X + (well.Width - Measure(ui, caption, 10f, true)) * 0.5f, well.Y + 3 * s, 10f, cap, uppercase: true);
            // hours : minutes : seconds, every group the same width and the colons evenly between, centered in the window
            string[] parts = value.Split(':');
            float group = Measure(ui, "00", 13f), colon = Measure(ui, ":", 13f), space = 7 * s;
            float total = group * parts.Length + (colon + space * 2) * (parts.Length - 1);
            float x = window.X + (window.Width - total) * 0.5f;
            var digit = lit ? Skin.Hex(0xdcc566) : new Vector4(0.95f, 0.85f, 0.35f, 1f);
            var dim = new Vector4(digit.X, digit.Y, digit.Z, 0.4f);
            for (int i = 0; i < parts.Length; i++)
            {
                ui.Text(parts[i], x + (group - Measure(ui, parts[i], 13f)) * 0.5f, window.Y + 1 * s, 13f, digit);
                x += group;
                if (i < parts.Length - 1)
                {
                    ui.Text(":", x + space, window.Y + 1 * s, 13f, dim);
                    x += colon + space * 2;
                }
            }
        }

        Eta(r.X + pad, "ETA GAME", Clock(gameSeconds));
        Eta(r.X + pad + boxWidth + gap, "ETA REAL", Clock(realSeconds));
        NativeLog(ui, r, s, pad, r.Y + 111 * s + extra, who.Name);
    }

    /// <summary>
    /// The width text takes at <paramref name="size"/>, found by drawing it off-screen and almost invisible: the canvas has no measure call, and a
    /// character-width guess is what left the text off-center.
    /// </summary>
    static float Measure(IMeitouCanvas ui, string text, float size, bool uppercase = false)
    {
        // a width only changes with the text, size and UI scale, so it is measured once and kept
        var key = (text, size, uppercase, ui.Scale);
        if (s_widths.TryGetValue(key, out float known)) return known;

        float width = ui.Text(text, -5000f, -5000f, size, new Vector4(0f, 0f, 0f, 0.01f), uppercase);
        if (s_widths.Count > 1024) s_widths.Clear();
        s_widths[key] = width;
        return width;
    }

    static readonly Dictionary<(string, float, bool, float), float> s_widths = [];

    /// <summary>
    /// <paramref name="text"/>, ended with an ellipsis where it would pass <paramref name="width"/> pixels: measured, so it holds at any screen, HUD
    /// and text size.
    /// </summary>
    static string Cut(IMeitouCanvas ui, string text, float width, float size)
    {
        float full = Measure(ui, text, size);
        if (full <= width) return text;

        int keep = Math.Clamp((int)(text.Length * width / full), 1, text.Length - 1);
        while (keep > 1 && Measure(ui, text[..keep] + "\u2026", size) > width) keep--;
        return text[..keep].TrimEnd() + "\u2026";
    }

    /// <summary>
    /// The log in the space right of the stats: why this character stopped or waited, newest first, in amber or red; the whole reason on hover.
    /// </summary>
    static void NativeLog(IMeitouCanvas ui, UiRect r, float s, float pad, float top, string who)
    {
        // right of the stat values, under the status bar; the mouse wheel scrolls it, and the oldest lines drop off by themselves
        float lx = r.X + pad + 262 * s, lwid = r.X + r.Width - pad - lx;
        if (lwid < 80 * s) return;

        var entries = TradeViews.LogOf(who);
        var box = new UiRect(lx, top, lwid, r.Y + r.Height - 8 * s - top);
        float line = 16 * s;
        float offset = ui.BeginScrollWell("log", box, entries.Length * line + 24 * s);
        ui.Text("LOG", box.X + 8 * s, box.Y + 4 * s - offset, 10f, new Vector4(0.95f, 0.85f, 0.35f, 1f), uppercase: true);
        if (entries.Length == 0)
            ui.Text("nothing stopped or waiting", box.X + 8 * s, box.Y + 20 * s, 11f, new Vector4(0.6f, 0.58f, 0.52f, 1f));

        for (int i = 0; i < entries.Length; i++)
        {
            float y = box.Y + 20 * s + i * line - offset;
            if (y + line < box.Y || y > box.Y + box.Height) continue;

            var e = entries[i];
            var row = new UiRect(box.X + 2 * s, y, box.Width - 4 * s, line);
            var tone = e.Tag == "STOPPED" ? new Vector4(1f, 0.38f, 0.33f, 1f) : new Vector4(1f, 0.72f, 0.25f, 1f);
            var local = e.At.ToLocalTime();
            string at = local.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
            if (e.Active)
            {
                // what holds the character up right now: a lit row with a bar at its left edge
                Skin.Fill(ui, row, tone with { W = 0.2f });
                Skin.Fill(ui, new UiRect(row.X, row.Y, 3 * s, row.Height), tone);
            }

            float clock = Measure(ui, "00:00", 11f) + 6 * s;
            string text = e.Reason;
            ui.Text(at, row.X + 6 * s, row.Y + 1 * s, 11f, new Vector4(0.6f, 0.58f, 0.52f, 1f));
            ui.Text(Cut(ui, text, row.Width - 6 * s - clock - 18 * s, 11f), row.X + 6 * s + clock, row.Y + 1 * s, 11f, e.Active ? tone : tone with { W = 0.55f });
            ui.Tooltip(row, $"{local:HH:mm:ss}{(e.Active ? " (now)" : "")}  {e.Full}");
            if (i < entries.Length - 1) ui.Rule(row.X + 4 * s, y + line - 1 * s, row.Width - 8 * s, soft: true);
        }

        ui.EndScrollWell();
    }

    /// <summary>
    /// What the goal line says about a character that is not on a trip, as a tag and its colour: an error (stopped by a fault), waiting for something,
    /// resting, or idle; null while it is working.
    /// </summary>
    internal static (string Tag, Vector4 Colour)? Halt(string goal)
    {
        var red = new Vector4(1f, 0.38f, 0.33f, 1f);
        var amber = new Vector4(1f, 0.72f, 0.25f, 1f);
        // no shopkeeper loaded at all is as good as a stop: nothing will change until the player brings one into the loaded area
        if (goal.StartsWith("Stopped", StringComparison.Ordinal) || goal.Contains("no shopkeeper is loaded around", StringComparison.Ordinal)) return ("STOPPED", red);
        if (goal.StartsWith("Waiting", StringComparison.Ordinal)) return ("WAITING", amber);
        if (goal.StartsWith("Resting", StringComparison.Ordinal)) return ("RESTING", amber);
        return goal == "Ready" ? ("IDLE", amber) : null;
    }

    /// <summary>
    /// A window of <paramref name="width"/> characters on <paramref name="text"/> that moves along it, a character every 0.2 s, resting 1.5 s at each end.
    /// </summary>
    internal static string Slide(string text, int width)
    {
        if (text.Length <= width) return text;

        int extra = text.Length - width, rest = 8;
        long step = Environment.TickCount64 / 200 % (extra + rest * 2);
        int at = (int)Math.Clamp(step - rest, 0, extra);
        return text.Substring(at, width);
    }
}
