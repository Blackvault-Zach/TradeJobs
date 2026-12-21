using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Modding;
using Meitou.Simulation;

namespace TradeJobs;

/// <summary>
/// Two patches that make the seller's "E" button work inside a job row. The game has no hook for a button in a job row, so:
/// the native HUD, which draws its rows itself (<c>CommandDock.DrawJobRow</c>), gets the button drawn after a seller's row is, with the dock's own
/// button; and the faithful HUD, whose row takes a press as the start of a drag before a mod's control sees it (<c>OrdersPanel.JobRowControlAt</c>),
/// is told that a press on this mod's control is not on the row. A game whose code has changed gets no patch and a line in the log.
/// </summary>
static class NativeRowButton
{
    /// <summary>
    /// The methods patched.
    /// </summary>
    const string Docks = "Meitou.Game.Ui.Hud.ModHudHost:DrawDocks", NativeDock = "Meitou.Game.Ui.Hud.CommandDock:Draw", NativeRow = "Meitou.Game.Ui.Hud.CommandDock:DrawJobRow", Overlay = "Meitou.Game.Ui.Hud.HudComposer:DrawOverlayLayer", FaithfulRow = "Meitou.Game.Ui.OrdersPanel:JobRowControlAt";

    /// <summary>
    /// The control property that names a mod's control's owner (<c>ScreenControls.OwnerProperty</c>).
    /// </summary>
    const string OwnerProperty = "ModOwner";

    /// <summary>
    /// The canvas's <c>ForgedButton(ulong, UiRect, string, bool, bool, bool, float, bool, string)</c>, found once.
    /// </summary>
    static MethodInfo? s_button;

    /// <summary>
    /// Whether the button method was looked for.
    /// </summary>
    static bool s_looked;

    /// <summary>
    /// Applies the patches; a failure is logged and leaves that HUD without the patch.
    /// </summary>
    public static void Apply(ModContext context)
    {
        Patch(context, NativeRow, nameof(AfterNativeRow), "native HUD");
        Patch(context, FaithfulRow, nameof(AfterFaithfulRow), "faithful HUD");
        Patch(context, Docks, nameof(BeforeDocks), "native HUD (stats docks)", pre: true);
        Patch(context, Overlay, nameof(AfterOverlay), "native HUD (config windows on top)");
    }

    /// <summary>
    /// The native HUD draws a mod's popup windows before its own inventory and storage windows, which then cover them. After it has drawn
    /// those (<c>HudComposer.DrawOverlayLayer</c>), draws this mod's popup controls (the seller and buyer windows) once more, so they are on top.
    /// Their clicks already win over the native windows (<c>PointerOverPopupOverlay</c>).
    /// </summary>
    static void AfterOverlay(object __instance, object player, int width, int height, object controls)
    {
        try
        {
            if (controls is not IReadOnlyList<UiControl> all) return;

            List<UiControl>? mine = null;
            foreach (var c in all)
            {
                if (c.Properties is null || !c.Properties.TryGetValue("ModLayer", out string? layer) || layer != "Popup") continue;

                (mine ??= []).Add(c);
            }

            if (mine is null) return;

            var playerType = player.GetType();
            var draw = AccessTools.Method(__instance.GetType(), "DrawControlSlice");
            if (draw is null) return;

            // the interface keeps the pointer in a field, not a property: read as a property it was always (0, 0), so no hover ever lit
            var mouse = AccessTools.Field(playerType, "Mouse")?.GetValue(player) ?? AccessTools.Property(playerType, "Mouse")?.GetValue(player) ?? default(Vector2);
            string? action = AccessTools.Property(playerType, "SpeedButtonAction")?.GetValue(player) as string;
            object pixels = AccessTools.Property(playerType, "StandardPixels")?.GetValue(player) ?? 0f;
            draw.Invoke(__instance, [player, null, width, height, mine, mouse, action, pixels, false, false, false]);
        }
        catch
        {
            // never break the game's frame for a drawing nicety
        }
    }

    /// <summary>
    /// Puts postfix <paramref name="postfix"/> on <paramref name="method"/>.
    /// </summary>
    static void Patch(ModContext context, string method, string postfix, string what, bool pre = false)
    {
        try
        {
            var target = AccessTools.Method(method);
            if (target is null)
            {
                context.LogError($"ui: the {what}'s job row code was not found; no row button press there");
                return;
            }

            var hook = new HarmonyMethod(typeof(NativeRowButton), postfix);
            if (pre) context.Harmony.Patch(target, prefix: hook);
            else context.Harmony.Patch(target, postfix: hook);
            context.Log($"ui: {what} row button patched in");
        }
        catch (Exception e)
        {
            context.LogError($"ui: {what} row button not patched: " + e);
        }
    }

    /// <summary>
    /// Where the native HUD's command dock was drawn last and for which character (the selected one, else the lead), and when.
    /// </summary>
    static UiRect s_dock;
    static CharacterSnapshot? s_dockOwn;
    static long s_dockAt;

