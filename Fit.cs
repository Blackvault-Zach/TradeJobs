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
    }

    static UiLength S(UiLength l) => new(l.Pixels * K, l.Fraction);

    /// <summary>
    /// A <see cref="UiPlacement"/> whose pixel parts are scaled.
    /// </summary>
    public static UiPlacement P(UiLength Width, UiLength Height, UiLength Left = default, UiLength Top = default, UiLength? Right = null, UiLength? Bottom = null) =>
        new(S(Width), S(Height), S(Left), S(Top), Right is { } r ? S(r) : null, Bottom is { } b ? S(b) : null);
}
