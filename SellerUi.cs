using System.Numerics;
using Meitou.Game.Ui;
using Meitou.Modding;
using Meitou.Simulation;

namespace TradeJobs;

/// <summary>
/// The "Seller item" button beside the jobs list of a character who has the seller job, and its small window: a text box for the part of the item
/// name this seller sells, SET (or Enter) sends <see cref="SetItemCommand"/>; CANCEL, Esc or a click outside changes nothing. Host thread.
/// </summary>
public sealed class SellerUi(ModContext context) : IUiExtension
{
    /// <summary>
    /// The window's size, pixels.
    /// </summary>
    const float Width = 660, Margin = 20;

    /// <summary>
    /// The button's tooltip.
    /// </summary>
    const int MaxRows = 16;

    /// <summary>
    /// The seller the last row button was built for (host thread).
    /// </summary>
    (CharacterId Who, string Name, ulong Lasting, Vector3 Where)? _target;

    const string Tooltip = "Seller item: choose what this seller takes from its storage and sells: part of the item's name.";

    /// <summary>
    /// The character the window is open for; null while closed.
    /// </summary>
    (CharacterId Who, string Name)? _open;

    /// <summary>
    /// The lasting id of the character the window is open for, and the load it waits for: a window opened on a world publishes nothing of its own,
    /// so it asks for a fresh publish (<see cref="RefreshCommand"/>) and shows nothing until the one of this world arrives.
    /// </summary>
    ulong _openLasting;

    bool _pendingLoad;
    TradeView? _loadFrom;
    int _loadStamp;

    /// <summary>
    /// Opens the window for a character, once the world has published its settings.
    /// </summary>
    void Begin(CharacterId who, string name, ulong lasting, Vector3 where)
    {
        _where = where;
        _open = (who, name);
        _openLasting = lasting;
        _loadFrom = TradeViews.Sell;
        _loadStamp = _loadFrom?.Stamp ?? 0;
        _pendingLoad = true;
        _list.Clear();
        _cfg = SellerConfig.Default;
        _pick = CharacterId.None;
        _text = "";
        _dropOpen = false;
        _rules = false;
        _items = false;
        _entryAt = -1;
        _never = SalesSettings.Current.NeverSell;
        _townAt = 0;
        _full = false;
        context.Enqueue(new RefreshCommand { Tick = context.Tick });
    }

    /// <summary>
    /// The text in the box.
    /// </summary>
    string _text = "";

    /// <summary>
    /// The seller's list so far, in priority order (the box's Enter adds to its end).
    /// </summary>
    readonly List<string> _list = [];

    /// <summary>
    /// The most entries a list holds.
    /// </summary>
    const int MaxEntries = 10;

    /// <summary>
    /// The most characters of the chosen trader's name shown in the window; the whole name shows on hover.
    /// </summary>
    const int MaxShown = 20;

    /// <summary>
    /// How many list rows show before the list box scrolls.
    /// </summary>
    const int ShownRows = 5;

    /// <summary>
    /// The registered action that takes an entry off the list.
    /// </summary>
    string _del = "", _up = "", _down = "", _tog = "";

    /// <summary>
    /// The mark in front of an entry that is switched off (it stays in the list, unsold).
    /// </summary>
    const char Off = '!';

    /// <summary>
    /// The seller's other settings (trader, nearest) while the window is open; its list is <see cref="_list"/>.
    /// </summary>
    SellerConfig _cfg = SellerConfig.Default;

    /// <summary>
    /// The trader picked in this window, still to be given a lasting id by the simulation.
    /// </summary>
    CharacterId _pick = CharacterId.None;

    /// <summary>
    /// Where the seller stands, to sort the traders by distance.
    /// </summary>
    Vector3 _where;

    /// <summary>
    /// The registered actions that step through the traders and switch the nearest option.
    /// </summary>
    string _near = "", _nearby = "", _less = "", _more = "", _tripLess = "", _tripMore = "";

    /// <summary>
    /// The item-name dropdown under the box: whether it is open, the names that match the box's text, and the first one shown.
    /// </summary>
    bool _dropOpen;

    List<string> _matches = [];
    int _dropAt;

    /// <summary>
    /// The registered actions of the dropdown.
    /// </summary>
    string _allTick = "", _sellAll = "", _allYes = "", _allNo = "", _catch = "", _dropClose = "", _drop = "", _item = "", _dropPrev = "", _dropNext = "", _choice = "";

    /// <summary>
    /// The matches the dropdown shows at once.
    /// </summary>
    const int DropRows = 7;

