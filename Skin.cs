using System.Numerics;
using System.Reflection;
using Meitou.Data.Ui;
using Meitou.Modding;

namespace TradeJobs;

/// <summary>
/// Plain coloured rectangles and vertical gradients for the native HUD panel. The mod canvas (<see cref="IMeitouCanvas"/>) only offers the game's
/// themed plate and well, so the colours come from the engine's own renderer underneath it, reached by reflection once and kept as delegates.
/// Every call returns false when that is not possible (the callers then draw the themed plate or well instead). Host thread.
/// </summary>
static class Skin
{
    static FieldInfo? s_canvasField;
    static PropertyInfo? s_rendererProperty;
    static object? s_renderer;
    static Action<UiRect, Vector4, float, Vector4?, float, float>? s_rect;
    static Action<UiRect, Vector4, Vector4, float>? s_gradient;
    static bool s_dead;

    /// <summary>
    /// A colour from a 24-bit RGB literal (as the engine's own tokens write them) and an alpha.
    /// </summary>
    public static Vector4 Hex(uint rgb, float alpha = 1f) =>
        new(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, alpha);

    /// <summary>
    /// Fills <paramref name="r"/> with <paramref name="fill"/> and, when given, a 1px <paramref name="border"/> inside it.
    /// </summary>
    public static bool Fill(IMeitouCanvas ui, UiRect r, Vector4 fill, float radius = 0f, Vector4? border = null)
    {
        if (!Bind(ui) || s_rect is null) return false;

        try
        {
            s_rect(r, fill, radius, border, MathF.Max(1f, MathF.Round(ui.Scale)), 0f);
            return true;
        }
        catch (Exception)
        {
            s_dead = true;
            return false;
        }
    }

    /// <summary>
    /// A one-pixel horizontal line of <paramref name="colour"/>.
    /// </summary>
    public static bool Line(IMeitouCanvas ui, float x, float y, float width, Vector4 colour) =>
        Fill(ui, new UiRect(x, y, width, MathF.Max(1f, MathF.Round(ui.Scale))), colour);

    /// <summary>
    /// A vertical gradient from <paramref name="top"/> to <paramref name="bottom"/>.
    /// </summary>
    public static bool Gradient(IMeitouCanvas ui, UiRect r, Vector4 top, Vector4 bottom, float radius = 0f)
    {
        if (!Bind(ui) || s_gradient is null) return false;

        try
        {
            s_gradient(r, top, bottom, radius);
            return true;
        }
        catch (Exception)
        {
            s_dead = true;
            return false;
        }
    }

    /// <summary>
    /// Finds the engine renderer behind the canvas (again when it is a different one) and binds its two drawing calls.
    /// </summary>
    static bool Bind(IMeitouCanvas ui)
    {
        if (s_dead) return false;

        try
        {
            s_canvasField ??= ui.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .FirstOrDefault(f => f.FieldType.Name == "KitCanvas");
            if (s_canvasField?.GetValue(ui) is not { } canvas)
            {
                s_dead = s_canvasField is null;
                return false;
            }

            s_rendererProperty ??= canvas.GetType().GetProperty("Renderer", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (s_rendererProperty?.GetValue(canvas) is not { } renderer)
            {
                s_dead = true;
                return false;
            }

            if (ReferenceEquals(renderer, s_renderer)) return true;

            var type = renderer.GetType();
            var rect = type.GetMethod("Rect", BindingFlags.Instance | BindingFlags.Public, [typeof(UiRect), typeof(Vector4), typeof(float), typeof(Vector4?), typeof(float), typeof(float)]);
            var gradient = type.GetMethod("GradientRect", BindingFlags.Instance | BindingFlags.Public, [typeof(UiRect), typeof(Vector4), typeof(Vector4), typeof(float)]);
            if (rect is null || gradient is null)
            {
                s_dead = true;
                return false;
            }

            s_rect = (Action<UiRect, Vector4, float, Vector4?, float, float>)Delegate.CreateDelegate(typeof(Action<UiRect, Vector4, float, Vector4?, float, float>), renderer, rect);
            s_gradient = (Action<UiRect, Vector4, Vector4, float>)Delegate.CreateDelegate(typeof(Action<UiRect, Vector4, Vector4, float>), renderer, gradient);
            s_renderer = renderer;
            return true;
        }
        catch (Exception)
        {
            s_dead = true;
            return false;
        }
    }
}