    /// <summary>
    /// The dock's rectangle and character when the native HUD drew it a moment ago.
    /// </summary>
    public static bool NativeDockNow(out UiRect dock, out CharacterSnapshot? own)
    {
        dock = s_dock;
        own = s_dockOwn;
        return Environment.TickCount64 - s_dockAt < 400;
    }

    static Type? s_boundsType, s_playerType;
    static PropertyInfo? s_boundsProperty;
    static MethodInfo? s_selectedMethod, s_leadMethod;

    /// <summary>
    /// After <c>CommandDock.Draw</c>: notes where the dock is and whom it shows, for the stats panel above it.
    /// </summary>
    static void AfterNativeDock(object __instance, object player)
    {
        try
        {
            // this runs every frame: the reflection lookups are made once per type
            var dockType = __instance.GetType();
            if (s_boundsType != dockType)
            {
                s_boundsType = dockType;
                s_boundsProperty = dockType.GetProperty("LastBounds");
            }

            if (s_boundsProperty?.GetValue(__instance) is UiRect bounds) s_dock = bounds;

            var type = player.GetType();
            if (s_playerType != type)
            {
                s_playerType = type;
                s_selectedMethod = AccessTools.Method(type, "Selected");
                s_leadMethod = AccessTools.Method(type, "Lead");
            }

            var selected = s_selectedMethod?.Invoke(player, null) as IEnumerable<CharacterSnapshot>;
            s_dockOwn = selected?.FirstOrDefault() ?? s_leadMethod?.Invoke(player, null) as CharacterSnapshot;
            s_dockAt = Environment.TickCount64;
        }
        catch
        {
            s_dockAt = 0;
        }
    }

    /// <summary>
    /// The mod's two stats docks as the host holds them (full, folded button), found once.
    /// </summary>
    static Type? s_ctxType;
    static PropertyInfo? s_ctxSnapshot, s_ctxLead;
    static object? s_full, s_tab;
    static string s_fullId = "", s_tabId = "";
    static PropertyInfo? s_faulted, s_bounds;

    /// <summary>
    /// A stats dock's screen rectangle as of this frame's draw (empty when it is not shown).
    /// </summary>
    public static UiRect DockBounds(bool tab)
    {
        var dock = tab ? s_tab : s_full;
        return dock is not null && s_bounds?.GetValue(dock) is UiRect r ? r : default;
    }

    /// <summary>
    /// Before <c>ModHudHost.DrawDocks(..., ctx, ...)</c>: shows the full stats dock, the folded button or neither, by hiding the others the way a
    /// faulted dock is hidden (a dock cannot hide itself; its plate is drawn before its callback runs).
    /// </summary>
    static void BeforeDocks(object __instance, object canvas, object ctx, object layout, float viewportW, float viewportH, float baseScale)
    {
        try
        {
            if (s_full is null || s_tab is null)
            {
                if (__instance.GetType().GetProperty("Docks")?.GetValue(__instance) is not System.Collections.IEnumerable docks) return;

                foreach (var dock in docks)
                {
                    string id = dock.GetType().GetProperty("FullId")?.GetValue(dock) as string ?? "";
                    if (id.EndsWith(":tradejobs-panel", StringComparison.Ordinal)) { s_full = dock; s_fullId = id; }
                    else if (id.EndsWith(":tradejobs-panel-tab", StringComparison.Ordinal)) { s_tab = dock; s_tabId = id; }
                }

                if (s_full is null || s_tab is null) return;

                s_faulted = s_full.GetType().GetProperty("Faulted");
                s_bounds = s_full.GetType().GetProperty("LastBounds");
            }

            // the native HUD has no screen control to take the world's snapshot from, so the mod's data comes from the HUD's own context
            var ctxType = ctx.GetType();
            if (s_ctxType != ctxType)
            {
                s_ctxType = ctxType;
                s_ctxSnapshot = ctxType.GetProperty("Snapshot");
                s_ctxLead = ctxType.GetProperty("Lead");
            }

            if (s_ctxSnapshot?.GetValue(ctx) is Meitou.Simulation.WorldSnapshot snapshot) TradeViews.Feed(snapshot);
            else TradeViews.Note("noctx", "diag: HUD context has no snapshot property");

            var lead = s_ctxLead?.GetValue(ctx) as CharacterSnapshot;
            bool show = StatsPanel.StatsWanted(lead), folded = StatsPanel.StatsFolded;
            s_faulted!.SetValue(s_full, !show || folded);
            s_faulted.SetValue(s_tab, !show || !folded);
            if (show) Drag(canvas, layout, viewportW, viewportH, baseScale, folded);
        }
        catch (Exception e)
        {
            TradeViews.Note("docksfail", "diag: native docks hook failed: " + e.GetType().Name + " " + e.Message);
        }
    }

    static bool s_dragging, s_wasDown;
    static object? s_layout;
    static Vector2 s_dragFrom;