    /// <summary>
    /// Matches the dropdown to the box's text: names that contain it, the ones that start with it first (no text: every name).
    /// </summary>
    void Refilter()
    {
        string q = _text.Trim();
        _dropAt = 0;
        var types = SellEntry.Types.Where(t => q.Length == 0 || t.Label.Contains(q, StringComparison.OrdinalIgnoreCase)).Select(t => t.Text);
        IEnumerable<string> names = q.Length == 0
            ? TradeJobsMod.ItemNames
            : TradeJobsMod.ItemNames.Where(n => n.Contains(q, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(n => n.StartsWith(q, StringComparison.OrdinalIgnoreCase));
        _matches = [.. types, .. names];
    }

    /// <summary>
    /// What the dropdown shows for a match: an item name, or a type's label.
    /// </summary>
    static string MatchLabel(string match) => match.Length > 0 && match[0] == SellEntry.TypeMark ? SellEntry.Parse(match).Label : match;

    /// <summary>
    /// A dropdown name was clicked: it goes to the end of the list.
    /// </summary>
    void ChooseItem(string argument)
    {
        if (!int.TryParse(argument, out int at) || (uint)at >= (uint)_matches.Count) return;

        _text = _matches[at];
        AddPending();
        _dropOpen = false;
        _focus = true;
    }

    /// <summary>
    /// Starts the list from the character's saved text.
    /// </summary>
    void Load(string saved)
    {
        _cfg = SellerConfig.Parse(saved);
        _pick = CharacterId.None;
        _list.Clear();
        _list.AddRange(_cfg.List.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(MaxEntries));
        _text = "";
        _dropOpen = false;
        _matches = [];
    }

    /// <summary>
    /// Whether the box still has to take the keys (the first frame after opening).
    /// </summary>
    bool _focus;

    /// <summary>
    /// The registered styles and actions.
    /// </summary>
    /// <summary>
    /// The list's drag and drop: the entry being dragged (-1: none), the entry the pointer is over, whether the pointer moved far enough to be a drag,
    /// the edge of the list it is at (-1 top, 1 bottom, 0 none), when the last event and the last scroll step were, the action, the styles and the
    /// registration (for the list's scroll).
    /// </summary>
    int _dragFrom = -1, _dragOver = -1, _dragEdge;
    bool _dragMoved;
    long _dragLast, _scrollAt;
    /// <summary>
    /// The button last clicked and when: it is drawn darker for a moment, as pressed (the engine's skins draw only normal and highlighted).
    /// </summary>
    string _flashId = "";
    long _flashAt;
    const long FlashMs = 140;

    bool Flash(string id) => _flashId == id && Environment.TickCount64 - _flashAt < FlashMs;

    /// <summary>The window is drawn in the Faithful UI mode this frame (set in Window).</summary>
    bool _fx;

    string _fPanel = "", _fBar = "", _fBarRim = "", _fInk = "";

    static readonly Vector4 PressTint = new(0.42f, 0.42f, 0.42f, 1f);

    string Reg(UiRegistration r, string name, Action<UiActionContext> handler) =>
        r.RegisterAction(name, a =>
        {
            if (a.Kind == UiEventKind.Press)
            {
                _flashId = a.Node;
                _flashAt = Environment.TickCount64;
            }

            handler(a);
        });

    string _nameBox = "", _dragAct = "", _edge = "", _mark = "", _brand = "", _tiny = "", _townRow = "", _townPicked = "", _danger = "", _dangerBand = "", _dangerEdge = "";
    UiRegistration? _ui;

    /// <summary>
    /// How fast the list scrolls while an entry is dragged to its top or bottom edge, pixels a second (slow on purpose).
    /// </summary>
    const float DragScrollSpeed = 80;

    string _frame = "", _fill = "", _input = "", _mini = "", _row = "", _dim = "", _panel = "", _title = "", _hint = "", _redBox = "", _field = "", _button = "", _type = "", _accept = "", _cancel = "";

    /// <summary>
    /// The extension's id.
    /// </summary>
    public string Id => TradeJobsMod.Id;

    /// <summary>
    /// The extension of the running game, for the native HUD's row button (host thread).
    /// </summary>
    public static SellerUi? Current { get; private set; }

    /// <summary>
    /// Opens the window for <paramref name="who"/> (the native HUD's row button).
    /// </summary>
    public void OpenFor(CharacterSnapshot who)
    {
        Begin(who.Id, who.Name, who.LastingId.Value, who.Position);
    }

    /// <summary>
    /// Registers the job panel button, the window's styles, actions and control, above the other windows in the HUD's overlay.
    /// </summary>
    public void Register(UiRegistration registration)
    {
        registration.AddBuildingActions(BuildingLines);
        _dim = registration.RegisterStyle("seller-dim", new UiStyle { Background = new Vector4(0, 0, 0, 0.35f) });
        _panel = registration.RegisterStyle("seller-panel", new UiStyle { Background = new Vector4(0.07f, 0.07f, 0.06f, 0.97f) });
        _title = registration.RegisterStyle("seller-title", new UiStyle
        {
            Text = new Vector4(0.851f, 0.808f, 0.722f, 1),
            TextScale = 1.3f,
            TextAlign = "Left VCenter",
        });
        _gold = registration.RegisterStyle("seller-gold", new UiStyle
        {
            Text = new Vector4(1f, 0.82f, 0.25f, 1),
            TextScale = 1.15f,
            TextAlign = "Right VCenter",
        });
        _hint = registration.RegisterStyle("seller-hint", new UiStyle
        {
            Text = new Vector4(0.686f, 0.651f, 0.545f, 1),
            TextScale = 1.15f,
            TextAlign = "Left VCenter",
        });
        _redBox = registration.RegisterStyle("seller-warn", new UiStyle { Background = new Vector4(0.80f, 0.22f, 0.14f, 0.30f) });
        _field = registration.RegisterStyle("seller-field", new UiStyle { Background = new Vector4(0.05f, 0.04f, 0.035f, 1), Text = new Vector4(0.686f, 0.651f, 0.545f, 1), TextScale = 1.15f });
        _nameBox = registration.RegisterStyle("seller-name-box", new UiStyle { Background = new Vector4(0.05f, 0.04f, 0.035f, 1), Text = new Vector4(0.851f, 0.808f, 0.722f, 1), TextScale = 1.15f, TextAlign = "Center VCenter" });
        _choice = registration.RegisterStyle("seller-choice", new UiStyle
        {
            Background = new Vector4(0.05f, 0.04f, 0.035f, 1),
            Hover = new Vector4(0.15f, 0.125f, 0.10f, 1),
            Text = new Vector4(0.686f, 0.651f, 0.545f, 1),
            TextScale = 1.1f,
            TextAlign = "Left VCenter",
        });
        _button = registration.RegisterStyle("seller-button", new UiStyle
        {
            Skin = "Kenshi_Button1Skin",
            Text = new Vector4(0.686f, 0.651f, 0.545f, 1),
            TextScale = 0.85f,
            TextAlign = "Center VCenter",
        });
        _danger = registration.RegisterStyle("seller-danger", new UiStyle { Text = new Vector4(0.95f, 0.38f, 0.28f, 1), TextScale = 1.1f, TextAlign = "Left VCenter" });
        _dangerBand = registration.RegisterStyle("seller-danger-band", new UiStyle { Background = new Vector4(0.36f, 0.06f, 0.05f, 0.85f) });
        _dangerEdge = registration.RegisterStyle("seller-danger-edge", new UiStyle { Background = new Vector4(0.72f, 0.14f, 0.1f, 1) });
        _townRow = registration.RegisterStyle("seller-town-row", new UiStyle
        {
            Background = new Vector4(0.115f, 0.098f, 0.08f, 1),
            Hover = new Vector4(0.2f, 0.17f, 0.12f, 1),
            Text = new Vector4(0.686f, 0.651f, 0.545f, 1),
            TextAlign = "Left VCenter",
        });
        _townPicked = registration.RegisterStyle("seller-town-picked", new UiStyle
        {
            Background = new Vector4(0.30f, 0.235f, 0.13f, 1),
            Hover = new Vector4(0.34f, 0.27f, 0.15f, 1),
            Text = new Vector4(0.95f, 0.85f, 0.62f, 1),
            TextAlign = "Left VCenter",
        });
        _tiny = registration.RegisterStyle("seller-tiny", new UiStyle
        {
            Skin = "Kenshi_Button1Skin",
            Text = new Vector4(0.686f, 0.651f, 0.545f, 1),
            TextScale = 0.7f,
            TextAlign = "Center VCenter",
        });
        _mini = registration.RegisterStyle("seller-mini", new UiStyle
        {
            Skin = "Kenshi_Button1Skin",
            Text = new Vector4(0.686f, 0.651f, 0.545f, 1),
            TextAlign = "Center",
        });
        _frame = registration.RegisterStyle("seller-frame", new UiStyle { Background = new Vector4(0.17f, 0.16f, 0.135f, 1) });
        _edge = registration.RegisterStyle("seller-edge", new UiStyle { Background = new Vector4(0.77f, 0.63f, 0.38f, 0.16f) });
        _mark = registration.RegisterStyle("seller-mark", new UiStyle { Background = new Vector4(0.77f, 0.63f, 0.38f, 1) });
        _brand = registration.RegisterStyle("seller-brand", new UiStyle { Text = new Vector4(0.77f, 0.63f, 0.38f, 1), TextScale = 1.15f, TextAlign = "Right VCenter" });
        _fPanel = registration.RegisterStyle("seller-f-panel", new UiStyle { Skin = "Kenshi_FloatingPanelSkin" });
        _fBar = registration.RegisterStyle("seller-f-bar", new UiStyle { Background = new Vector4(0.80f, 0.74f, 0.60f, 1) });
        _fBarRim = registration.RegisterStyle("seller-f-bar-rim", new UiStyle { Background = new Vector4(0.30f, 0.23f, 0.15f, 1) });
        _fInk = registration.RegisterStyle("seller-f-ink", new UiStyle { Text = new Vector4(0.078f, 0.031f, 0.024f, 1), TextScale = 1.15f, TextAlign = "Left VCenter" });
        _fill = registration.RegisterStyle("seller-fill", new UiStyle { Background = new Vector4(0.055f, 0.043f, 0.035f, 0.94f) });
        _input = registration.RegisterStyle("seller-input", new UiStyle { Background = new Vector4(0.36f, 0.34f, 0.29f, 1) });
        _row = Reg(registration, "seller-row", _ => OpenTarget());
        Current = this;
        _ui = registration;
        _dragAct = Reg(registration, "seller-drag", Drag);
        context.Log("ui: registering the seller item window and row buttons");
        try
        {
            for (int i = 0; i < MaxRows; i++)
            {
                int row = i;
                registration.AddScreenControls(UiScreens.Hud, "JobsPanel@row" + row, UiAnchorPlacement.Inside, screen => RowButton(screen, row));
            }

            context.Log("ui: row buttons registered");
        }
        catch (Exception e)
        {
            context.LogError("ui: row buttons not registered: " + e);
        }

        _assignHere = Reg(registration, "seller-assign-here", _ => _assignOpen = !_assignOpen && _stoWho.Count > 0);
        _assignSeller = Reg(registration, "seller-assign-seller", _ => AssignHere(false));
        _assignBuyer = Reg(registration, "seller-assign-buyer", _ => AssignHere(true));
        // the Assign drop-down: a dark menu joined to the button, its rows plain bands
        _menuBack = registration.RegisterStyle("seller-menu-back", new UiStyle { Background = new Vector4(0.078f, 0.067f, 0.055f, 1) });
        _menuEdge = registration.RegisterStyle("seller-menu-edge", new UiStyle { Background = new Vector4(0.29f, 0.26f, 0.22f, 1) });
        _rowHover = registration.RegisterStyle("seller-menu-row", new UiStyle { Background = new Vector4(0.078f, 0.067f, 0.055f, 1), Hover = new Vector4(0.165f, 0.133f, 0.094f, 1) });
        _goldBar = registration.RegisterStyle("seller-menu-bar", new UiStyle { Background = new Vector4(0.078f, 0.067f, 0.055f, 1), Hover = new Vector4(0.77f, 0.63f, 0.38f, 1) });
        try
        {
            foreach (string screenId in new[] { "storage", "storage-own" })
            {
                // a trade storage's window grows by a strip at its foot, and the Assign button sits in it: every storage window, ARRANGE or not
                registration.AddScreenOverrides(screenId, "Root", GrowStorage);
                // the window's content area and its ARRANGE button (where it has one) are read, not changed: the button is centred and sized to them
                registration.AddScreenOverrides(screenId, "Content", screen => NoteWidget(ref _contentRect, ref _contentAt, screen));
                registration.AddScreenOverrides(screenId, "ArrangeButton", screen => NoteWidget(ref _arrangeRect, ref _arrangeAt, screen));
                registration.AddScreenControls(screenId, "Root", UiAnchorPlacement.Inside, StorageButton);
            }
        }
        catch (Exception e)
        {
            context.LogError("ui: storage window button not registered: " + e);
        }

        _type = Reg(registration, "seller-type", Typed);
        _del = Reg(registration, "seller-del", a =>
        {
            if (int.TryParse(a.Argument, out int at) && (uint)at < (uint)_list.Count) {
                _list.RemoveAt(at);
                _full = false;
            }
        });
        _up = Reg(registration, "seller-up", a => Move(a.Argument, -1));
        _down = Reg(registration, "seller-down", a => Move(a.Argument, 1));
        _tog = Reg(registration, "seller-toggle", a =>
        {
            if (int.TryParse(a.Argument, out int at) && (uint)at < (uint)_list.Count)
                _list[at] = _list[at][0] == Off ? _list[at][1..] : Off + _list[at];
        });
        _choose = Reg(registration, "seller-trader-choose", _ => StartPicking());
        _clear = Reg(registration, "seller-trader-clear", _ =>
        {
            _pick = CharacterId.None;
            _cfg = _cfg with { Trader = 0 };
        });
        _less = Reg(registration, "seller-recheck-less", _ => StepRecheck(-1));
        _more = Reg(registration, "seller-recheck-more", _ => StepRecheck(1));
        _tripLess = Reg(registration, "seller-trip-less", _ => StepTrip(-1));
        _tripMore = Reg(registration, "seller-trip-more", _ => StepTrip(1));
        _rulesOpen = Reg(registration, "seller-rules-open", _ => _rules = true);
        _rulesBack = Reg(registration, "seller-rules-back", _ => _rules = false);
        _itemsOpen = Reg(registration, "seller-items-open", _ => _items = true);
        _waitOpen = Reg(registration, "seller-wait-open", _ => _waits = true);
        _waitBack = Reg(registration, "seller-wait-back", _ => _waits = false);
        for (int row = 0; row < WaitRows.Seller.Length; row++)
        {
            int r = row;
            _waitOn[r] = Reg(registration, "seller-wait-on-" + r, _ => _cfg = _cfg with { Waits = WaitRows.Seller[r].SetOn(_cfg.Wait, !WaitRows.Seller[r].On(_cfg.Wait)) });
            _waitLess[r] = Reg(registration, "seller-wait-less-" + r, _ => _cfg = _cfg with { Waits = WaitRows.Seller[r].Step?.Invoke(_cfg.Wait, -1) ?? _cfg.Waits });
            _waitMore[r] = Reg(registration, "seller-wait-more-" + r, _ => _cfg = _cfg with { Waits = WaitRows.Seller[r].Step?.Invoke(_cfg.Wait, 1) ?? _cfg.Waits });
        }
        _itemsBack = Reg(registration, "seller-items-back", _ => _items = false);
        for (int kind = 0; kind < 4; kind++)
        {
            int k = kind;
            _gradeLess[k] = Reg(registration, "seller-grade-less-" + k, _ => StepGeneral(k, -1));
            _gradeMore[k] = Reg(registration, "seller-grade-more-" + k, _ => StepGeneral(k, 1));
            _gradeClear[k] = Reg(registration, "seller-grade-clear-" + k, _ => SetGeneral(k, 0));
        }
        _tripOn = Reg(registration, "seller-trip-on", _ => _cfg = _cfg with { TripOn = !_cfg.TripOn });
        _recOn = Reg(registration, "seller-recheck-on", _ => _cfg = _cfg with { RecheckOn = !_cfg.RecheckOn });
        _maxOn = Reg(registration, "seller-max-on", _ => _cfg = _cfg with { MaxTraders = _cfg.MaxTraders > 0 ? 0 : 3 });
        _maxLess = Reg(registration, "seller-max-less", _ => StepMax(-1));
        _maxMore = Reg(registration, "seller-max-more", _ => StepMax(1));
        _distOn = Reg(registration, "seller-dist-on", _ => _cfg = _cfg with { MaxDistance = _cfg.MaxDistance > 0 ? 0 : 100000 });
        _distLess = Reg(registration, "seller-dist-less", _ => StepDistance(-1));
        _distMore = Reg(registration, "seller-dist-more", _ => StepDistance(1));
        _townChosen = Reg(registration, "seller-town-chosen", _ =>
            _cfg = _cfg with { Town = _cfg.Town == SellerConfig.ChosenTown ? "" : SellerConfig.ChosenTown });
        _townPick = Reg(registration, "seller-town-pick", a =>
        {
            var towns = Towns();
            if (int.TryParse(a.Argument, out int at) && (uint)at < (uint)towns.Count)
                _cfg = _cfg with { Town = _cfg.Town == towns[at].Id ? "" : towns[at].Id };
        });
        _townClear = Reg(registration, "seller-town-clear", _ => _cfg = _cfg with { Town = "" });
        _townPrev = Reg(registration, "seller-town-prev", _ => _townAt = Math.Max(0, _townAt - _townPage));
        _townNext = Reg(registration, "seller-town-next", _ => _townAt += _townPage);
        _ovOn = Reg(registration, "seller-over-on", _ => _cfg = _cfg with { Overflow = !_cfg.Overflow });
        _ovRangeOn = Reg(registration, "seller-over-range-on", _ => _cfg = _cfg with { OverRange = _cfg.OverRange > 0 ? 0 : Overflow.DefaultRange });
        _ovLess = Reg(registration, "seller-over-less", _ => StepOverflow(-1));
        _ovMore = Reg(registration, "seller-over-more", _ => StepOverflow(1));
        _ovTown = Reg(registration, "seller-over-town", _ => _cfg = _cfg with { OverTown = !_cfg.OverTown });
        _arrow = registration.RegisterStyle("seller-arrow", new UiStyle { Background = new Vector4(0.686f, 0.651f, 0.545f, 1) });
        _listBox = registration.RegisterStyle("seller-list-box", new UiStyle { Background = new Vector4(0.095f, 0.08f, 0.066f, 1) });
        _arrowOff = registration.RegisterStyle("seller-arrow-off", new UiStyle { Background = new Vector4(0.27f, 0.27f, 0.27f, 1) });
        _buttonOff = registration.RegisterStyle("seller-button-off", new UiStyle { Background = new Vector4(0.14f, 0.13f, 0.11f, 1) });
        _opts = Reg(registration, "seller-options", a =>
        {
            if (int.TryParse(a.Argument, out int at) && (uint)at < (uint)_list.Count) _entryAt = at;
        });
        _optsBack = Reg(registration, "seller-options-back", _ => _entryAt = -1);
        _keepLess = Reg(registration, "seller-keep-less", _ => StepEntry(0, -1));
        _keepMore = Reg(registration, "seller-keep-more", _ => StepEntry(0, 1));
        _keepClear = Reg(registration, "seller-keep-clear", _ => SetKeep(0));
        _lvlLess = Reg(registration, "seller-level-less", _ => StepEntry(1, -1));
        _lvlMore = Reg(registration, "seller-level-more", _ => StepEntry(1, 1));
        _lvlClear = Reg(registration, "seller-level-clear", _ => StepEntry(1, int.MinValue));
        _copy = Reg(registration, "seller-copy", _ => Ask(true));
        _warnSet = Reg(registration, "seller-warn-set", _ => Proceed());
        _warnBack = Reg(registration, "seller-warn-back", _ => _warn = null);
        _warnTick = Reg(registration, "seller-warn-tick", _ => _warnHide = !_warnHide);
        _neverType = Reg(registration, "seller-never", a =>
        {
            if (a.Kind is UiEventKind.Text or UiEventKind.Submit) _never = a.Text;
        });
        _near = Reg(registration, "seller-near", _ => _cfg = _cfg with { Nearest = !_cfg.Nearest });
        _nearby = Reg(registration, "seller-nearby", _ => _cfg = _cfg with { Nearby = !_cfg.Nearby });
        _modOn = Reg(registration, "seller-mod-on", _ => _cfg = _cfg with { Mod = _cfg.Mod == 0 ? 1 : 0 });
        _modFirst = Reg(registration, "seller-mod-first", _ => { if (_cfg.Mod > 0) _cfg = _cfg with { Mod = _cfg.Mod == 2 ? 1 : 2 }; });
        _modOnly = Reg(registration, "seller-mod-only", _ => { if (_cfg.Mod > 0) _cfg = _cfg with { Mod = _cfg.Mod == 3 ? 1 : 3 }; });
        _drop = Reg(registration, "seller-drop", _ =>
        {
            _dropOpen = !_dropOpen;
            if (_dropOpen) Refilter();
        });
        _catch = registration.RegisterStyle("seller-catch", new UiStyle { Background = new Vector4(0, 0, 0, 0) });
        _dropClose = Reg(registration, "seller-drop-close", _ => _dropOpen = false);
        _sellAll = Reg(registration, "seller-sell-all", _ =>
        {
            if (SalesSettings.Current.ConfirmSellAll)
            {
                _confirmAll = true;
                _allHide = false;
                return;
            }

            _text = SellEntry.AllText;
            AddPending();
        });
        _allTick = Reg(registration, "seller-all-tick", _ => _allHide = !_allHide);
        _allNo = Reg(registration, "seller-all-no", _ => _confirmAll = false);
        _allYes = Reg(registration, "seller-all-yes", _ =>
        {
            _confirmAll = false;
            if (_allHide) SalesSettings.Current.ConfirmSellAll = false;
            _text = SellEntry.AllText;
            AddPending();
        });
        _item = Reg(registration, "seller-item", a => ChooseItem(a.Argument));
        _dropPrev = Reg(registration, "seller-drop-prev", _ => _dropAt = Math.Max(0, _dropAt - DropRows));
        _dropNext = Reg(registration, "seller-drop-next", _ => _dropAt = Math.Min(Math.Max(0, _matches.Count - DropRows), _dropAt + DropRows));
        _cancelPick = Reg(registration, "seller-pick-cancel", _ => _picking = false);
        _accept = Reg(registration, "seller-accept", _ => Ask(false));
        _cancel = Reg(registration, "seller-cancel", _ => Close());
        // the storage window's Assign menu is drawn on the popup layer, over the game's windows, where rows light under the pointer
        string menu = registration.RegisterControl("seller-assign-menu", MenuWindow);
        registration.Contribute(UiSlots.Overlay, frame => frame.CreateControl(menu), order: 121);
        string control = registration.RegisterControl("seller", Window);
        registration.Contribute(UiSlots.Overlay, frame => frame.CreateControl(control), order: 120);
    }

    /// <summary>
    /// Closes the window without changing anything.
    /// </summary>
    public void Close()
    {
        _open = null;
        _rules = false;
        _items = false;
        _entryAt = -1;
        _pendingLoad = false;
        _picking = false;
        _warn = null;
        _confirmAll = false;
        _waits = false;
    }

    /// <summary>
    /// A small button inside job row <paramref name="row"/> of the jobs list, left of its X, when that job is the seller job of a player's character.
    /// </summary>
    UiNode? RowButton(UiScreenContext screen, int row)
    {
        Fit.Begin(screen.Frame);
        TradeViews.Feed(screen.Snapshot);
        if (screen.Character is not { IsPlayer: true } who || row >= who.Jobs.Count || who.Jobs[row].Type != SellJob.Type) return null;

        _target = (who.Id, who.Name, who.LastingId.Value, who.Position);
        return new UiNode("seller-row-" + row, UiNodeKind.Button)
        {
            Placement = Fit.P(24, UiLength.Fill, Left: new UiLength(-60, 1)),
            Style = _mini,
            Text = "S",
            Tooltip = Tooltip,
            Action = _row,
        };
    }

    /// <summary>
    /// Whether <paramref name="screen"/> shows one of the player's trade storages; keeps its site and the selected characters (maybe none) for a press.
    /// </summary>
    bool StorageTarget(UiScreenContext screen)
    {
        Fit.Begin(screen.Frame);
        if (screen.Building is not { } site) return false;

        var machine = screen.Snapshot.Machines.FirstOrDefault(m => m.Site == site);
        if (machine is null || !TradeJobsMod.Storages.Contains(machine.Record)) return false;

        // (a town's storage has no site of the player's: nothing can be stored there)
        if (screen.Snapshot.Buildings.Any(b => b.Id == site)) BuyerUi.StorageWindow(site);
        if (_stoSite != site) _assignOpen = false;
        _stoSite = site;
        _stoWho = screen.Snapshot.Characters.Where(c => c.IsPlayer && c.Selected).Select(c => c.Id).ToList();
        if (_stoWho.Count == 0) _assignOpen = false;
        return true;
    }

    /// <summary>
    /// The Assign button's size in screen pixels: the game's button height and a width that fits any window (narrower when the window is).
    /// </summary>
    static (float Width, float Height, float Pad) AssignSize(float window) =>
        (Math.Min(130 * Fit.K, window - 24 * Fit.K), 30 * Fit.K, 8 * Fit.K);

    /// <summary>
    /// A trade storage's window, taller by a strip at its foot that the Assign button sits in; its own content keeps its place.
    /// </summary>
    UiWidgetOverride? GrowStorage(UiScreenContext screen)
    {
        if (!StorageTarget(screen)) return null;

        var (_, height, pad) = AssignSize(screen.Anchor.Width);
        return new UiWidgetOverride { Bounds = screen.Anchor with { Height = screen.Anchor.Height + height + pad } };
    }

    /// <summary>
    /// Keeps a widget's arranged rectangle and when it was seen; changes nothing.
    /// </summary>
    static UiWidgetOverride? NoteWidget(ref Meitou.Data.Ui.UiRect rect, ref long at, UiScreenContext screen)
    {
        rect = screen.Anchor;
        at = Environment.TickCount64;
        return null;
    }

    /// <summary>
    /// Whether a widget noted by <see cref="NoteWidget"/> was seen in this arrange (within the last few frames).
    /// </summary>
    static bool Fresh(long at) => Environment.TickCount64 - at < 120;

    /// <summary>
    /// The Assign button's left edge, from the window's: centred on the window's content area, as its ARRANGE button is, and its width (ARRANGE's when
    /// the window has one).
    /// </summary>
    (float Left, float Width) AssignAcross(UiScreenContext screen, float width)
    {
        if (Fresh(_arrangeAt) && _arrangeRect.Width > 0) width = _arrangeRect.Width;
        float centre = Fresh(_contentAt) && _contentRect.Width > 0 ? _contentRect.X + _contentRect.Width / 2 : screen.Anchor.X + screen.Anchor.Width / 2;
        return (centre - screen.Anchor.X - width / 2, width);
    }

    Meitou.Data.Ui.UiRect _contentRect, _arrangeRect;
    long _contentAt, _arrangeAt;

    /// <summary>
    /// A placement in screen pixels (not this mod's windows' scale).
    /// </summary>
    static UiPlacement Px(float width, float height, UiLength left, UiLength top) =>
        new(width, height, left, top);

    /// <summary>
    /// The Assign button, centred in the strip at the window's foot, with a drop-down mark; greyed while no character is selected.
    /// </summary>
    UiNode? StorageButton(UiScreenContext screen)
    {
        if (!StorageTarget(screen)) return null;

        var (width, height, pad) = AssignSize(screen.Anchor.Width);
        (float left, width) = AssignAcross(screen, width);
        bool any = _stoWho.Count > 0;
        var box = new UiNode("tradejobs-storage-assign", UiNodeKind.Panel)
        {
            Placement = Px(width, height, left, new UiLength(-(height + pad + 4 * Fit.K), 1)),
            Style = _hint,
            Pickable = false,
        };
        box.Children.Add(new UiNode("tradejobs-assign", UiNodeKind.Button)
        {
            Placement = Px(width, height, 0, 0),
            Style = _mini,
            Text = "Assign  ",
            TextScale = Math.Clamp(height / 30f, 0.6f, 2f),
            TextColour = any ? null : Greyed,
            Tooltip = any ? "Gives the Seller or Buyer job here to the selected characters." : "Select the characters to assign first.",
            Action = _assignHere,
        });
        float mark = 14 * Fit.K;
        box.Children.Add(new UiNode("tradejobs-assign-mark", UiNodeKind.Image)
        {
            Placement = Px(mark, mark, new UiLength(width / 2 + 23 * Fit.K), (height - mark) / 2),
            Image = System.IO.Path.Combine(context.Folder, "icons", _assignOpen ? "dropdown-up.png" : "dropdown.png"),
            Pickable = false,
        });

        // where the menu goes, in screen pixels: joined to the button's lower edge, or its upper edge when the screen has no room below
        float bx = screen.Anchor.X + left, buttonBottom = screen.Anchor.Y + screen.Anchor.Height - pad - 4 * Fit.K;
        float edge = Math.Max(1, Fit.K), row = 28 * Fit.K, menuHeight = row * 2 + 6 * Fit.K + edge * 2;
        bool room = buttonBottom + menuHeight + 6 * Fit.K <= screen.Frame.Viewport.Height;
        _menuPlace = new(bx, room ? buttonBottom - edge : buttonBottom - height - menuHeight + edge, width, menuHeight);
        _menuSeen = Environment.TickCount64;
        return box;
    }

    /// <summary>
    /// The Assign menu, while it is open and its storage window is shown: two rows on the popup layer at the place the button last gave.
    /// </summary>
    UiNode MenuWindow(UiFrameContext frame)
    {
        Fit.Begin(frame);
        if (!_assignOpen || Environment.TickCount64 - _menuSeen > 250) return new UiNode("seller-assign-menu") { Visible = false };

        var p = new Meitou.Data.Ui.UiRect(MathF.Round(_menuPlace.X), MathF.Round(_menuPlace.Y), MathF.Round(_menuPlace.Width), MathF.Round(_menuPlace.Height));
        float k = Fit.K, edge = MathF.Round(Math.Max(1, k)), row = MathF.Round(28 * k), first = edge + MathF.Round(3 * k);
        var root = new UiNode("seller-assign-menu") { Pickable = false, Layer = UiOverlayLayer.Popup };
        var box = new UiNode("tradejobs-storage-choices", UiNodeKind.Panel) { Placement = new UiPlacement(p.Width, p.Height, p.X, p.Y), Style = _menuEdge };
        box.Children.Add(new UiNode("tradejobs-storage-choices-fill", UiNodeKind.Panel)
        {
            Placement = new UiPlacement(p.Width - edge * 2, p.Height - edge * 2, edge, edge),
            Style = _menuBack,
            Pickable = false,
        });
        MenuRow(box, "seller", "Seller", "tag", "The selected characters take the Seller job and sell from this storage.", _assignSeller, p.Width, row, edge, first);
        MenuRow(box, "buyer", "Buyer", "bag", "The selected characters take the Buyer job and buy goods from traders into this storage.", _assignBuyer, p.Width, row, edge, first + row);
        // a hairline between the two rows
        box.Children.Add(new UiNode("tradejobs-menu-line", UiNodeKind.Panel)
        {
            Placement = new UiPlacement(p.Width - MathF.Round(16 * k), edge, MathF.Round(8 * k), first + row),
            Style = _menuEdge,
            Pickable = false,
        });
        root.Children.Add(box);
        return root;
    }

    /// <summary>
    /// One row of the Assign menu: an icon and a label; under the pointer the row lights and a gold bar shows at its left edge.
    /// </summary>
    void MenuRow(UiNode box, string id, string label, string icon, string tip, string action, float width, float row, float edge, float top)
    {
        // the icon is drawn at one of the sizes it was made in, whole pixels on whole pixels, so it is never scaled and stays sharp
        int[] made = [16, 20, 24, 28, 32];
        int icons = made.MinBy(n => Math.Abs(n - 16 * Fit.K));
        float k = Fit.K, inner = width - edge * 2, bar = MathF.Round(3 * k);
        // the bar lies under the row, as wide as it: only its left edge shows past the row, and both light while the pointer is over them
        box.Children.Add(new UiNode("tradejobs-menu-bar-" + id, UiNodeKind.Button) { Placement = new UiPlacement(inner, row, edge, top), Style = _goldBar, Pickable = false });
        box.Children.Add(new UiNode("tradejobs-menu-" + id, UiNodeKind.Button)
        {
            Placement = new UiPlacement(inner - bar, row, edge + bar, top),
            Style = _rowHover,
            Tooltip = tip,
            Action = action,
        });
        box.Children.Add(new UiNode("tradejobs-menu-icon-" + id, UiNodeKind.Image)
        {
            Placement = new UiPlacement(icons, icons, edge + MathF.Round(10 * k), top + MathF.Floor((row - icons) / 2)),
            Image = System.IO.Path.Combine(context.Folder, "icons", icon + "-" + icons + ".png"),
            Pickable = false,
        });
        box.Children.Add(new UiNode("tradejobs-menu-label-" + id, UiNodeKind.Label)
        {
            Placement = new UiPlacement(inner - MathF.Round(36 * k), row, edge + MathF.Round(34 * k), top),
            Style = _hint,
            Text = label,
            Pickable = false,
        });
    }

    Meitou.Data.Ui.UiRect _menuPlace;
    long _menuSeen;

    string _menuBack = "", _menuEdge = "", _rowHover = "", _goldBar = "";

    /// <summary>
    /// Gives the chosen job here to the characters that were selected when the button was built, and folds the choices away.
    /// </summary>
    void AssignHere(bool buyer)
    {
        _assignOpen = false;
        if (_stoSite is not { } site || _stoWho.Count == 0) return;

        if (buyer) context.Enqueue(new AssignBuyerCommand(_stoWho, site) { Tick = context.Tick });
        else context.Enqueue(new AssignSellerCommand(_stoWho, site) { Tick = context.Tick });
    }

    string? _stoSite;
    List<CharacterId> _stoWho = [];
    string _assignHere = "", _assignSeller = "", _assignBuyer = "";
    bool _assignOpen;

    /// <summary>
    /// The storage panel's button: gives the seller job here to the selected characters (host thread; reads the snapshot only).
    /// </summary>
    IEnumerable<UiBuildingAction> BuildingLines(UiBuildingContext panel)
    {
        if (!panel.Building.Owned || panel.Building.SiteId is not { } site || panel.Building.Record is not { } record
            || !TradeJobsMod.Storages.Contains(record)) return [];

        var who = panel.Snapshot.Characters.Where(c => c.IsPlayer && c.Selected).Select(c => c.Id).ToList();
        if (who.Count == 0) return [];

        return [new UiBuildingAction("Assign seller", "The selected characters take the Seller job and sell from this storage.",
            () => panel.Enqueue(new AssignSellerCommand(who, site) { Tick = panel.Tick }))];
    }

    /// <summary>
    /// Opens the window for the character the row button was last built for.
    /// </summary>
    void OpenTarget()
    {
        if (_target is not { } t) return;

        Begin(t.Who, t.Name, t.Lasting, t.Where);
    }

    /// <summary>
    /// The box's text changed, or Enter was pressed in it.
    /// </summary>
    void Typed(UiActionContext action)
    {
        if (action.Kind == UiEventKind.Text)
        {
            _text = action.Text;
            _dropOpen = true;
            Refilter();
            return;
        }

        if (action.Kind != UiEventKind.Submit) return;

        _text = action.Text;
        if (_text.Trim().Length == 0)
        {
            Accept();
            return;
        }

        AddPending();
        _dropOpen = false;
        _focus = true;
    }

    /// <summary>
    /// The shopkeepers, nearest to the seller first.
    /// </summary>
    List<SalesSystem.TraderInfo> Candidates() =>
        [.. Usable().OrderBy(t => Vector3.DistanceSquared(t.Position, _where))];

    /// <summary>
    /// The traders the seller may use: merchants of other mods only when the seller is set to use them.
    /// </summary>
    IEnumerable<SalesSystem.TraderInfo> Usable() => (TradeViews.Sell?.Traders ?? []).Where(t => t.Kind == 0 || _cfg.Mod > 0);

    /// <summary>
    /// Whether the merchant switches show: Fiefdom is loaded and one of its merchants stands in the world (or the seller already uses them).
    /// </summary>
    bool ModShown => _cfg.Mod > 0 || FiefdomBridge.Installed && (TradeViews.Sell?.Traders ?? []).Any(t => t.Kind != 0);

    /// <summary>
    /// The index in <paramref name="all"/> of the trader the seller has now (the one picked here, else the saved one); -1 for none.
    /// </summary>
    int TraderIndex(List<SalesSystem.TraderInfo> all) =>
        all.FindIndex(t => !_pick.IsNone ? t.Id == _pick : _cfg.Trader != 0 && t.Lasting == _cfg.Trader);

    /// <summary>
    /// Whether the window is hidden while the player clicks the trader to use.
    /// </summary>
    bool _picking;

    /// <summary>
    /// The registered actions of the trader row.
    /// </summary>
    string _choose = "", _clear = "", _cancelPick = "";

    /// <summary>
    /// Steps the recheck time through its choices.
    /// </summary>
    void StepRecheck(int by)
    {
        var steps = SellerConfig.RecheckSteps;
        int at = Array.FindIndex(steps, h => Math.Abs(h - _cfg.Recheck) < 0.001);
        if (at < 0) at = Array.IndexOf(steps, 1d);
        _cfg = _cfg with { Recheck = steps[Math.Clamp(at + by, 0, steps.Length - 1)] };
    }

    /// <summary>
    /// Whether the trader rules view is showing in place of the item list.
    /// </summary>
    bool _rules;

    /// <summary>
    /// Whether the item settings view (the grade limits) is shown.
    /// </summary>
    bool _items, _waits;
    string _waitOpen = "", _waitBack = "";
    readonly string[] _waitOn = new string[8], _waitLess = new string[8], _waitMore = new string[8];

    /// <summary>
    /// The registered actions of the item settings view's grade rows (weapons, armour, crossbows, robotic limbs): lower, higher, clear.
    /// </summary>
    readonly string[] _gradeLess = new string[4], _gradeMore = new string[4], _gradeClear = new string[4];

    /// <summary>
    /// The entry whose options window is open (an index of the list); -1 for none.
    /// </summary>
    int _entryAt = -1;

    /// <summary>
    /// The Never sell text while the window is open, and the registered actions of the options window, the copy button and the arrows' style.
    /// </summary>
    string _never = "";

    /// <summary>
    /// An item was refused because the list is full (shown in place of the hint until something changes).
    /// </summary>
    bool _full;

    /// <summary>
    /// The pop-up before SET: what could send the character off (null: not shown), whether SET + COPY asked for it, and its tick box.
    /// </summary>
    bool _confirmAll, _allHide;
    List<string>? _warn;
    bool _warnCopy, _warnHide;
    string _warnSet = "", _warnBack = "", _warnTick = "";

    string _neverType = "", _opts = "", _optsBack = "", _keepLess = "", _keepMore = "", _lvlLess = "", _lvlMore = "", _gold = "", _keepClear = "", _lvlClear = "", _itemsOpen = "", _itemsBack = "", _copy = "", _arrow = "", _listBox = "", _arrowOff = "", _buttonOff = "";

    /// <summary>
    /// The numbers the options step through: units to keep in the storage, and the highest weapon and armour grade sold (0: any grade).
    /// </summary>
    static readonly int[] KeepSteps = [0, 5, 10, 25, 50, 100, 250, 500, 1000];


    /// <summary>
    /// The first town shown in the rules view's town list.
    /// </summary>
    int _townAt;

    /// <summary>
    /// The registered actions of the rules view.
    /// </summary>
    string _rulesOpen = "", _rulesBack = "", _tripOn = "", _recOn = "", _maxOn = "", _maxLess = "", _maxMore = "", _distOn = "", _distLess = "", _distMore = "",
        _townChosen = "", _townPick = "", _townClear = "", _townPrev = "", _townNext = "", _modOn = "", _modFirst = "", _modOnly = "",
        _ovOn = "", _ovRangeOn = "", _ovLess = "", _ovMore = "", _ovTown = "";

    /// <summary>
    /// How many towns the rules view lists at a time (the town list gets shorter when more rows are shown above it).
    /// </summary>
    int _townPage = 5;

    /// <summary>
    /// The towns the traders of the world stand in, by name, with how many traders each has.
    /// </summary>
    List<(string Id, string Name, int Count)> Towns() =>
    [
        .. Usable().Where(t => t.TownId.Length > 0)
            .GroupBy(t => t.TownId)
            .Select(g => (g.Key, g.First().TownName.Length > 0 ? g.First().TownName : g.Key, g.Count()))
            .OrderBy(t => t.Item2, StringComparer.OrdinalIgnoreCase),
    ];

    /// <summary>
    /// The rules in a few words, for the main view.
    /// </summary>
    string RulesSummary()
    {
        var parts = new List<string>();
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        if (_cfg.TripOn) parts.Add(_cfg.Trip.ToString("0.##", culture) + " h per trip");
        if (_cfg.MaxTraders > 0) parts.Add(_cfg.MaxTraders + " traders");
        if (_cfg.MaxDistance > 0) parts.Add((_cfg.MaxDistance / 100).ToString("0", culture) + " m");
        if (_cfg.Town.Length > 0) parts.Add("one town");
        return parts.Count == 0 ? "none" : string.Join(", ", parts);
    }

    /// <summary>
    /// Steps the most-traders limit; stepping while it is off switches it on.
    /// </summary>
    void StepMax(int by)
    {
        var steps = SellerConfig.TraderSteps;
        int at = _cfg.MaxTraders > 0 ? Array.IndexOf(steps, _cfg.MaxTraders) : 2;
        if (at < 0) at = 2;
        _cfg = _cfg with { MaxTraders = steps[Math.Clamp(at + by, 0, steps.Length - 1)] };
    }

    /// <summary>
    /// Steps the overflow range through its choices; stepping while it is off (no limit) switches it on.
    /// </summary>
    void StepOverflow(int by)
    {
        var steps = Overflow.RangeSteps;
        int at = _cfg.OverRange > 0 ? Array.FindIndex(steps, d => Math.Abs(d - _cfg.OverRange) < 1) : 1;
        if (at < 0) at = 1;
        _cfg = _cfg with { OverRange = steps[Math.Clamp(at + by, 0, steps.Length - 1)] };
    }

    /// <summary>
    /// Steps the distance limit; stepping while it is off switches it on.
    /// </summary>
    void StepDistance(int by)
    {
        var steps = SellerConfig.DistanceSteps;
        int at = _cfg.MaxDistance > 0 ? Array.FindIndex(steps, d => Math.Abs(d - _cfg.MaxDistance) < 1) : 3;
        if (at < 0) at = 3;
        _cfg = _cfg with { MaxDistance = steps[Math.Clamp(at + by, 0, steps.Length - 1)] };
    }

    /// <summary>
    /// The rules view: an on/off switch for each rule, its value with steps, and the list of towns to keep to.
    /// </summary>
    UiNode RulesPanel(string name)
    {
        const float rowHeight = 36, btn = 34, onWidth = 56, buttonHeight = 36, top0 = 62, note = 14, grp = 14;
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        int mod = ModShown ? 3 : 0, extra = mod + 3;
        float townRows = extra >= 6 ? 3 : 4;
        _townPage = (int)townRows;
        int groups = mod > 0 ? 2 : 1;
        float townTop = top0 + note + grp * (groups + 1) + rowHeight * (7 + extra) + 8;
        float neverTop = townTop + (townRows + 1) * rowHeight + 16;
        float height = neverTop + rowHeight * 2 + 8 + buttonHeight + Margin;
        var panel = Shell("seller-panel", Fit.P(Width, height, Left: new UiLength(-Width / 2, 0.5f), Top: new UiLength(-height / 2, 0.5f)));
        AddTitle(panel, "TRADER CONFIGURATION: " + name);

        float right = Width - Margin;
        float stepLeft = right - btn * 2 - 4, onLeft = stepLeft - 8 - onWidth, labelWidth = onLeft - Margin - 8;
        const float valueWidth = 96;
        float valueLeft = onLeft - 8 - valueWidth;
        // value: the part of the rule that can be changed, in a box; a rule that is off is greyed whole
        void Row(int row, string label, string? value, bool on, string toggle, string less, string more, string tip = "")
        {
            // the merchant rules and the overflow rules are each a group: a gap before it and a box behind it
            float y = top0 + row * rowHeight + (row > 0 ? note : 0) + grp * ((mod > 0 && row >= 6 ? 1 : 0) + (row >= 6 + mod ? 1 : 0));
            var text = on ? (Vector4?)null : Greyed;
            // with no trader chosen and the nearest-trader rule off, nothing runs: every other rule says so
            bool dead = row > 0 && _cfg.Trader == 0 && !_cfg.Nearby;
            if (dead && tip.Length == 0) tip = "This does nothing until you select a trader or enable nearest trader.";
            float shift = dead ? 14 : 0;
            if (dead)
                panel.Children.Add(new UiNode("rule-warn-" + row, UiNodeKind.Label)
                {
                    Placement = Fit.P(14, rowHeight - 2, Left: Margin, Top: y),
                    Style = _hint,
                    TextColour = new Vector4(0.92f, 0.28f, 0.2f, 1),
                    Text = "!",
                    Tooltip = tip,
                });
            panel.Children.Add(new UiNode("rule-label-" + row, UiNodeKind.Label)
            {
                Placement = Fit.P((value is null ? onLeft : valueLeft) - Margin - 8 - shift, rowHeight - 2, Left: Margin + shift, Top: y),
                Style = _hint,
                TextColour = text,
                Text = label,
                Tooltip = tip,
            });
            if (value is not null)
            {
                panel.Children.Add(Rim("rule-value-rim-" + row, valueWidth, 28, valueLeft, y, on ? _input : _frame));
                panel.Children.Add(new UiNode("rule-value-" + row, UiNodeKind.Label)
                {
                    Placement = Fit.P(valueWidth, 28, Left: valueLeft, Top: y),
                    Style = _field,
                    TextColour = text,
                    Text = "  " + value,
                    Pickable = false,
                });
            }

            panel.Children.Add(Small("rule-on-" + row, on ? "ON" : "OFF", toggle, "", onLeft, y, onWidth, tip));
            if (less.Length == 0) return;

            panel.Children.Add(Small("rule-less-" + row, "<", less, "", stepLeft, y, btn));
            panel.Children.Add(Small("rule-more-" + row, ">", more, "", right - btn, y, btn));
        }

        // a soft box behind each group of rules that go together
        void GroupBox(string id, int firstRow)
        {
            float top = top0 + firstRow * rowHeight + note + grp * ((mod > 0 && firstRow >= 6 ? 1 : 0) + (firstRow >= 6 + mod ? 1 : 0)) - 5;
            panel.Children.Add(new UiNode(id, UiNodeKind.Panel) { Placement = Fit.P(Width - Margin * 2 + 12, rowHeight * 3 + 6, Left: Margin - 6, Top: top), Style = _edge, Pickable = false });
        }

        if (mod > 0) GroupBox("rule-group-merchants", 6);
        GroupBox("rule-group-overflow", 6 + mod);
        // the first rule is the only way to a trader when none is chosen: boxed on its own, red while it is off
        panel.Children.Add(new UiNode("rule-group-nearby", UiNodeKind.Panel) { Placement = Fit.P(Width - Margin * 2 + 12, rowHeight + 2, Left: Margin - 6, Top: top0 - 5), Style = _cfg.Nearby ? _edge : _redBox, Pickable = false });
        Row(0, "No trader chosen: use the nearest trader", null, _cfg.Nearby, _nearby, "", "", "Needs this ON, or a trader chosen below. With both missing the seller does nothing.");
        Row(1, "Chosen trader closed or broke: use nearest", null, _cfg.Nearest, _near, "", "");
        Row(2, "Give up a trip longer than", _cfg.Trip.ToString("0.##", culture) + " h", _cfg.TripOn, _tripOn, _tripLess, _tripMore);
        Row(3, "Try at most this many traders per trip", _cfg.MaxTraders > 0 ? _cfg.MaxTraders.ToString(culture) : "N", _cfg.MaxTraders > 0, _maxOn, _maxLess, _maxMore);
        Row(4, "Only traders within about", _cfg.MaxDistance > 0 ? (_cfg.MaxDistance / 100).ToString("0", culture) + " m" : "N m", _cfg.MaxDistance > 0, _distOn, _distLess, _distMore);
        Row(5, "Only traders in the chosen trader's town", null, _cfg.Town == SellerConfig.ChosenTown, _townChosen, "", "");
        if (mod > 0)
        {
            Row(6, "Also use Fiefdom town merchants", null, _cfg.Mod > 0, _modOn, "", "");
            Row(7, "  Merchants first (before game shopkeepers)", null, _cfg.Mod == 2, _modFirst, "", "");
            Row(8, "  Only merchants", null, _cfg.Mod == 3, _modOnly, "", "");
        }

        string overRange = _cfg.OverRange > 0 ? (_cfg.OverRange / 100).ToString("0", culture) + " m" : "no limit";
        Row(6 + mod, "Storage empty: also use nearby storages", null, _cfg.Overflow, _ovOn, "", "");
        Row(7 + mod, "  Only storages within about", overRange, _cfg.Overflow && _cfg.OverRange > 0, _ovRangeOn, _ovLess, _ovMore);
        Row(8 + mod, "  Only storages in the same town or outpost", null, _cfg.Overflow && _cfg.OverTown, _ovTown, "", "");

        var towns = Towns();
        string picked = _cfg.Town.Length == 0 || _cfg.Town == SellerConfig.ChosenTown ? "any" : towns.FirstOrDefault(t => t.Id == _cfg.Town).Name ?? _cfg.Town;
        float yTown = top0 + note + grp * (groups + 1) + rowHeight * (6 + extra);
        bool townOn = _cfg.Town.Length > 0;
        float townLeft = valueLeft - 104, townWidth = right - btn - 8 - townLeft;
        panel.Children.Add(new UiNode("rule-town-label", UiNodeKind.Label)
        {
            Placement = Fit.P(townLeft - Margin - 8, rowHeight - 2, Left: Margin, Top: yTown),
            Style = _hint,
            TextColour = townOn ? null : Greyed,
            Text = "Or only traders in one town:",
        });
        panel.Children.Add(Rim("rule-town-rim", townWidth, 28, townLeft, yTown, townOn ? _input : _frame));
        panel.Children.Add(new UiNode("rule-town-value", UiNodeKind.Label)
        {
            Placement = Fit.P(townWidth, 28, Left: townLeft, Top: yTown),
            Style = _field,
            TextColour = townOn ? null : Greyed,
            Text = "  " + (_cfg.Town == SellerConfig.ChosenTown ? "the chosen trader's" : picked),
            Pickable = false,
        });
        panel.Children.Add(Small("rule-town-clear", "x", _townClear, "", right - btn, yTown, btn));

        var list = new UiNode("rule-towns") { Placement = Fit.P(Width - Margin * 2, (townRows + 1) * rowHeight + 8, Left: Margin, Top: townTop), Style = _field };
        if (towns.Count == 0)
        {
            list.Children.Add(new UiNode("rule-none", UiNodeKind.Label)
            {
                Placement = Fit.P(Width - Margin * 2 - 20, rowHeight, Left: 10, Top: 4),
                Style = _hint,
                Text = "No trader is standing in a town right now.",
            });
        }
        else
        {
            _townAt = Math.Clamp(_townAt, 0, Math.Max(0, towns.Count - (int)townRows));
            for (int i = 0; i < townRows && _townAt + i < towns.Count; i++)
            {
                var town = towns[_townAt + i];
                list.Children.Add(Rim("rule-town-rim-" + i, Width - Margin * 2 - 8, rowHeight - 2, 4, 4 + i * rowHeight, _input));
                list.Children.Add(new UiNode("rule-town-" + i, UiNodeKind.Button)
                {
                    Placement = Fit.P(Width - Margin * 2 - 8, rowHeight - 2, Left: 4, Top: 4 + i * rowHeight),
                    Style = town.Id == _cfg.Town ? _townPicked : _townRow,
                    Text = (town.Id == _cfg.Town ? "> " : "   ") + town.Name + $"  ({town.Count} {(town.Count == 1 ? "trader" : "traders")})",
                    Action = _townPick,
                    Argument = (_townAt + i).ToString(culture),
                });
            }

            float footer = 4 + townRows * rowHeight;
            list.Children.Add(new UiNode("rule-town-count", UiNodeKind.Label)
            {
                Placement = Fit.P(300, rowHeight - 2, Left: 10, Top: footer),
                Style = _hint,
                Text = $"{_townAt + 1}-{Math.Min(_townAt + (int)townRows, towns.Count)} of {towns.Count}",
            });
            list.Children.Add(Small("rule-town-prev", "<", _townPrev, "", Width - Margin * 2 - 110, footer + 2, 48));
            list.Children.Add(Small("rule-town-next", ">", _townNext, "", Width - Margin * 2 - 56, footer + 2, 48));
        }

        panel.Children.Add(Rim("rule-towns-rim", Width - Margin * 2, (townRows + 1) * rowHeight + 8, Margin, townTop));
        panel.Children.Add(list);
        panel.Children.Add(new UiNode("rule-never-label", UiNodeKind.Label)
        {
            Placement = Fit.P(Width - Margin * 2, rowHeight - 2, Left: Margin, Top: neverTop),
            Style = _hint,
            Text = "Never sell, all sellers: name part, a + b, #Weapon",
        });
        panel.Children.Add(Rim("rule-never-rim", Width - Margin * 2, 34, Margin, neverTop + rowHeight, _input));
        panel.Children.Add(new UiNode("rule-never", UiNodeKind.TextBox)
        {
            Placement = Fit.P(Width - Margin * 2, 34, Left: Margin, Top: neverTop + rowHeight),
            Style = _field,
            Text = _never,
            MaxLength = 512,
            Action = _neverType,
        });
        const float buttonWidth = 140;
        float top = height - Margin - buttonHeight;
        panel.Children.Add(Button("seller-ok", "SET", _accept, Width - Margin - buttonWidth * 2 - 10, top, buttonWidth));
        panel.Children.Add(Button("seller-back", "BACK", _rulesBack, Width - Margin - buttonWidth, top, buttonWidth));
        return panel;
    }

    /// <summary>
    /// Steps the trip limit through its choices.
    /// </summary>
    void StepTrip(int by)
    {
        var steps = SellerConfig.TripSteps;
        int at = Array.FindIndex(steps, h => Math.Abs(h - _cfg.Trip) < 0.001);
        if (at < 0) at = Array.IndexOf(steps, 2d);
        _cfg = _cfg with { Trip = steps[Math.Clamp(at + by, 0, steps.Length - 1)] };
    }

    /// <summary>
    /// SELECT TRADER: hides the window until a trader is clicked in the world (or cancelled).
    /// </summary>
    void StartPicking()
    {
        _picking = true;
        context.Enqueue(new ClearInspectedCommand() { Tick = context.Tick });
    }

    /// <summary>
    /// Moves the entry at <paramref name="argument"/> up (-1) or down (1) the list.
    /// </summary>
    void Move(string argument, int by)
    {
        if (!int.TryParse(argument, out int at) || (uint)at >= (uint)_list.Count || (uint)(at + by) >= (uint)_list.Count) return;

        (_list[at], _list[at + by]) = (_list[at + by], _list[at]);
    }

    /// <summary>
    /// Puts the box's text at the end of the list and clears the box.
    /// </summary>
    void AddPending()
    {
        string entry = _text.Replace(',', ' ').Replace(';', ' ').Replace('|', ' ').Replace(SellEntry.Mark, ' ').Trim().TrimStart(Off).Trim();
        _text = "";
        if (entry.Length == 0 || _list.Contains(entry, StringComparer.OrdinalIgnoreCase)) return;

        if (_list.Count >= MaxEntries)
        {
            _full = true;
            return;
        }

        _full = false;
        _list.Add(entry);
    }

    /// <summary>
    /// SET: sends the list (the box's text too) and closes.
    /// </summary>
    void Accept() => Ask(false);

    /// <summary>
    /// What in the settings could send the character off into danger: a trip with no time limit, a trader picked by itself with no distance or town
    /// limit.
    /// </summary>
    List<string> StockRisks() =>
        TradeViews.Sell?.StockSellers.Contains(_openLasting) == true && !_list.Any(e => SellEntry.Parse(e).Keep > 0)
            ? ["~ TOWN STOCK: this storage is a Fiefdom town's stock and no amount is kept in it, so everything in it may be sold, leaving the town's merchants with nothing."]
            : [];

    List<string> NoTrader() =>
        _cfg.Trader == 0 && !_cfg.Nearby
            ? ["? NO TRADER: none is chosen and \"use the nearest trader\" is off.", "? This job will never leave to trade. Choose one or turn it on."]
            : [];

    List<string> Risks()
    {
        var risks = new List<string>();
        // with no trader chosen and no "use nearest" for that case, the character goes nowhere
        if (_cfg.Trader == 0 && !_cfg.Nearby) return risks;

        // searching only inside a town or a distance (no trader chosen) keeps the trip short, so a missing time limit is no danger
        bool bounded = _cfg.Trader == 0 && (_cfg.Town.Length > 0 || _cfg.MaxDistance > 0);
        if (!_cfg.TripOn && !bounded) risks.Add("! TRIP TIME LIMIT OFF: it never gives up, however far it goes.");
        // "no trader chosen" searches when none is chosen; "chosen trader lacks it" searches when one is
        if ((_cfg.Trader == 0 ? _cfg.Nearby : _cfg.Nearest) && _cfg.MaxDistance <= 0 && _cfg.Town.Length == 0)
            risks.Add("! NO DISTANCE OR TOWN LIMIT: it may walk to any trader in the world.");

        return risks;
    }

    /// <summary>
    /// SET (or SET + COPY): shows the warning first when the settings are risky and the Warnings setting is on, else sets.
    /// </summary>
    void Ask(bool copy)
    {
        _warnCopy = copy;
        var risks = NoTrader();
        if (SalesSettings.Current.WarnRisky) risks.AddRange(Risks());
        if (SalesSettings.Current.WarnTownStock) risks.AddRange(StockRisks());
        if (risks.Count == 0)
        {
            _warn = null;
            Proceed();
            return;
        }

        _warn = risks;
        _warnHide = false;
    }

    /// <summary>
    /// The pop-up's SET ANYWAY (or no pop-up needed): a ticked "Don't show this again" turns the Warnings setting off (it is saved with the other
    /// settings), then sets.
    /// </summary>
    void Proceed()
    {
        if (_warn is not null && _warnHide)
        {
            if (_warn.Any(l => l.StartsWith("! ", StringComparison.Ordinal))) SalesSettings.Current.WarnRisky = false;
            if (_warn.Any(l => l.StartsWith("~ ", StringComparison.Ordinal))) SalesSettings.Current.WarnTownStock = false;
        }

        _warn = null;
        if (_warnCopy) CopyToOthers();
        else Commit();
    }

    /// <summary>
    /// The pop-up: what could send the character off, a tick box to stop asking, BACK and SET ANYWAY.
    /// </summary>
    UiNode WarnPanel()
    {
        const float buttonHeight = 36, top0 = 78, room = Width - Margin * 2 - 40;
        // every sentence goes on as many lines as it needs, so none leaves the window at any screen or text size
        float lineHeight = MathF.Max(26, Fit.LineHeight(1.15f) + 2);
        var lines = _warn ?? [];
        var wrapped = lines.Select(l => Fit.Wrap(l, room, 1.15f)).ToList();
        // the no-trader notice is not a risk the Warnings setting covers, so it has no "Don't show this again"
        bool noTraderOnly = lines.Count > 0 && lines.All(l => l.StartsWith("? ", StringComparison.Ordinal));
        bool stockOnly = lines.Count > 0 && lines.All(l => l.StartsWith("~ ", StringComparison.Ordinal));
        var head = Fit.Wrap(noTraderOnly ? "THIS JOB WILL NOT TRADE ANYTHING." : stockOnly ? "THE TOWN'S SHELVES COULD BE EMPTIED." : "YOUR CHARACTER COULD RUN OFF AND BE KILLED.", room, 1.1f);
        float listTop = top0 + lineHeight * head.Count + 8, tickTop = listTop + wrapped.Sum(w => w.Count * lineHeight + 8) + 12;
        float height = tickTop + (noTraderOnly ? 0 : 36) + buttonHeight + Margin;
        var panel = Shell("seller-panel", Fit.P(Width, height, Left: new UiLength(-Width / 2, 0.5f), Top: new UiLength(-height / 2, 0.5f)));
        // a red band behind the title and a red edge round the window: this is a danger, not a hint
        panel.Children.Add(new UiNode("seller-warn-band", UiNodeKind.Panel) { Placement = Fit.P(new UiLength(-2, 1), 45, Left: 1, Top: 1), Style = _dangerBand, Pickable = false });
        panel.Children.Add(new UiNode("seller-warn-edge-t", UiNodeKind.Panel) { Placement = Fit.P(UiLength.Fill, 2, Left: 0, Top: 0), Style = _dangerEdge, Pickable = false });
        panel.Children.Add(new UiNode("seller-warn-edge-b", UiNodeKind.Panel) { Placement = Fit.P(UiLength.Fill, 2, Left: 0, Top: new UiLength(-2, 1)), Style = _dangerEdge, Pickable = false });
        panel.Children.Add(new UiNode("seller-warn-edge-l", UiNodeKind.Panel) { Placement = Fit.P(2, UiLength.Fill, Left: 0, Top: 0), Style = _dangerEdge, Pickable = false });
        panel.Children.Add(new UiNode("seller-warn-edge-r", UiNodeKind.Panel) { Placement = Fit.P(2, UiLength.Fill, Left: new UiLength(-2, 1), Top: 0), Style = _dangerEdge, Pickable = false });
        AddTitle(panel, noTraderOnly ? "WARNING: NO TRADER" : stockOnly ? "WARNING: TOWN STOCK" : "DANGER: RISKY SETTINGS");
        panel.Children.Add(new UiNode("seller-warn-head", UiNodeKind.Label)
        {
            Placement = Fit.P(Width - Margin * 2, lineHeight * head.Count, Left: Margin, Top: top0),
            Style = _danger,
            Text = string.Join("\n", head),
        });
        float lineTop = listTop;
        for (int i = 0; i < wrapped.Count; i++)
        {
            float tall = wrapped[i].Count * lineHeight;
            panel.Children.Add(new UiNode("seller-warn-" + i, UiNodeKind.Label)
            {
                Placement = Fit.P(Width - Margin * 2 - 16, tall + 4, Left: Margin + 16, Top: lineTop),
                Style = _field,
                TextColour = new Vector4(0.95f, 0.45f, 0.35f, 1),
                Text = string.Join("\n", wrapped[i].Select(l => "  " + l)),
                Pickable = false,
            });
            lineTop += tall + 8;
        }

        if (!noTraderOnly)
        {
            panel.Children.Add(Rim("seller-warn-rim", 28, 28, Margin, tickTop, _input));
            panel.Children.Add(Small("seller-warn-tick", _warnHide ? "x" : "", _warnTick, "", Margin, tickTop, 28));
            panel.Children.Add(new UiNode("seller-warn-tick-text", UiNodeKind.Label)
            {
                Placement = Fit.P(300, 28, Left: Margin + 38, Top: tickTop),
                Style = _hint,
                Text = "Don't show this again",
                Pickable = false,
            });
        }
        float buttonTop = height - Margin - buttonHeight;
        panel.Children.Add(Button("seller-warn-back", "BACK", _warnBack, Width - Margin - 140 - 190 - 10, buttonTop, 140));
        panel.Children.Add(Button("seller-warn-set", "SET ANYWAY", _warnSet, Width - Margin - 190, buttonTop, 190, new Vector4(0.95f, 0.38f, 0.28f, 1)));
        return panel;
    }

    /// <summary>
    /// The SELL ALL confirmation: what the entry does, then BACK and SELL ALL.
    /// </summary>
    UiNode SellAllPanel()
    {
        const float lineHeight = 30, buttonHeight = 36, top0 = 78;
        string[] lines =
        [
            "This seller will sell EVERY loose item in this storage.",
            "Worn gear and bags are left alone. Items on the Never sell",
            "list, or above the grade limits, are kept.",
            "",
            "It keeps selling until you turn the entry off or remove it.",
            "When the storage is empty the job pauses, so the character",
            "can do other work, and it starts again when items appear.",
            "",
            "Pressed by mistake? Press BACK: selling starts right away.",
        ];
        float height = top0 + lineHeight * lines.Length + 16 + 36 + buttonHeight + Margin;
        var panel = Shell("seller-panel", Fit.P(Width, height, Left: new UiLength(-Width / 2, 0.5f), Top: new UiLength(-height / 2, 0.5f)));
        AddTitle(panel, "SELL ALL: ARE YOU SURE?");
        for (int i = 0; i < lines.Length; i++)
            panel.Children.Add(new UiNode("seller-all-" + i, UiNodeKind.Label)
            {
                Placement = Fit.P(Width - Margin * 2, lineHeight, Left: Margin, Top: top0 + lineHeight * i),
                Style = _field,
                Text = lines[i],
                Pickable = false,
            });

        float tickTop = top0 + lineHeight * lines.Length + 16;
        panel.Children.Add(Rim("seller-all-rim", 28, 28, Margin, tickTop, _input));
        panel.Children.Add(Small("seller-all-tick", _allHide ? "x" : "", _allTick, "", Margin, tickTop, 28));
        panel.Children.Add(new UiNode("seller-all-tick-text", UiNodeKind.Label)
        {
            Placement = Fit.P(300, 28, Left: Margin + 38, Top: tickTop),
            Style = _hint,
            Text = "Don't show this again",
            Pickable = false,
        });
        float buttonTop = height - Margin - buttonHeight;
        panel.Children.Add(Button("seller-all-no", "BACK", _allNo, Width - Margin - 140 - 190 - 10, buttonTop, 140));
        panel.Children.Add(Button("seller-all-yes", "SELL ALL", _allYes, Width - Margin - 190, buttonTop, 190, new Vector4(0.77f, 0.63f, 0.38f, 1)));
        return panel;
    }

    /// <summary>
    /// Sends the window's settings and closes it.
    /// </summary>
    void Commit()
    {
        if (_open is not { } open) return;

        AddPending();
        if (_never.Trim() != SalesSettings.Current.NeverSell) SalesSettings.Current.NeverSell = _never.Trim();
        context.Enqueue(new SetItemCommand(open.Who, (_cfg with { List = string.Join(", ", _list) }).Serialize(), _pick.IsNone ? null : _pick) { Tick = context.Tick });
        Close();
    }

    /// <summary>
    /// SET and give the same list and settings to every other seller (each keeps its own trader).
    /// </summary>
    void CopyToOthers()
    {
        if (_open is not { } open) return;

        AddPending();
        context.Enqueue(new CopySettingsCommand(open.Who, (_cfg with { List = string.Join(", ", _list) }).Serialize()) { Tick = context.Tick });
        Commit();
    }

    /// <summary>
    /// Sets the keep option of the entry whose window is open.
    /// </summary>
    void SetKeep(int units)
    {
        if ((uint)_entryAt >= (uint)_list.Count) return;

        _list[_entryAt] = (SellEntry.Parse(_list[_entryAt]) with { Keep = units }).Format();
    }

    /// <summary>
    /// Steps an option of the entry whose window is open: what 0 is the units kept, 1 its grade limit (a step of <see cref="int.MinValue"/> clears it).
    /// </summary>
    void StepEntry(int what, int by)
    {
        if ((uint)_entryAt >= (uint)_list.Count) return;

        var e = SellEntry.Parse(_list[_entryAt]);
        if (what == 0)
        {
            int at = Math.Max(0, Array.IndexOf(KeepSteps, e.Keep));
            e = e with { Keep = KeepSteps[Math.Clamp(at + by, 0, KeepSteps.Length - 1)] };
        }
        else if (e.Grades() is { } grades)
        {
            e = e with { MaxGrade = by == int.MinValue ? 0 : StepGrade(grades, e.MaxGrade, by) };
        }

        _list[_entryAt] = e.Format();
    }

    /// <summary>
    /// The grade limit one step from <paramref name="current"/>: position 0 is no limit, then one position for each grade.
    /// </summary>
    static int StepGrade((string Name, int Level)[] grades, int current, int by)
    {
        int at = 0;
        for (int i = 0; i < grades.Length; i++)
        {
            if (grades[i].Level <= current) at = i + 1;
        }

        at = Math.Clamp(at + by, 0, grades.Length);
        return at == 0 ? 0 : grades[at - 1].Level;
    }

    /// <summary>
    /// The grades of a kind of the item settings view: weapons, armour, crossbows, robotic limbs.
    /// </summary>
    static (string Name, int Level)[] GradesOfKind(int kind) => kind == 0 ? SellEntry.WeaponGrades : SellEntry.ArmourGrades;

    /// <summary>
    /// The general grade limit of a kind (a gear level, 0 for any), from the settings.
    /// </summary>
    static int GeneralOf(int kind) => SellEntry.LevelOf(GradesOfKind(kind), GeneralName(kind));

    static string GeneralName(int kind)
    {
        var settings = SalesSettings.Current;
        return kind switch { 0 => settings.MaxWeapon, 1 => settings.MaxArmour, 2 => settings.MaxCrossbow, _ => settings.MaxLimb };
    }

    /// <summary>
    /// Sets the general grade limit of a kind in the settings (0: any grade).
    /// </summary>
    static void SetGeneral(int kind, int level)
    {
        string name = SellEntry.GradeName(GradesOfKind(kind), level);
        if (name.Length == 0) name = SalesSettings.AnyGrade;

        var settings = SalesSettings.Current;
        switch (kind)
        {
            case 0: settings.MaxWeapon = name; break;
            case 1: settings.MaxArmour = name; break;
            case 2: settings.MaxCrossbow = name; break;
            default: settings.MaxLimb = name; break;
        }
    }

    /// <summary>
    /// Steps the general grade limit of a kind.
    /// </summary>
    static void StepGeneral(int kind, int by) => SetGeneral(kind, StepGrade(GradesOfKind(kind), GeneralOf(kind), by));

    /// <summary>
    /// A row of a settings view: a label, then lower, higher and clear buttons.
    /// </summary>
    void StepRow(UiNode panel, string id, string text, string less, string more, string clear, float top)
    {
        const float btn = 34;
        float right = Width - Margin;
        panel.Children.Add(new UiNode(id, UiNodeKind.Label)
        {
            Placement = Fit.P(right - btn * 3 - 8 - Margin - 8, 28, Left: Margin, Top: top),
            Style = _hint,
            Text = text,
        });
        panel.Children.Add(Small(id + "-less", "<", less, "", right - btn * 3 - 8, top, btn));
        panel.Children.Add(Small(id + "-more", ">", more, "", right - btn * 2 - 4, top, btn));
        panel.Children.Add(Small(id + "-clear", "x", clear, "", right - btn, top, btn));
    }

    /// <summary>
    /// The options window of one list entry: units to keep in the storage, and the highest grade of this item sold (wins over the item settings).
    /// </summary>
    UiNode EntryPanel()
    {
        const float rowHeight = 36, buttonHeight = 36, top0 = 78;
        var e = SellEntry.Parse(_list[_entryAt]);
        var grades = e.Grades();
        float height = top0 + rowHeight * 3 + 20 + buttonHeight + Margin;
        var panel = Shell("seller-panel", Fit.P(Width, height, Left: new UiLength(-Width / 2, 0.5f), Top: new UiLength(-height / 2, 0.5f)));
        AddTitle(panel, "OPTIONS: " + e.Label);
        StepRow(panel, "opt-keep", e.Keep > 0 ? $"Keep at least {e.Keep} in the storage" : "Keep none in the storage (sell it all)", _keepLess, _keepMore, _keepClear, top0);
        if (grades is null)
        {
            panel.Children.Add(new UiNode("opt-level", UiNodeKind.Label)
            {
                Placement = Fit.P(Width - Margin * 2, 28, Left: Margin, Top: top0 + rowHeight),
                Style = _hint,
                Text = "This item has no grades.",
            });
        }
        else
        {
            string name = e.IsType ? e.Label.ToLowerInvariant() : e.Text;
            string text = e.MaxGrade > 0 ? $"Sell {name} up to {SellEntry.GradeName(grades, e.MaxGrade)}" : $"Sell {name} of any grade (item config)";
            StepRow(panel, "opt-level", text, _lvlLess, _lvlMore, _lvlClear, top0 + rowHeight);
        }

        panel.Children.Add(new UiNode("opt-hint", UiNodeKind.Label)
        {
            Placement = Fit.P(Width - Margin * 2, rowHeight - 2, Left: Margin, Top: top0 + rowHeight * 2 + 8),
            Style = _hint,
            Text = "The storage count only counts what is in the storage.",
        });
        panel.Children.Add(Button("seller-back", "BACK", _optsBack, Width - Margin - 140, height - Margin - buttonHeight, 140));
        return panel;
    }

    /// <summary>
    /// The item settings view: the highest grade sold of each kind of gear by every seller, for items that have no limit of their own (the mod's settings).
    /// </summary>
    UiNode ItemSettingsPanel()
    {
        const float rowHeight = 36, buttonHeight = 36, top0 = 78;
        float height = top0 + rowHeight * 5 + 20 + buttonHeight + Margin;
        var panel = Shell("seller-panel", Fit.P(Width, height, Left: new UiLength(-Width / 2, 0.5f), Top: new UiLength(-height / 2, 0.5f)));
        AddTitle(panel, "ITEM CONFIGURATION (all sellers)");
        string[] kinds = ["weapons", "armour", "crossbows", "robotic limbs"];
        for (int k = 0; k < 4; k++)
        {
            int level = GeneralOf(k);
            string text = level > 0 ? $"Sell {kinds[k]} up to {SellEntry.GradeName(GradesOfKind(k), level)}" : $"Sell {kinds[k]} of any grade";
            StepRow(panel, "gen-" + k, text, _gradeLess[k], _gradeMore[k], _gradeClear[k], top0 + rowHeight * k);
        }

        panel.Children.Add(new UiNode("gen-hint", UiNodeKind.Label)
        {
            Placement = Fit.P(Width - Margin * 2, rowHeight - 2, Left: Margin, Top: top0 + rowHeight * 4 + 8),
            Style = _hint,
            Text = "A limit set in an item's own ... options wins over these.",
        });
        panel.Children.Add(Button("seller-back", "BACK", _itemsBack, Width - Margin - 140, height - Margin - buttonHeight, 140));
        return panel;
    }

    /// <summary>
    /// The wait view: each wait setting of every sellers with its on/off switch and its amount (the same settings as the mod's Settings screen).
    /// </summary>
    UiNode WaitPanel()
    {
        const float rowHeight = 36, btn = 34, onWidth = 56, valueWidth = 110, buttonHeight = 36, top0 = 78;
        var rows = WaitRows.Seller;
        float height = top0 + rowHeight * rows.Length + 40 + buttonHeight + Margin;
        var panel = Shell("seller-panel", Fit.P(Width, height, Left: new UiLength(-Width / 2, 0.5f), Top: new UiLength(-height / 2, 0.5f)));
        AddTitle(panel, "WAIT CONFIGURATION (this seller)");
        float right = Width - Margin;
        float stepLeft = right - btn * 2 - 4, onLeft = stepLeft - 8 - onWidth, valueLeft = onLeft - 8 - valueWidth;
        var settings = _cfg.Wait;
        for (int i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            bool on = row.On(settings);
            float y = top0 + i * rowHeight;
            var grey = on ? (Vector4?)null : Greyed;
            panel.Children.Add(new UiNode("seller-wait-label-" + i, UiNodeKind.Label)
            {
                Placement = Fit.P((row.Value is null ? onLeft : valueLeft) - Margin - 8, rowHeight - 2, Left: Margin, Top: y),
                Style = _hint,
                TextColour = grey,
                Text = row.Label,
            });
            if (row.Value is not null)
            {
                panel.Children.Add(Rim("seller-wait-rim-" + i, valueWidth, 28, valueLeft, y, on ? _input : _frame));
                panel.Children.Add(new UiNode("seller-wait-value-" + i, UiNodeKind.Label)
                {
                    Placement = Fit.P(valueWidth, 28, Left: valueLeft, Top: y),
                    Style = _field,
                    TextColour = grey,
                    Text = "  " + row.Value(settings),
                    Pickable = false,
                });
            }

            panel.Children.Add(Small("seller-wait-on-" + i, on ? "ON" : "OFF", _waitOn[i], "", onLeft, y, onWidth));
            if (row.Step is null) continue;

            panel.Children.Add(Small("seller-wait-less-" + i, "<", _waitLess[i], "", stepLeft, y, btn));
            panel.Children.Add(Small("seller-wait-more-" + i, ">", _waitMore[i], "", right - btn, y, btn));
        }

        panel.Children.Add(new UiNode("seller-wait-hint", UiNodeKind.Label)
        {
            Placement = Fit.P(Width - Margin * 2, rowHeight - 2, Left: Margin, Top: top0 + rowHeight * rows.Length + 8),
            Style = _hint,
            Text = "A job that waits pauses, so the character can do other work. SET applies it.",
        });
        panel.Children.Add(Button("seller-wait-back", "BACK", _waitBack, Width - Margin - 140, height - Margin - buttonHeight, 140));
        return panel;
    }

    /// <summary>
    /// An up or down button with a drawn triangle, the same size and look wherever it is used.
    /// </summary>
    UiNode Arrow(string id, bool up, string action, string argument, float left, float top, float width, bool enabled = true)
    {
        var button = new UiNode(id, UiNodeKind.Button)
        {
            Placement = Fit.P(width, 28, Left: left, Top: top),
            Style = enabled ? _button : _buttonOff,
            Action = enabled ? action : "",
            Argument = argument,
            Pickable = enabled,
            Tint = enabled ? (Flash(id) ? PressTint : (_fx ? Vector4.One : ButtonTint)) : DeadTint,
        };
        // a triangle of eight 1 px rows, 2 px wider each, whole pixels throughout so its edges are clean and every arrow is the same size
        const int rows = 8;
        for (int i = 0; i < rows; i++)
        {
            float triangle = 2 + 2 * (up ? i : rows - 1 - i);
            button.Children.Add(new UiNode(id + "-" + i, UiNodeKind.Panel)
            {
                Placement = Fit.P(triangle, 1, Left: MathF.Floor((width - triangle) / 2), Top: (28 - rows) / 2 + i),
                Style = enabled ? _arrow : _arrowOff,
                Pickable = false,
            });
        }

        return button;
    }

    /// <summary>
    /// An amount of money for display: whole below a thousand, else to the nearest thousand ("527K").
    /// </summary>
    static string Cats(long money) => money < 1000 ? money.ToString(System.Globalization.CultureInfo.InvariantCulture) : (money + 500) / 1000 + "K";

    /// <summary>
    /// The window this frame.
    /// </summary>
    UiNode Window(UiFrameContext frame)
    {
        Fit.Begin(frame);
        _fx = frame.Mode == Meitou.Data.Ui.UiMode.Faithful;
        if (_open is not { } open) return new UiNode("seller") { Visible = false };

        if (_pendingLoad)
        {
            var now = TradeViews.Sell;
            TradeViews.Note("sellerwait", "diag: seller window waiting: view " + (now is null ? "null" : "stamp " + now.Stamp + " from " + _loadStamp));
            if (now is null || now.Stamp == 0 || (_loadFrom is not null && now.Epoch == _loadFrom.Epoch && now.Stamp == _loadStamp)) return new UiNode("seller") { Visible = false };

            Load(now.Items.GetValueOrDefault(_openLasting) ?? SalesSettings.Current.ItemText);
            _pendingLoad = false;
            _focus = true;
        }

        var root = new UiNode("seller") { Pickable = false, Layer = UiOverlayLayer.Popup, Animated = (_dragFrom >= 0 && _dragMoved) || Environment.TickCount64 - _flashAt < FlashMs + 60 };
        if (_picking)
        {
            if (TradeViews.Inspected(TradeViews.Sell) is { } clicked)
            {
                _pick = clicked;
                _cfg = _cfg with { Trader = TradeViews.Sell!.Traders.FirstOrDefault(t => t.Id == clicked).Lasting };
                _picking = false;
            }
            else
            {
                var bar = Shell("seller-pick", Fit.P(520, 44, Left: new UiLength(-260, 0.5f), Top: 60));
                bar.Children.Add(new UiNode("seller-pick-text", UiNodeKind.Label)
                {
                    Placement = Fit.P(400, 44, Left: 14, Top: 0),
                    Style = _title,
                    Text = "Click the trader to sell to.",
                });
                bar.Children.Add(Button("seller-pick-cancel", "CANCEL", _cancelPick, 396, 7, 110));
                root.Children.Add(bar);
                return root;
            }
        }

        root.Children.Add(new UiNode("seller-backdrop", UiNodeKind.Button) { Style = _dim, Action = _cancel });
        if (_confirmAll)
        {
            root.Children.Add(SellAllPanel());
            return root;
        }

        if (_warn is not null)
        {
            root.Children.Add(WarnPanel());
            return root;
        }

        if (_rules)
        {
            root.Children.Add(RulesPanel(open.Name));
            return root;
        }

        if (_waits)
        {
            root.Children.Add(WaitPanel());
            return root;
        }

        if (_items)
        {
            root.Children.Add(ItemSettingsPanel());
            return root;
        }

        if (_entryAt >= 0 && _entryAt < _list.Count)
        {
            root.Children.Add(EntryPanel());
            return root;
        }

        const float rowHeight = 36, btn = 34, boxTop = 92, boxHeight = 36, listTop = 140, buttonHeight = 36, scrollWidth = 22;
        float listHeight = Math.Clamp(_list.Count, 1, ShownRows) * rowHeight + 8;
        float tradeTop = listTop + listHeight + 26;
        float contentBottom = tradeTop + 28 + 18 + buttonHeight + Margin;
        float dropBottom = boxTop + boxHeight + 4 + (DropRows + 1) * rowHeight + 8 + 10 + buttonHeight + Margin;
        float tall = Math.Max(contentBottom, dropBottom);
        float height = _dropOpen ? tall : contentBottom;
        var placement = Fit.P(Width, height, Left: new UiLength(-Width / 2, 0.5f), Top: new UiLength(-tall / 2, 0.5f));
        var panel = Shell("seller-panel", placement);
        // behind everything else: a click on empty window space closes the dropdown
        if (_dropOpen) panel.Children.Add(new UiNode("seller-catch", UiNodeKind.Button) { Placement = Fit.P(Width, height, Left: 0, Top: 0), Style = _catch, Action = _dropClose });
        AddTitle(panel, "ITEMS TO SELL: " + open.Name);
        // the two settings windows, small, at the right of the row under the title; the list-full note (when it applies) at the left
        if (_full)
            panel.Children.Add(new UiNode("seller-hint", UiNodeKind.Label)
            {
                Placement = Fit.P(Width - Margin * 2 - 400, 28, Left: Margin, Top: 54),
                Style = _hint,
                Text = $"The list is full: {MaxEntries} items at most.",
            });
        if (!_full) panel.Children.Add(Small("seller-sell-all", "SELL ALL", _sellAll, "", Margin, 54, 120, "Adds one entry that sells every loose item in this storage. It still keeps the Never sell list and the grade limits."));
        panel.Children.Add(Small("seller-wait-open", "WAIT CONFIG", _waitOpen, "", Margin + 128, 54, 150, "When sellers wait before they set out: item count, load value, how full the storage is."));
        panel.Children.Add(Small("seller-items-open", "ITEM CONFIG", _itemsOpen, "", Width - Margin - 334, 54, 150, "General configuration for all items. An item's own options (...) take priority over these."));
        panel.Children.Add(Small("seller-rules-open", "TRADER CONFIG", _rulesOpen, "", Width - Margin - 176, 54, 176, "The rules for which traders this character uses."));
        panel.Children.Add(Rim("seller-box-rim", Width - Margin * 2 - btn - 6, boxHeight, Margin, boxTop, _input));
        panel.Children.Add(new UiNode("seller-box", UiNodeKind.TextBox)
        {
            Placement = Fit.P(Width - Margin * 2 - btn - 6, boxHeight, Left: Margin, Top: boxTop),
            Style = _field,
            Text = _text,
            MaxLength = SetItemCommand.MaxLength,
            Action = _type,
            Focus = _focus,
        });
        if (_text.Length == 0)
        {
            panel.Children.Add(new UiNode("seller-box-hint", UiNodeKind.Label)
            {
                Placement = Fit.P(240, boxHeight, Left: Margin + 8, Top: boxTop),
                Style = _hint,
                TextColour = new Vector4(0.467f, 0.467f, 0.467f, 1f),
                Text = "Search...",
                Pickable = false,
            });
        }
        panel.Children.Add(Arrow("seller-drop", _dropOpen, _drop, "", Width - Margin - btn, boxTop + 4, btn));
        _focus = false;
        float rowWidth = Width - Margin * 2 - scrollWidth - 8;
        panel.Children.Add(Rim("seller-list-rim", Width - Margin * 2, listHeight, Margin, listTop));
        var box = new UiNode("seller-list", UiNodeKind.ScrollView)
        {
            Placement = Fit.P(Width - Margin * 2, listHeight, Left: Margin, Top: listTop),
            Style = _listBox,
            Flow = UiFlow.Column,
            Padding = 4,
            ScrollStep = rowHeight,
        };
        for (int i = 0; i < _list.Count; i++)
        {
            bool off = _list[i][0] == Off;
            var entry = SellEntry.Parse(_list[i]);
            var row = new UiNode("seller-row-" + i) { Placement = Fit.P(rowWidth, rowHeight), Pickable = false };
            // behind the row's controls: while dragging it is what the pointer is over between them
            row.Children.Add(new UiNode("seller-slot-" + i, UiNodeKind.Panel) { Placement = UiPlacement.Fill, Style = _catch, Pickable = _dragMoved });
            const float y = 4, toggleWidth = 60;
            float right = rowWidth - 4;
            var entryGrades = entry.MaxGrade > 0 ? entry.Grades() : null;
            string custom = entry.Keep > 0 || entryGrades is not null
                ? "Custom settings enabled: " + string.Join(", ", new[] { entry.Keep > 0 ? $"keep {entry.Keep}" : null, entryGrades is not null ? $"up to {SellEntry.GradeName(entryGrades, entry.MaxGrade)}" : null }.OfType<string>())
                    + ". They take priority over the general item configuration."
                : "Options of this item. They take priority over the general item configuration.";
            row.Children.Add(new UiNode("seller-entry-" + i, UiNodeKind.Label)
            {
                Placement = Fit.P(right - btn * 4 - toggleWidth - 28, 28, Left: 8, Top: y),
                Style = _hint,
                Text = (i + 1) + ".  " + entry.Label,
                TextColour = off || (_dragMoved && i == _dragFrom) ? Greyed : null,
            });
            // the grip: the entry's name is where it is picked up and dragged
            row.Children.Add(new UiNode("seller-grip-" + i, UiNodeKind.Button)
            {
                Placement = Fit.P(right - btn * 4 - toggleWidth - 28, 28, Left: 8, Top: y),
                Style = _catch,
                Action = _dragAct,
                Argument = i.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Pointer = UiPointerEvents.Release | UiPointerEvents.Drag,
                Tooltip = "Drag to move it in the list.",
            });
            string at = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            row.Children.Add(Small("seller-tog-" + i, off ? "OFF" : "ON", _tog, at, right - btn * 4 - toggleWidth - 20, y, toggleWidth));
            row.Children.Add(Small("seller-opt-" + i, "...", _opts, at, right - btn * 4 - 12, y, btn, custom));
            row.Children.Add(Arrow("seller-up-" + i, true, _up, at, right - btn * 3 - 8, y, btn, i > 0));
            row.Children.Add(Arrow("seller-dn-" + i, false, _down, at, right - btn * 2 - 4, y, btn, i < _list.Count - 1));
            row.Children.Add(Small("seller-del-" + i, "x", _del, at, right - btn, y, btn));
            if (_dragMoved && _dragFrom >= 0 && i == _dragOver && i != _dragFrom)
            {
                // the edge the dragged entry would go over: the top one when it comes from below, the bottom one when it comes from above
                row.Children.Add(new UiNode("seller-over-wash-" + i, UiNodeKind.Panel) { Placement = UiPlacement.Fill, Style = _edge, Pickable = false });
                row.Children.Add(new UiNode("seller-over-bar-" + i, UiNodeKind.Panel)
                {
                    Placement = Fit.P(UiLength.Fill, 3, Top: _dragFrom > i ? 0 : new UiLength(-3, 1)),
                    Style = _mark,
                    Pickable = false,
                });
            }

            box.Children.Add(row);
        }

        panel.Children.Add(box);

        if (_dragMoved && _dragFrom >= 0)
        {
            // Dragged to the top or bottom edge, the list scrolls slowly; the zones exist only while there is room to scroll that way.
            float maxScroll = Math.Max(0, _list.Count * rowHeight + 8 - listHeight);
            long now = Environment.TickCount64;
            float dt = Math.Min(0.1f, (now - _scrollAt) / 1000f);
            _scrollAt = now;
            float offset = _ui?.ScrollOffset("seller-list") ?? 0;
            if (_dragEdge != 0 && _ui is not null)
            {
                offset = Math.Clamp(offset + _dragEdge * DragScrollSpeed * dt, 0, maxScroll);
                _ui.ScrollTo("seller-list", offset);
            }

            const float zone = 14;
            if (offset > 0.5f)
                panel.Children.Add(new UiNode("seller-edge-up", UiNodeKind.Panel) { Placement = Fit.P(Width - Margin * 2 - scrollWidth, zone, Left: Margin, Top: listTop), Style = _dragEdge < 0 ? _edge : _catch });
            if (offset < maxScroll - 0.5f)
                panel.Children.Add(new UiNode("seller-edge-dn", UiNodeKind.Panel) { Placement = Fit.P(Width - Margin * 2 - scrollWidth, zone, Left: Margin, Top: listTop + listHeight - zone), Style = _dragEdge > 0 ? _edge : _catch });
            if (now - _dragLast > 30000) StopDrag();
        }


        panel.Children.Add(new UiNode("seller-list-rule", UiNodeKind.Panel) { Placement = Fit.P(Width - Margin * 2, 1, Left: Margin, Top: listTop + listHeight + 12), Style = _frame, Pickable = false });
        var all = Candidates();
        int current = TraderIndex(all);
        string shown = current >= 0 ? all[current].Name : _cfg.Trader != 0 ? "(not in the world now)" : "No trader chosen";
        const float chooseWidth = 210, moneyWidth = 90;
        float nameWidth = Width - Margin * 2 - chooseWidth - btn - 12 - moneyWidth;
        panel.Children.Add(Rim("seller-trader-rim", nameWidth, 28, Margin, tradeTop, _input));
        panel.Children.Add(new UiNode("seller-trader", UiNodeKind.Label)
        {
            Placement = Fit.P(nameWidth, 28, Left: Margin, Top: tradeTop),
            Style = _field,
            Pickable = true,
            Tooltip = shown,
            Text = "  " + (shown.Length > MaxShown ? shown[..(MaxShown - 3)] + "..." : current < 0 && _cfg.Trader == 0 ? "No trader chosen" : shown),
            TextColour = current < 0 && _cfg.Trader == 0 ? new Vector4(0.467f, 0.467f, 0.467f, 1) : null,
        });
        if (current >= 0)
        {
            panel.Children.Add(new UiNode("seller-trader-money", UiNodeKind.Label)
            {
                Placement = Fit.P(moneyWidth - 8, 28, Left: Width - Margin - btn - chooseWidth - 6 - moneyWidth, Top: tradeTop),
                Style = _gold,
                Pickable = true,
                Tooltip = "c." + all[current].Money.ToString("N0", System.Globalization.CultureInfo.InvariantCulture),
                Text = "c." + Cats(all[current].Money),
            });
        }
        panel.Children.Add(Small("seller-trader-choose", "SELECT TRADER", _choose, "", Width - Margin - btn - chooseWidth - 6, tradeTop, chooseWidth));
        if (_cfg.Trader != 0) panel.Children.Add(Small("seller-trader-clear", "x", _clear, "", Width - Margin - btn, tradeTop, btn));

        const float buttonWidth = 140;
        float top = height - Margin - buttonHeight;
        panel.Children.Add(Button("seller-copy", "SET + COPY TO OTHER SELLERS", _copy, Margin, top, 310));
        panel.Children.Add(Button("seller-ok", "SET", _accept, Width - Margin - buttonWidth * 2 - 10, top, buttonWidth, BrassText));
        panel.Children.Add(Button("seller-no", "CANCEL", _cancel, Width - Margin - buttonWidth, top, buttonWidth));

        if (_dropOpen) panel.Children.Add(Rim("seller-dropdown-rim", Width - Margin * 2 - btn - 6, (DropRows + 1) * rowHeight + 8, Margin, boxTop + boxHeight + 4));
        if (_dropOpen) panel.Children.Add(Dropdown(boxTop + boxHeight + 4, Width - Margin * 2 - btn - 6, rowHeight));

        root.Children.Add(panel);
        return root;
    }

    /// <summary>
    /// A list entry's drag: a press picks it up, the pointer moving far enough makes it a drag that marks the entry it is over (and the list's top or
    /// bottom edge, which scrolls it), the release puts the entry where it is.
    /// </summary>
    void Drag(UiActionContext a)
    {
        if (!int.TryParse(a.Argument, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int from)
            || (uint)from >= (uint)_list.Count) return;

        _dragLast = Environment.TickCount64;
        switch (a.Kind)
        {
            case UiEventKind.Press:
                _dragFrom = from;
                _dragOver = -1;
                _dragEdge = 0;
                _dragMoved = false;
                _scrollAt = _dragLast;
                break;
            case UiEventKind.Drag:
                if (_dragFrom != from)
                {
                    _dragFrom = from;
                    _dragOver = -1;
                    _scrollAt = _dragLast;
                }

                if (!_dragMoved && System.Numerics.Vector2.Distance(a.Position, a.Start) > 6) _dragMoved = true;

                if (_dragMoved) Aim(a.Over);

                break;
            case UiEventKind.Release:
                if (_dragMoved && _dragFrom == from)
                {
                    Aim(a.Over);
                    if (_dragOver >= 0 && _dragOver != from && (uint)_dragOver < (uint)_list.Count)
                    {
                        string entry = _list[from];
                        _list.RemoveAt(from);
                        _list.Insert(_dragOver, entry);
                    }
                }

                StopDrag();
                break;
        }
    }

    /// <summary>
    /// Works out from the id of the node under the pointer which entry the dragged one is over, and whether the pointer is at an edge of the list.
    /// </summary>
    void Aim(string over)
    {
        _dragEdge = over == "seller-edge-up" ? -1 : over == "seller-edge-dn" ? 1 : 0;
        if (_dragEdge != 0) return;

        var m = System.Text.RegularExpressions.Regex.Match(over, @"^seller-(?:slot|grip|entry|tog|opt|up|dn|del)-(\d+)$");
        if (m.Success && int.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int at)
            && (uint)at < (uint)_list.Count) _dragOver = at;
    }

    /// <summary>
    /// Ends a drag.
    /// </summary>
    void StopDrag()
    {
        _dragFrom = _dragOver = -1;
        _dragEdge = 0;
        _dragMoved = false;
    }

    /// <summary>
    /// The list of item names under the box that match its text, drawn over the rest of the window.
    /// </summary>
    UiNode Dropdown(float top, float width, float rowHeight)
    {
        var box = new UiNode("seller-dropdown") { Placement = Fit.P(width, (DropRows + 1) * rowHeight + 8, Left: Margin, Top: top), Style = _field };
        if (_matches.Count == 0)
        {
            box.Children.Add(new UiNode("seller-none", UiNodeKind.Label)
            {
                Placement = Fit.P(width - 70, rowHeight, Left: 10, Top: 4),
                Style = _hint,
                Text = "No item matches. Enter still adds what you typed.",
            });
            box.Children.Add(Small("seller-drop-x", "x", _dropClose, "", width - 58, 6, 48));
            return box;
        }

        _dropAt = Math.Clamp(_dropAt, 0, Math.Max(0, _matches.Count - DropRows));
        for (int i = 0; i < DropRows && _dropAt + i < _matches.Count; i++)
        {
            int index = _dropAt + i;
            box.Children.Add(new UiNode("seller-choice-" + i, UiNodeKind.Button)
            {
                Placement = Fit.P(width - 8, rowHeight - 2, Left: 4, Top: 4 + i * rowHeight),
                Style = _choice,
                Text = "  " + MatchLabel(_matches[index]),
                Action = _item,
                Argument = index.ToString(System.Globalization.CultureInfo.InvariantCulture),
            });
        }

        float footer = 4 + DropRows * rowHeight;
        box.Children.Add(new UiNode("seller-drop-count", UiNodeKind.Label)
        {
            Placement = Fit.P(width - 200, rowHeight - 2, Left: 10, Top: footer),
            Style = _hint,
            Text = $"{_dropAt + 1}-{Math.Min(_dropAt + DropRows, _matches.Count)} of {_matches.Count}",
        });
        box.Children.Add(Small("seller-drop-x", "x", _dropClose, "", width - 166, footer + 2, 48));
        box.Children.Add(Small("seller-drop-prev", "<", _dropPrev, "", width - 110, footer + 2, 48));
        box.Children.Add(Small("seller-drop-next", ">", _dropNext, "", width - 56, footer + 2, 48));
        return box;
    }

    /// <summary>
    /// The game's colours (docs/meitou-ui/tokens.json): Main for text on plates, PaperLight for a heading or a chosen state, and the tint that takes
    /// the button skin to the 70% brightness the Meitou UI draws it at.
    /// </summary>
    static readonly Vector4 Main = new(0.686f, 0.651f, 0.545f, 1f), PaperLight = new(0.851f, 0.808f, 0.722f, 1f), Greyed = new(0.467f, 0.467f, 0.467f, 1f),
        ButtonTint = new(0.7f, 0.7f, 0.7f, 1f), DeadTint = new(0.4f, 0.4f, 0.4f, 1f);

    /// <summary>
    /// A window in the Meitou look: a flat dark plate with a faint 1 px rim, no frame and no title bar.
    /// </summary>
    UiNode Shell(string id, UiPlacement at)
    {
        if (_fx) return new UiNode(id) { Placement = at, Style = _fPanel };
        var node = new UiNode(id) { Placement = at, Style = _frame };
        node.Children.Add(new UiNode(id + "-fill", UiNodeKind.Panel) { Placement = Fit.P(new UiLength(-2, 1), new UiLength(-2, 1), Left: 1, Top: 1), Style = _fill, Pickable = false });
        return node;
    }

    /// <summary>
    /// A faint rim 1 px wide round a field, list or box, drawn before it.
    /// </summary>
    UiNode Rim(string id, float width, float height, float left, float top, string? style = null) =>
        new(id, UiNodeKind.Panel) { Placement = Fit.P(width + 2, height + 2, Left: left - 1, Top: top - 1), Style = style ?? _frame, Pickable = false };

    /// <summary>
    /// The window's title, in the game's window-title style (title case, light), with a hairline under it.
    /// </summary>
    void AddTitle(UiNode panel, string text)
    {
        if (_fx)
        {
            panel.Children.Add(new UiNode("seller-title-bar-rim", UiNodeKind.Panel) { Placement = Fit.P(Width - Margin * 2, 28, Left: Margin, Top: 12), Style = _fBarRim, Pickable = false });
            panel.Children.Add(new UiNode("seller-title-bar", UiNodeKind.Panel) { Placement = Fit.P(Width - Margin * 2 - 4, 24, Left: Margin + 2, Top: 14), Style = _fBar, Pickable = false });
            panel.Children.Add(new UiNode("seller-title", UiNodeKind.Label)
            {
                Placement = Fit.P(Width - Margin * 2 - 24, 24, Left: Margin + 12, Top: 14),
                Style = _fInk,
                Text = System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(text.ToLowerInvariant()),
                Pickable = false,
            });
            return;
        }
        // a name after the colon goes in a box of its own, cut with "..." when it is too long (the whole name shows on hover)
        int colon = text.IndexOf(": ", StringComparison.Ordinal);
        string head = colon >= 0 ? text[..(colon + 1)] : text, tail = colon >= 0 ? text[(colon + 2)..] : "";
        const float charWidth = 10, brandSpace = 180;
        float headWidth = colon >= 0 ? MathF.Max(head.Length * charWidth, Fit.TextWidth(System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(head.ToLowerInvariant()), 1.3f)) + 8 : Width - Margin * 2 - brandSpace;
        panel.Children.Add(new UiNode("seller-title", UiNodeKind.Label)
        {
            Placement = Fit.P(headWidth, 30, Left: Margin, Top: 12),
            Style = _title,
            Text = System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(head.ToLowerInvariant()),
            Pickable = false,
        });
        if (colon >= 0 && tail.Length > 0)
        {
            float boxLeft = Margin + headWidth, boxWidth = Width - Margin - brandSpace - 10 - boxLeft;
            int fit = Math.Max(4, (int)((boxWidth - 16) / charWidth));
            panel.Children.Add(Rim("seller-title-name-rim", boxWidth, 28, boxLeft, 13, _input));
            panel.Children.Add(new UiNode("seller-title-name", UiNodeKind.Label)
            {
                Placement = Fit.P(boxWidth, 28, Left: boxLeft, Top: 13),
                Style = _nameBox,
                Pickable = true,
                Tooltip = tail,
                Text = (tail.Length > fit ? tail[..(fit - 3)] + "..." : tail),
            });
        }
        panel.Children.Add(new UiNode("seller-title-rule", UiNodeKind.Panel) { Placement = Fit.P(Width - Margin * 2, 1, Left: Margin, Top: 44), Style = _frame, Pickable = false });
        // the mod's name, in brass spaced capitals at the right of the title row, with a brass rule and stud under it
        const float brandWidth = 170;
        panel.Children.Add(new UiNode("seller-brand", UiNodeKind.Label)
        {
            Placement = Fit.P(brandWidth, 30, Left: Width - Margin - brandWidth, Top: 12),
            Style = _brand,
            Text = "T R A D E J O B S",
            Pickable = false,
        });
        panel.Children.Add(new UiNode("seller-brand-rule", UiNodeKind.Panel) { Placement = Fit.P(brandWidth, 1, Left: Width - Margin - brandWidth, Top: 44), Style = _mark, Pickable = false });
        panel.Children.Add(new UiNode("seller-brand-stud", UiNodeKind.Panel) { Placement = Fit.P(5, 5, Left: Width - Margin - brandWidth - 2, Top: 42), Style = _mark, Pickable = false });
    }

    /// <summary>
    /// A small button of a list row: the game's button skin; ON reads light, OFF grey.
    /// </summary>
    UiNode Small(string id, string caption, string action, string argument, float left, float top, float width, string tooltip = "", bool tiny = false) =>
        new(id, UiNodeKind.Button)
        {
            Placement = Fit.P(width, 28, Left: left, Top: top),
            Style = tiny ? _tiny : _button,
            Text = caption.ToUpperInvariant(),
            TextColour = caption == "ON" ? PaperLight : caption == "OFF" ? Greyed : null,
            Tint = Flash(id) ? PressTint : (_fx ? Vector4.One : ButtonTint),
            Action = action,
            Argument = argument,
            Tooltip = tooltip,
        };

    /// <summary>
    /// A button of the window.
    /// </summary>
    UiNode Button(string id, string caption, string action, float left, float top, float width, Vector4? text = null) =>
        new(id, UiNodeKind.Button)
        {
            Placement = Fit.P(width, 36, Left: left, Top: top),
            Style = _button,
            Text = caption.ToUpperInvariant(),
            TextColour = text,
            Tint = Flash(id) ? PressTint : (_fx ? Vector4.One : ButtonTint),
            Action = action,
        };

    static readonly Vector4 BrassText = new(0.77f, 0.63f, 0.38f, 1);
}
