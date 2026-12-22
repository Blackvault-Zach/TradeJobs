using Meitou.Data.Ui;
using Meitou.Game.Ui;

namespace TradeJobs;

/// <summary>
/// Sizes the windows to the screen: every placement is made in the 1440 line layout the windows were designed in, and scaled by the screen's height
/// (1080p, 1440p, 4K; wide screens only add room at the sides, since the windows are centred and sized by height).
/// </summary>
static class Fit
{
    /// <summary>
    /// The scale of the frame being built (1 at 1440 lines).
    /// </summary>
    public static float K { get; private set; } = 1;

    /// <summary>
    /// Takes the scale from the frame: the height over 1440, and never so large that the 660 wide window leaves the screen.
    /// </summary>
    public static void Begin(UiFrameContext frame)
    {
        var view = frame.Viewport;
        float k = view.Height > 0 ? view.Height / 1440f : 1f;
        if (view.Width > 0) k = Math.Min(k, view.Width / 720f);
        K = Math.Clamp(k, 0.4f, 3f);
        s_frame = frame;
    }

    static UiFrameContext? s_frame;

    /// <summary>
    /// The width <paramref name="text"/> takes at text scale <paramref name="scale"/>, in layout units. The game does not draw text under its smallest
    /// size, so on a 1080 line screen a text is wider against its window than at 1440: only measuring tells whether it fits.
    /// </summary>
    public static float TextWidth(string text, float scale)
    {
        float wide = s_frame?.Measure(text, "Kenshi_StandardFont_Medium", scale).X ?? 0;
        return wide > 0 ? wide / K : text.Length * 10f * scale;
    }

    /// <summary>
    /// The height of a line of text at text scale <paramref name="scale"/>, in layout units.
    /// </summary>
    public static float LineHeight(float scale)
    {
        float tall = s_frame?.Measure("Ag", "Kenshi_StandardFont_Medium", scale).Y ?? 0;
        return tall > 0 ? tall / K : 24f * scale;
    }

    /// <summary>
    /// <paramref name="text"/> broken at its spaces into lines no wider than <paramref name="width"/> layout units.
    /// </summary>
    public static List<string> Wrap(string text, float width, float scale)
    {
        var lines = new List<string>();
        string line = "";
        foreach (string word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            string longer = line.Length == 0 ? word : line + " " + word;
            if (line.Length > 0 && TextWidth(longer, scale) > width)
            {
                lines.Add(line);
                longer = word;
            }

            line = longer;
        }

        if (line.Length > 0) lines.Add(line);
        return lines;
    }

    static UiLength S(UiLength l) => new(l.Pixels * K, l.Fraction);

    /// <summary>
    /// A <see cref="UiPlacement"/> whose pixel parts are scaled.
    /// </summary>
    public static UiPlacement P(UiLength Width, UiLength Height, UiLength Left = default, UiLength Top = default, UiLength? Right = null, UiLength? Bottom = null) =>
        new(S(Width), S(Height), S(Left), S(Top), Right is { } r ? S(r) : null, Bottom is { } b ? S(b) : null);
}