    /// <summary>
    /// Lets the title strip of the stats dock (the whole small button's edge when folded) be dragged with the mouse, outside HUD Edit Mode: moves both
    /// docks' placement together, kept on the screen.
    /// </summary>
    static void Drag(object canvas, object layout, float w, float h, float scale, bool folded)
    {
        var input = canvas.GetType().GetProperty("Input")?.GetValue(canvas);
        if (input is null || layout is not Meitou.Game.Ui.Hud.HudLayoutConfig cfg) return;

        var type = input.GetType();
        var pointer = (Vector2)type.GetProperty("Pointer")!.GetValue(input)!;
        bool down = (bool)type.GetProperty("LeftDown")!.GetValue(input)!;
        bool pressed = down && !s_wasDown;
        s_wasDown = down;
        if (!ReferenceEquals(s_layout, cfg))
        {
            // a new layout object (new session or preset): put the docks where the player dragged them last
            s_layout = cfg;
            var saved = SalesSettings.Current;
            if (saved.NativeSet)
            {
                foreach (var id in new[] { s_fullId, s_tabId })
                {
                    var p = cfg.GetOrCreate(id);
                    p.OffsetX = (float)saved.NativeX;
                    p.OffsetY = (float)saved.NativeY;
                }
            }
        }

        var r = DockBounds(folded);
        if (pressed && r.Width > 0)
        {
            // the title text area: left of the HIDE/OFF buttons; the folded button has its own click, so only its thin rim drags
            var grip = folded ? new UiRect(r.X, r.Y, r.Width, 5 * scale) : new UiRect(r.X, r.Y, r.Width - 140 * scale, 34 * scale);
            s_dragging = grip.Contains(pointer.X, pointer.Y);
            s_dragFrom = pointer;
        }

        if (!down && s_dragging)
        {
            // let go: keep the place in the mod's settings
            s_dragging = false;
            var place = cfg.GetOrCreate(s_fullId);
            var keep = SalesSettings.Current;
            keep.NativeX = place.OffsetX;
            keep.NativeY = place.OffsetY;
            keep.NativeSet = true;
            return;
        }

        if (!s_dragging) return;

        var delta = (pointer - s_dragFrom) / scale;
        s_dragFrom = pointer;
        foreach (var id in new[] { s_fullId, s_tabId })
        {
            var p = cfg.GetOrCreate(id);
            p.OffsetX = Math.Clamp(p.OffsetX + delta.X, -w / scale + 40, 0);
            p.OffsetY = Math.Clamp(p.OffsetY + delta.Y, 0, h / scale - 40);
        }
    }

    /// <summary>
    /// After <c>CommandDock.DrawJobRow(canvas, player, own, i, rowR, s, jobsEnabled)</c>: the seller's button.
    /// </summary>
    static void AfterNativeRow(object canvas, CharacterSnapshot own, int i, UiRect rowR, float s)
    {
        if (!own.IsPlayer || i >= own.Jobs.Count) return;

        var type = own.Jobs[i].Type;
        bool buyer = type == BuyJob.Type;
        if (type != SellJob.Type && !buyer) return;

        if (!s_looked)
        {
            s_looked = true;
            s_button = canvas.GetType().GetMethod("ForgedButton", [typeof(ulong), typeof(UiRect), typeof(string), typeof(bool), typeof(bool), typeof(bool),
                typeof(float), typeof(bool), typeof(string), typeof(bool)]);
        }

        if (s_button is null) return;

        float miniW = 17f * s, miniH = 18f * s;
        float x = rowR.X + rowR.Width - miniW * (i > 0 ? 3f : 2f) - (i > 0 ? 8f : 5f) * s;
        var box = new UiRect(x, rowR.Y + (rowR.Height - miniH) * 0.5f, miniW, miniH);
        string tip = buyer ? "Buyer item: choose what this buyer buys and stores" : "Seller item: choose what this seller takes and sells";
        if (s_button.Invoke(canvas, [Id(buyer ? 0x3B1u : 0x3B0u, i), box, "$", false, false, false, 10f, false, tip, false]) is true)
        {
            if (buyer) BuyerUi.Current?.OpenFor(own);
            else SellerUi.Current?.OpenFor(own);
        }
    }

    /// <summary>
    /// After <c>OrdersPanel.JobRowControlAt(controls, p)</c>: no row where this mod has a control with an action, so the press reaches the control.
    /// </summary>
#pragma warning disable IDE1006 // Harmony finds the result by this exact name
    static void AfterFaithfulRow(IReadOnlyList<UiControl> controls, Vector2 p, ref UiControl? __result)
    {
        if (__result is null) return;

        foreach (var c in controls)
        {
            if (c.Action.Length > 0 && c.Properties.GetValueOrDefault(OwnerProperty) is { } owner && (owner == TradeJobsMod.Id || owner == TradeJobsMod.BuyUiId) && c.Bounds.Contains(p.X, p.Y))
            {
                __result = null;
                return;
            }
        }
    }
#pragma warning restore IDE1006

    /// <summary>
    /// A widget id for the button (an FNV-1a hash of a scope and the row).
    /// </summary>
    static ulong Id(uint scope, int index)
    {
        ulong h = 14695981039346656037UL;
        h = (h ^ scope) * 1099511628211UL;
        h = (h ^ (uint)index) * 1099511628211UL;
        return (h ^ 0u) * 1099511628211UL;
    }
}
