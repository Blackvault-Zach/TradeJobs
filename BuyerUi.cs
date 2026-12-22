using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui;
using Meitou.Modding;
using Meitou.Simulation;

namespace TradeJobs;

/// <summary>
/// The "Buyer item" button beside the jobs list of a character who has the buyer job, and its small window: a text box for the part of the item
/// name this buyer buys, SET (or Enter) sends <see cref="SetBuyItemCommand"/>; CANCEL, Esc or a click outside changes nothing. Host thread.
/// </summary>
public sealed class BuyerUi(ModContext context) : IUiExtension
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
    /// The buyer the last row button was built for (host thread).
    /// </summary>
    (CharacterId Who, string Name, ulong Lasting, Vector3 Where)? _target;

    const string Tooltip = "Buyer item: choose what this buyer buys from traders and stores: part of the item's name.";

    /// <summary>
    /// The character the window is open for; null while closed.
    /// </summary>
    (CharacterId Who, string Name)? _open;

    /// <summary>
    /// The lasting id of the character the window is open for, and the load it waits for: a window opened on a world publishes nothing of its own,
    /// so it asks for a fresh publish (<see cref="BuyRefreshCommand"/>) and shows nothing until the one of this world arrives.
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
        _loadFrom = TradeViews.Buy;
        _loadStamp = _loadFrom?.Stamp ?? 0;
        _pendingLoad = true;
        _list.Clear();
        _cfg = BuyerConfig.Default;
        _pick = CharacterId.None;
        _text = "";
        _dropOpen = false;
        _rules = false;
        _items = false;
        _entryAt = -1;
        _townAt = 0;
        _full = false;
        context.Enqueue(new BuyRefreshCommand { Tick = context.Tick });
    }

    /// <summary>
    /// The text in the box.
    /// </summary>
    string _text = "";

    /// <summary>
    /// The buyer's list so far, in priority order (the box's Enter adds to its end).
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
    /// The buyer's other settings (trader, nearest) while the window is open; its list is <see cref="_list"/>.
    /// </summary>
    BuyerConfig _cfg = BuyerConfig.Default;

    /// <summary>
    /// The trader picked in this window, still to be given a lasting id by the simulation.
    /// </summary>
    CharacterId _pick = CharacterId.None;

    /// <summary>
    /// Where the buyer stands, to sort the traders by distance.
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
    string _catch = "", _dropClose = "", _drop = "", _item = "", _dropPrev = "", _dropNext = "", _choice = "";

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
        var types = SellEntry.Types.Where(t => t.Text != SellEntry.AllText).Where(t => q.Length == 0 || t.Label.Contains(q, StringComparison.OrdinalIgnoreCase)).Select(t => t.Text);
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
        _cfg = BuyerConfig.Parse(saved);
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
    public string Id => TradeJobsMod.BuyUiId;

    /// <summary>
    /// The extension of the running game, for the native HUD's row button (host thread).
    /// </summary>
    public static BuyerUi? Current { get; private set; }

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
        _dim = registration.RegisterStyle("buyer-dim", new UiStyle { Background = new Vector4(0, 0, 0, 0.35f) });
        _panel = registration.RegisterStyle("buyer-panel", new UiStyle { Background = new Vector4(0.07f, 0.07f, 0.06f, 0.97f) });
        _title = registration.RegisterStyle("buyer-title", new UiStyle
        {
            Text = new Vector4(0.851f, 0.808f, 0.722f, 1),
            TextScale = 1.3f,
            TextAlign = "Left VCenter",
        });
        _gold = registration.RegisterStyle("buyer-gold", new UiStyle
        {
            Text = new Vector4(1f, 0.82f, 0.25f, 1),
            TextScale = 1.15f,
            TextAlign = "Right VCenter",
        });
        _hint = registration.RegisterStyle("buyer-hint", new UiStyle
        {
            Text = new Vector4(0.686f, 0.651f, 0.545f, 1),
            TextScale = 1.15f,
            TextAlign = "Left VCenter",
        });
        _redBox = registration.RegisterStyle("buyer-warn", new UiStyle { Background = new Vector4(0.80f, 0.22f, 0.14f, 0.30f) });
        _field = registration.RegisterStyle("buyer-field", new UiStyle { Background = new Vector4(0.05f, 0.04f, 0.035f, 1), Text = new Vector4(0.686f, 0.651f, 0.545f, 1), TextScale = 1.15f });
        _nameBox = registration.RegisterStyle("buyer-name-box", new UiStyle { Background = new Vector4(0.05f, 0.04f, 0.035f, 1), Text = new Vector4(0.851f, 0.808f, 0.722f, 1), TextScale = 1.15f, TextAlign = "Center VCenter" });
        _choice = registration.RegisterStyle("buyer-choice", new UiStyle
        {
            Background = new Vector4(0.05f, 0.04f, 0.035f, 1),
            Hover = new Vector4(0.15f, 0.125f, 0.10f, 1),
            Text = new Vector4(0.686f, 0.651f, 0.545f, 1),
            TextScale = 1.1f,
            TextAlign = "Left VCenter",
        });
        _button = registration.RegisterStyle("buyer-button", new UiStyle
        {
            Skin = "Kenshi_Button1Skin",
            Text = new Vector4(0.686f, 0.651f, 0.545f, 1),
            TextScale = 0.85f,
            TextAlign = "Center VCenter",
        });
        _danger = registration.RegisterStyle("buyer-danger", new UiStyle { Text = new Vector4(0.95f, 0.38f, 0.28f, 1), TextScale = 1.1f, TextAlign = "Left VCenter" });
        _dangerBand = registration.RegisterStyle("buyer-danger-band", new UiStyle { Background = new Vector4(0.36f, 0.06f, 0.05f, 0.85f) });
        _dangerEdge = registration.RegisterStyle("buyer-danger-edge", new UiStyle { Background = new Vector4(0.72f, 0.14f, 0.1f, 1) });
        _townRow = registration.RegisterStyle("buyer-town-row", new UiStyle
        {
            Background = new Vector4(0.115f, 0.098f, 0.08f, 1),
            Hover = new Vector4(0.2f, 0.17f, 0.12f, 1),
            Text = new Vector4(0.686f, 0.651f, 0.545f, 1),
            TextAlign = "Left VCenter",
        });
        _townPicked = registration.RegisterStyle("buyer-town-picked", new UiStyle
        {
            Background = new Vector4(0.30f, 0.235f, 0.13f, 1),
            Hover = new Vector4(0.34f, 0.27f, 0.15f, 1),
            Text = new Vector4(0.95f, 0.85f, 0.62f, 1),
            TextAlign = "Left VCenter",
        });
        _tiny = registration.RegisterStyle("buyer-tiny", new UiStyle
        {
            Skin = "Kenshi_Button1Skin",
            Text = new Vector4(0.686f, 0.651f, 0.545f, 1),
            TextScale = 0.7f,
            TextAlign = "Center VCenter",
        });
        _mini = registration.RegisterStyle("buyer-mini", new UiStyle
        {
            Skin = "Kenshi_Button1Skin",
            Text = new Vector4(0.686f, 0.651f, 0.545f, 1),
            TextAlign = "Center",
        });
        _frame = registration.RegisterStyle("buyer-frame", new UiStyle { Background = new Vector4(0.17f, 0.16f, 0.135f, 1) });
        _edge = registration.RegisterStyle("buyer-edge", new UiStyle { Background = new Vector4(0.77f, 0.63f, 0.38f, 0.16f) });
        _mark = registration.RegisterStyle("buyer-mark", new UiStyle { Background = new Vector4(0.77f, 0.63f, 0.38f, 1) });
        _brand = registration.RegisterStyle("buyer-brand", new UiStyle { Text = new Vector4(0.77f, 0.63f, 0.38f, 1), TextScale = 1.15f, TextAlign = "Right VCenter" });
        _fPanel = registration.RegisterStyle("buyer-f-panel", new UiStyle { Skin = "Kenshi_FloatingPanelSkin" });
        _fBar = registration.RegisterStyle("buyer-f-bar", new UiStyle { Background = new Vector4(0.80f, 0.74f, 0.60f, 1) });
        _fBarRim = registration.RegisterStyle("buyer-f-bar-rim", new UiStyle { Background = new Vector4(0.30f, 0.23f, 0.15f, 1) });
        _fInk = registration.RegisterStyle("buyer-f-ink", new UiStyle { Text = new Vector4(0.078f, 0.031f, 0.024f, 1), TextScale = 1.15f, TextAlign = "Left VCenter" });
        _fill = registration.RegisterStyle("buyer-fill", new UiStyle { Background = new Vector4(0.055f, 0.043f, 0.035f, 0.94f) });
        _input = registration.RegisterStyle("buyer-input", new UiStyle { Background = new Vector4(0.36f, 0.34f, 0.29f, 1) });
        _row = Reg(registration, "buyer-row", _ => OpenTarget());
        Current = this;
        _ui = registration;
        _dragAct = Reg(registration, "buyer-drag", Drag);
        context.Log("ui: registering the buyer item window and row buttons");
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

        _type = Reg(registration, "buyer-type", Typed);
        _del = Reg(registration, "buyer-del", a =>
        {
            if (int.TryParse(a.Argument, out int at) && (uint)at < (uint)_list.Count) {
                _list.RemoveAt(at);
                _full = false;
            }
        });
        _up = Reg(registration, "buyer-up", a => Move(a.Argument, -1));
        _down = Reg(registration, "buyer-down", a => Move(a.Argument, 1));
        _tog = Reg(registration, "buyer-toggle", a =>
        {
            if (int.TryParse(a.Argument, out int at) && (uint)at < (uint)_list.Count)
                _list[at] = _list[at][0] == Off ? _list[at][1..] : Off + _list[at];
        });
        _choose = Reg(registration, "buyer-trader-choose", _ => StartPicking());
        _clear = Reg(registration, "buyer-trader-clear", _ =>
        {
            _pick = CharacterId.None;
            _cfg = _cfg with { Trader = 0 };
        });
        _less = Reg(registration, "buyer-recheck-less", _ => StepRecheck(-1));
        _more = Reg(registration, "buyer-recheck-more", _ => StepRecheck(1));
        _tripLess = Reg(registration, "buyer-trip-less", _ => StepTrip(-1));
        _tripMore = Reg(registration, "buyer-trip-more", _ => StepTrip(1));
        _rulesOpen = Reg(registration, "buyer-rules-open", _ => _rules = true);
        _rulesBack = Reg(registration, "buyer-rules-back", _ => _rules = false);
        _itemsOpen = Reg(registration, "buyer-items-open", _ => _items = true);
        _waitOpen = Reg(registration, "buyer-wait-open", _ => _waits = true);
        _waitBack = Reg(registration, "buyer-wait-back", _ => _waits = false);
        for (int row = 0; row < WaitRows.Buyer.Length; row++)
        {
            int r = row;
            _waitOn[r] = Reg(registration, "buyer-wait-on-" + r, _ => _cfg = _cfg with { Waits = WaitRows.Buyer[r].SetOn(_cfg.Wait, !WaitRows.Buyer[r].On(_cfg.Wait)) });
            _waitLess[r] = Reg(registration, "buyer-wait-less-" + r, _ => _cfg = _cfg with { Waits = WaitRows.Buyer[r].Step?.Invoke(_cfg.Wait, -1) ?? _cfg.Waits });
            _waitMore[r] = Reg(registration, "buyer-wait-more-" + r, _ => _cfg = _cfg with { Waits = WaitRows.Buyer[r].Step?.Invoke(_cfg.Wait, 1) ?? _cfg.Waits });
        }
        _itemsBack = Reg(registration, "buyer-items-back", _ => _items = false);
        for (int kind = 0; kind < 4; kind++)
        {
            int k = kind;
            _gradeLess[k] = Reg(registration, "buyer-grade-less-" + k, _ => StepGeneral(k, -1));
            _gradeMore[k] = Reg(registration, "buyer-grade-more-" + k, _ => StepGeneral(k, 1));
            _gradeClear[k] = Reg(registration, "buyer-grade-clear-" + k, _ => SetGeneral(k, 0));
        }
        _tripOn = Reg(registration, "buyer-trip-on", _ => _cfg = _cfg with { TripOn = !_cfg.TripOn });
        _recOn = Reg(registration, "buyer-recheck-on", _ => _cfg = _cfg with { RecheckOn = !_cfg.RecheckOn });
        _maxOn = Reg(registration, "buyer-max-on", _ => _cfg = _cfg with { MaxTraders = _cfg.MaxTraders > 0 ? 0 : 3 });
        _maxLess = Reg(registration, "buyer-max-less", _ => StepMax(-1));
        _maxMore = Reg(registration, "buyer-max-more", _ => StepMax(1));
        _distOn = Reg(registration, "buyer-dist-on", _ => _cfg = _cfg with { MaxDistance = _cfg.MaxDistance > 0 ? 0 : 100000 });
        _distLess = Reg(registration, "buyer-dist-less", _ => StepDistance(-1));
        _distMore = Reg(registration, "buyer-dist-more", _ => StepDistance(1));
        _townChosen = Reg(registration, "buyer-town-chosen", _ =>
            _cfg = _cfg with { Town = _cfg.Town == BuyerConfig.ChosenTown ? "" : BuyerConfig.ChosenTown });
        _townPick = Reg(registration, "buyer-town-pick", a =>
        {
            var towns = Towns();
            if (int.TryParse(a.Argument, out int at) && (uint)at < (uint)towns.Count)
                _cfg = _cfg with { Town = _cfg.Town == towns[at].Id ? "" : towns[at].Id };
        });
        _townClear = Reg(registration, "buyer-town-clear", _ => _cfg = _cfg with { Town = "" });
        _townPrev = Reg(registration, "buyer-town-prev", _ => _townAt = Math.Max(0, _townAt - _townPage));
        _townNext = Reg(registration, "buyer-town-next", _ => _townAt += _townPage);
        _ovOn = Reg(registration, "buyer-over-on", _ => _cfg = _cfg with { Overflow = !_cfg.Overflow });
        _ovRangeOn = Reg(registration, "buyer-over-range-on", _ => _cfg = _cfg with { OverRange = _cfg.OverRange > 0 ? 0 : Overflow.DefaultRange });
        _ovLess = Reg(registration, "buyer-over-less", _ => StepOverflow(-1));
        _ovMore = Reg(registration, "buyer-over-more", _ => StepOverflow(1));
        _ovTown = Reg(registration, "buyer-over-town", _ => _cfg = _cfg with { OverTown = !_cfg.OverTown });
        _arrow = registration.RegisterStyle("buyer-arrow", new UiStyle { Background = new Vector4(0.686f, 0.651f, 0.545f, 1) });
        _listBox = registration.RegisterStyle("buyer-list-box", new UiStyle { Background = new Vector4(0.095f, 0.08f, 0.066f, 1) });
        _arrowOff = registration.RegisterStyle("buyer-arrow-off", new UiStyle { Background = new Vector4(0.27f, 0.27f, 0.27f, 1) });
        _buttonOff = registration.RegisterStyle("buyer-button-off", new UiStyle { Background = new Vector4(0.14f, 0.13f, 0.11f, 1) });
        _opts = Reg(registration, "buyer-options", a =>
        {
            if (int.TryParse(a.Argument, out int at) && (uint)at < (uint)_list.Count) _entryAt = at;
        });
        _optsBack = Reg(registration, "buyer-options-back", _ => _entryAt = -1);
        _keepLess = Reg(registration, "buyer-keep-less", _ => StepEntry(0, -1));
        _keepMore = Reg(registration, "buyer-keep-more", _ => StepEntry(0, 1));
        _keepClear = Reg(registration, "buyer-keep-clear", _ => SetKeep(0));
        _storeClear = Reg(registration, "buyer-store-clear", _ => SetStore(""));
        _lvlLess = Reg(registration, "buyer-level-less", _ => StepEntry(1, -1));
        _lvlMore = Reg(registration, "buyer-level-more", _ => StepEntry(1, 1));
        _lvlClear = Reg(registration, "buyer-level-clear", _ => StepEntry(1, int.MinValue));
        _goOn = Reg(registration, "buyer-go-on", _ => _cfg = _cfg with { KeepGoing = !_cfg.KeepGoing });
        _copy = Reg(registration, "buyer-copy", _ => Ask(true));
        _warnSet = Reg(registration, "buyer-warn-set", _ => Proceed());
        _warnBack = Reg(registration, "buyer-warn-back", _ => _warn = null);
        _warnTick = Reg(registration, "buyer-warn-tick", _ => _warnHide = !_warnHide);
        _neverType = Reg(registration, "buyer-never", a =>
        {
            if (a.Kind is UiEventKind.Text or UiEventKind.Submit) _never = a.Text;
        });
        _near = Reg(registration, "buyer-near", _ => _cfg = _cfg with { Nearest = !_cfg.Nearest });
        _nearby = Reg(registration, "buyer-nearby", _ => _cfg = _cfg with { Nearby = !_cfg.Nearby });
        _modOn = Reg(registration, "buyer-mod-on", _ => _cfg = _cfg with { Mod = _cfg.Mod == 0 ? 1 : 0 });
        _modFirst = Reg(registration, "buyer-mod-first", _ => { if (_cfg.Mod > 0) _cfg = _cfg with { Mod = _cfg.Mod == 2 ? 1 : 2 }; });
        _modOnly = Reg(registration, "buyer-mod-only", _ => { if (_cfg.Mod > 0) _cfg = _cfg with { Mod = _cfg.Mod == 3 ? 1 : 3 }; });
        _drop = Reg(registration, "buyer-drop", _ =>
        {
            _dropOpen = !_dropOpen;
            if (_dropOpen) Refilter();
        });
        _catch = registration.RegisterStyle("buyer-catch", new UiStyle { Background = new Vector4(0, 0, 0, 0) });
        _dropClose = Reg(registration, "buyer-drop-close", _ => _dropOpen = false);
        _item = Reg(registration, "buyer-item", a => ChooseItem(a.Argument));
        _dropPrev = Reg(registration, "buyer-drop-prev", _ => _dropAt = Math.Max(0, _dropAt - DropRows));
        _dropNext = Reg(registration, "buyer-drop-next", _ => _dropAt = Math.Min(Math.Max(0, _matches.Count - DropRows), _dropAt + DropRows));
        _cancelPick = Reg(registration, "buyer-pick-cancel", _ => _picking = false);
        _storeSelect = Reg(registration, "buyer-store-select", _ => StartPickingStore());
        _storeCancel = Reg(registration, "buyer-store-cancel", _ => _pickStore = false);
        _accept = Reg(registration, "buyer-accept", _ => Ask(false));
        _cancel = Reg(registration, "buyer-cancel", _ => Close());
        _statsToggle = Reg(registration, "tradejobs-stats-act-toggle", _ => StatsPanel.s_statsFolded = !StatsPanel.s_statsFolded);
        _statsOff = Reg(registration, "tradejobs-stats-act-off", _ => StatsPanel.s_statsAsk = true);
        _statsOffYes = Reg(registration, "tradejobs-stats-act-off-yes", _ =>
        {
            SalesSettings.Current.ShowStats = false;
            StatsPanel.s_statsAsk = false;
        });
        _statsOffNo = Reg(registration, "tradejobs-stats-act-off-no", _ => StatsPanel.s_statsAsk = false);
        // by default in the free space above the speed buttons, left of the information panel (an outpost's) that opens above the clock card
        registration.AddScreenControls(UiScreens.Hud, "SpeedButtonsPanel", UiAnchorPlacement.Above, NoteHud);
        registration.Contribute(UiSlots.Overlay, frame => FaithfulStats(frame), order: 40, mode: Meitou.Data.Ui.UiMode.Faithful);
        _statsDrag = Reg(registration, "tradejobs-stats-act-drag", StatsDrag);
        string control = registration.RegisterControl("buyer", Window);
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
        _pickStore = false;
        _warn = null;
        _waits = false;
    }

    /// <summary>
    /// A small button inside job row <paramref name="row"/> of the jobs list, left of its X, when that job is the buyer job of a player's character.
    /// </summary>
    UiNode? RowButton(UiScreenContext screen, int row)
    {
        Fit.Begin(screen.Frame);
        if (screen.Character is not { IsPlayer: true } who || row >= who.Jobs.Count || who.Jobs[row].Type != BuyJob.Type) return null;

        _target = (who.Id, who.Name, who.LastingId.Value, who.Position);
        return new UiNode("buyer-row-" + row, UiNodeKind.Button)
        {
            Placement = Fit.P(24, UiLength.Fill, Left: new UiLength(-60, 1)),
            Style = _mini,
            Text = "$",
            Tooltip = Tooltip,
            Action = _row,
        };
    }

    /// <summary>
    /// The storage panel's button: gives the buyer job here to the selected characters (host thread; reads the snapshot only).
    /// </summary>
    IEnumerable<UiBuildingAction> BuildingLines(UiBuildingContext panel)
    {
        if (!panel.Building.Owned || panel.Building.SiteId is not { } site || panel.Building.Record is not { } record
            || !TradeJobsMod.Storages.Contains(record))
        {
            // the selection moved to something that is no storage of the player's: say so, and any storage counts from now on
            if (_pickStore)
            {
                _pickIgnore.Clear();
                _pickWrong = true;
            }

            return [];
        }

        s_seen[site] = Environment.TickCount64;
        // SELECT STORAGE: the first storage clicked (not one that was already shown) is the entry's
        if (_pickStore && !_pickIgnore.Contains(site)) Picked(site);

        var lines = new List<UiBuildingAction>();
        int open = _entryAt;
        if ((uint)open < (uint)_list.Count)
        {
            string label = SellEntry.Parse(_list[open]).Label;
            lines.Add(new UiBuildingAction("Use for " + label, "The buyer's entry whose options are open puts the goods it buys in this storage.", () => SetStore(site)));
        }

        var who = panel.Snapshot.Characters.Where(c => c.IsPlayer && c.Selected).Select(c => c.Id).ToList();
        if (who.Count > 0)
            lines.Add(new UiBuildingAction("Assign buyer", "The selected characters take the Buyer job and buy goods from traders into this storage.",
                () => panel.Enqueue(new AssignBuyerCommand(who, site) { Tick = panel.Tick })));

        return lines;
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
    /// The shopkeepers, nearest to the buyer first.
    /// </summary>
    List<SalesSystem.TraderInfo> Candidates() =>
        [.. Usable().OrderBy(t => Vector3.DistanceSquared(t.Position, _where))];

    /// <summary>
    /// The traders the buyer may use: merchants of other mods only when the buyer is set to use them.
    /// </summary>
    IEnumerable<SalesSystem.TraderInfo> Usable() => (TradeViews.Buy?.Traders ?? []).Where(t => t.Kind == 0 || _cfg.Mod > 0);

    /// <summary>
    /// Whether the merchant switches show: Fiefdom is loaded and one of its merchants stands in the world (or the buyer already uses them).
    /// </summary>
    bool ModShown => _cfg.Mod > 0 || FiefdomBridge.Installed && (TradeViews.Buy?.Traders ?? []).Any(t => t.Kind != 0);

    /// <summary>
    /// The index in <paramref name="all"/> of the trader the buyer has now (the one picked here, else the saved one); -1 for none.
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
    string _choose = "", _clear = "", _cancelPick = "", _storeSelect = "", _storeCancel = "";

    /// <summary>
    /// Whether the window is hidden while the player clicks the storage the open entry's goods go to; the storage the panel showed when picking began
    /// (still selected, so not a click), and the last storage panel built with its time.
    /// </summary>
    bool _pickStore;

    readonly HashSet<string> _pickIgnore = [];

    /// <summary>
    /// Whether the last building clicked while picking was no storage the goods can go to.
    /// </summary>
    bool _pickWrong;

    /// <summary>
    /// The player's storages the building panel or a storage window showed, each with when it last did (the seller's storage window code adds to it).
    /// </summary>
    static readonly Dictionary<string, long> s_seen = [], s_windows = [];

    /// <summary>
    /// The left button while picking: held, where it went down, and when the last click in the world was.
    /// </summary>
    bool _held;
    Vector2 _heldAt;
    long _clickAt;

    /// <summary>
    /// Notes that a storage window shows <paramref name="site"/>: with the building panel hidden or replaced, it is the only sign of a click.
    /// </summary>
    internal static void StorageWindow(string site) => s_windows[site] = Environment.TickCount64;

    /// <summary>
    /// Takes <paramref name="site"/> as the open entry's storage and brings the window back.
    /// </summary>
    void Picked(string site)
    {
        if ((uint)_entryAt < (uint)_list.Count)
        {
            SetStore(site);
            context.Log($"ui: storage {site} picked for {SellEntry.Parse(_list[_entryAt]).Label}");
        }

        _pickStore = false;
    }

    /// <summary>
    /// Once a frame, and only while a storage is being picked: a click on the storage that was selected all along changes no selection, so it is
    /// told by where the pointer is; and a storage whose window opens after a click is picked also when no building panel shows.
    /// </summary>
    internal void PickFrame(ModFrame frame)
    {
        if (!_pickStore) return;

        long now = Environment.TickCount64;
        bool held = frame.Held(Meitou.Game.Host.Input.MouseButton.Left);
        if (held && !_held) _heldAt = frame.Pointer;
        bool click = !held && _held && Vector2.Distance(frame.Pointer, _heldAt) < 8;
        _held = held;
        if (click && _pickReady)
        {
            _clickAt = now;
            foreach (string site in _pickIgnore)
            {
                if (frame.Snapshot.Buildings.FirstOrDefault(b => b.Id == site) is { } storage && Under(frame, storage.Position)) _again = site;
            }
        }

        // the click was on the storage already selected, unless the panel has moved on to another by now (one standing beside it)
        if (_again.Length > 0 && now - _clickAt > 200)
        {
            string site = _again;
            _again = "";
            if (Shown(site, 100))
            {
                Picked(site);
                return;
            }
        }

        // one that is not shown any more was deselected: a click on it counts as on any other
        if (now - _pickAt > 700) _pickIgnore.RemoveWhere(s => !Shown(s, 400));

        // the press on the button that began this is over
        if (!held) _pickReady = true;
        if (now - _clickAt > 1500) return;

        foreach (var (site, at) in s_windows)
        {
            if (at < _clickAt || _pickIgnore.Contains(site)) continue;

            Picked(site);
            return;
        }
    }

    bool _pickReady;
    string _again = "";
    long _pickAt;

    /// <summary>
    /// Whether the building panel or a storage window showed <paramref name="site"/> within the last <paramref name="within"/> milliseconds.
    /// </summary>
    static bool Shown(string site, int within) =>
        Environment.TickCount64 - Math.Max(s_seen.GetValueOrDefault(site), s_windows.GetValueOrDefault(site)) <= within;

    /// <summary>
    /// Whether the pointer is on a storage standing at <paramref name="at"/>: its sight line passes the building's middle closely enough.
    /// </summary>
    static bool Under(ModFrame frame, Vector3 at)
    {
        if (frame.Ray(frame.Pointer) is not { } ray) return false;

        for (int up = 0; up <= 24; up += 8)
        {
            var to = at + new Vector3(0, up, 0) - ray.Origin;
            float along = Vector3.Dot(to, ray.Direction);
            if (along > 0 && (to - ray.Direction * along).Length() < 18) return true;
        }

        return false;
    }

    /// <summary>
    /// SELECT PER-ITEM STORAGE: hides the window until a storage is clicked in the world (or cancelled).
    /// </summary>
    void StartPickingStore()
    {
        long now = Environment.TickCount64;
        _pickIgnore.Clear();
        foreach (var (site, at) in s_seen.Concat(s_windows))
        {
            if (now - at < 600) _pickIgnore.Add(site);
        }

        s_seen.Clear();
        s_windows.Clear();
        _pickWrong = _pickReady = _held = false;
        _clickAt = 0;
        _again = "";
        _pickAt = now;
        _pickStore = true;
    }

    /// <summary>
    /// Steps the recheck time through its choices.
    /// </summary>
    void StepRecheck(int by)
    {
        var steps = BuyerConfig.RecheckSteps;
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
    string _statsToggle = "", _statsOff = "", _statsOffYes = "", _statsOffNo = "";

    string _statsDrag = "";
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
    /// The Never text while the window is open, and the registered actions of the options window, the copy button and the arrows' style.
    /// </summary>
    string _never = "";

    /// <summary>
    /// An item was refused because the list is full (shown in place of the hint until something changes).
    /// </summary>
    bool _full;

    /// <summary>
    /// The pop-up before SET: what could send the character off (null: not shown), whether SET + COPY asked for it, and its tick box.
    /// </summary>
    List<string>? _warn;
    bool _warnCopy, _warnHide;
    string _warnSet = "", _warnBack = "", _warnTick = "";

    string _goOn = "";

    string _neverType = "", _opts = "", _optsBack = "", _keepLess = "", _keepMore = "", _lvlLess = "", _lvlMore = "", _gold = "", _keepClear = "", _storeClear = "", _lvlClear = "", _itemsOpen = "", _itemsBack = "", _copy = "", _arrow = "", _listBox = "", _arrowOff = "", _buttonOff = "";

    /// <summary>
    /// The numbers the options step through: units to keep in the storage, and the highest weapon and armour grade bought (0: any grade).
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
        var steps = BuyerConfig.TraderSteps;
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
        var steps = BuyerConfig.DistanceSteps;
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
        float height = neverTop + 8 + buttonHeight + Margin;
        var panel = Shell("buyer-panel", Fit.P(Width, height, Left: new UiLength(-Width / 2, 0.5f), Top: new UiLength(-height / 2, 0.5f)));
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
        Row(0, "No trader chosen: use nearest that has it", null, _cfg.Nearby, _nearby, "", "", "Needs this ON, or a trader chosen below. With both missing the buyer does nothing.");
        Row(1, "Chosen trader closed or lacks it: use nearest", null, _cfg.Nearest, _near, "", "");
        Row(2, "Give up a trip longer than", _cfg.Trip.ToString("0.##", culture) + " h", _cfg.TripOn, _tripOn, _tripLess, _tripMore);
        Row(3, "Only traders within about", _cfg.MaxDistance > 0 ? (_cfg.MaxDistance / 100).ToString("0", culture) + " m" : "N m", _cfg.MaxDistance > 0, _distOn, _distLess, _distMore);
        Row(4, "Only traders in the chosen trader's town", null, _cfg.Town == BuyerConfig.ChosenTown, _townChosen, "", "");
        Row(5, "On a long trip, go on if the trader closes", null, _cfg.KeepGoing, _goOn, "", "");
        if (mod > 0)
        {
            Row(6, "Also use Fiefdom town merchants", null, _cfg.Mod > 0, _modOn, "", "");
            Row(7, "  Merchants first (before game shopkeepers)", null, _cfg.Mod == 2, _modFirst, "", "");
            Row(8, "  Only merchants", null, _cfg.Mod == 3, _modOnly, "", "");
        }

        string overRange = _cfg.OverRange > 0 ? (_cfg.OverRange / 100).ToString("0", culture) + " m" : "no limit";
        Row(6 + mod, "Storage full: use the next nearby storage", null, _cfg.Overflow, _ovOn, "", "");
        Row(7 + mod, "  Only storages within about", overRange, _cfg.Overflow && _cfg.OverRange > 0, _ovRangeOn, _ovLess, _ovMore);
        Row(8 + mod, "  Only storages in the same town or outpost", null, _cfg.Overflow && _cfg.OverTown, _ovTown, "", "");

        var towns = Towns();
        string picked = _cfg.Town.Length == 0 || _cfg.Town == BuyerConfig.ChosenTown ? "any" : towns.FirstOrDefault(t => t.Id == _cfg.Town).Name ?? _cfg.Town;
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
            Text = "  " + (_cfg.Town == BuyerConfig.ChosenTown ? "the chosen trader's" : picked),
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
        const float buttonWidth = 140;
        float top = height - Margin - buttonHeight;
        panel.Children.Add(Button("buyer-ok", "SET", _accept, Width - Margin - buttonWidth * 2 - 10, top, buttonWidth));
        panel.Children.Add(Button("buyer-back", "BACK", _rulesBack, Width - Margin - buttonWidth, top, buttonWidth));
        return panel;
    }

    /// <summary>
    /// Steps the trip limit through its choices.
    /// </summary>
    void StepTrip(int by)
    {
        var steps = BuyerConfig.TripSteps;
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
        context.Enqueue(new ClearBuyInspectedCommand() { Tick = context.Tick });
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
        if (_warn is not null && _warnHide) SalesSettings.Current.WarnRisky = false;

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
        var head = Fit.Wrap(noTraderOnly ? "THIS JOB WILL NOT TRADE ANYTHING." : "YOUR CHARACTER COULD RUN OFF AND BE KILLED.", room, 1.1f);
        float listTop = top0 + lineHeight * head.Count + 8, tickTop = listTop + wrapped.Sum(w => w.Count * lineHeight + 8) + 12;
        float height = tickTop + (noTraderOnly ? 0 : 36) + buttonHeight + Margin;
        var panel = Shell("buyer-panel", Fit.P(Width, height, Left: new UiLength(-Width / 2, 0.5f), Top: new UiLength(-height / 2, 0.5f)));
        // a red band behind the title and a red edge round the window: this is a danger, not a hint
        panel.Children.Add(new UiNode("buyer-warn-band", UiNodeKind.Panel) { Placement = Fit.P(new UiLength(-2, 1), 45, Left: 1, Top: 1), Style = _dangerBand, Pickable = false });
        panel.Children.Add(new UiNode("buyer-warn-edge-t", UiNodeKind.Panel) { Placement = Fit.P(UiLength.Fill, 2, Left: 0, Top: 0), Style = _dangerEdge, Pickable = false });
        panel.Children.Add(new UiNode("buyer-warn-edge-b", UiNodeKind.Panel) { Placement = Fit.P(UiLength.Fill, 2, Left: 0, Top: new UiLength(-2, 1)), Style = _dangerEdge, Pickable = false });
        panel.Children.Add(new UiNode("buyer-warn-edge-l", UiNodeKind.Panel) { Placement = Fit.P(2, UiLength.Fill, Left: 0, Top: 0), Style = _dangerEdge, Pickable = false });
        panel.Children.Add(new UiNode("buyer-warn-edge-r", UiNodeKind.Panel) { Placement = Fit.P(2, UiLength.Fill, Left: new UiLength(-2, 1), Top: 0), Style = _dangerEdge, Pickable = false });
        AddTitle(panel, noTraderOnly ? "WARNING: NO TRADER" : "DANGER: RISKY SETTINGS");
        panel.Children.Add(new UiNode("buyer-warn-head", UiNodeKind.Label)
        {
            Placement = Fit.P(Width - Margin * 2, lineHeight * head.Count, Left: Margin, Top: top0),
            Style = _danger,
            Text = string.Join("\n", head),
        });
        float lineTop = listTop;
        for (int i = 0; i < wrapped.Count; i++)
        {
            float tall = wrapped[i].Count * lineHeight;
            panel.Children.Add(new UiNode("buyer-warn-" + i, UiNodeKind.Label)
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
            panel.Children.Add(Rim("buyer-warn-rim", 28, 28, Margin, tickTop, _input));
            panel.Children.Add(Small("buyer-warn-tick", _warnHide ? "x" : "", _warnTick, "", Margin, tickTop, 28));
            panel.Children.Add(new UiNode("buyer-warn-tick-text", UiNodeKind.Label)
            {
                Placement = Fit.P(300, 28, Left: Margin + 38, Top: tickTop),
                Style = _hint,
                Text = "Don't show this again",
                Pickable = false,
            });
        }
        float buttonTop = height - Margin - buttonHeight;
        panel.Children.Add(Button("buyer-warn-back", "BACK", _warnBack, Width - Margin - 140 - 190 - 10, buttonTop, 140));
        panel.Children.Add(Button("buyer-warn-set", "SET ANYWAY", _warnSet, Width - Margin - 190, buttonTop, 190, new Vector4(0.95f, 0.38f, 0.28f, 1)));
        return panel;
    }

    /// <summary>
    /// Sends the window's settings and closes it.
    /// </summary>
    void Commit()
    {
        if (_open is not { } open) return;

        AddPending();
        context.Enqueue(new SetBuyItemCommand(open.Who, (_cfg with { List = string.Join(", ", _list) }).Serialize(), _pick.IsNone ? null : _pick) { Tick = context.Tick });
        Close();
    }

    /// <summary>
    /// SET and give the same list and settings to every other buyer (each keeps its own trader).
    /// </summary>
    void CopyToOthers()
    {
        if (_open is not { } open) return;

        AddPending();
        context.Enqueue(new BuyCopySettingsCommand(open.Who, (_cfg with { List = string.Join(", ", _list) }).Serialize()) { Tick = context.Tick });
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
    /// Sets the storage the entry whose window is open puts its goods in (empty: the storage of the buyer's job).
    /// </summary>
    void SetStore(string site)
    {
        if ((uint)_entryAt >= (uint)_list.Count) return;

        _list[_entryAt] = (SellEntry.Parse(_list[_entryAt]) with { Site = site }).Format();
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
        return kind switch { 0 => settings.MinWeapon, 1 => settings.MinArmour, 2 => settings.MinCrossbow, _ => settings.MinLimb };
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
            case 0: settings.MinWeapon = name; break;
            case 1: settings.MinArmour = name; break;
            case 2: settings.MinCrossbow = name; break;
            default: settings.MinLimb = name; break;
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
    /// The options window of one list entry: units to keep in the storage, and the lowest grade of this item bought (wins over the item settings).
    /// </summary>
    UiNode EntryPanel()
    {
        const float rowHeight = 36, buttonHeight = 36, top0 = 78;
        var e = SellEntry.Parse(_list[_entryAt]);
        var grades = e.Grades();
        float height = top0 + rowHeight * 4 + 66 + buttonHeight + Margin;
        var panel = Shell("buyer-panel", Fit.P(Width, height, Left: new UiLength(-Width / 2, 0.5f), Top: new UiLength(-height / 2, 0.5f)));
        AddTitle(panel, "OPTIONS: " + e.Label);
        StepRow(panel, "opt-keep", e.Keep > 0 ? $"Buy until the storage holds {e.Keep}" : "Buy until the storage is full", _keepLess, _keepMore, _keepClear, top0);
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
            string text = e.MaxGrade > 0 ? $"Buy {name} of at least {SellEntry.GradeName(grades, e.MaxGrade)}" : $"Buy {name} of any grade (item config)";
            StepRow(panel, "opt-level", text, _lvlLess, _lvlMore, _lvlClear, top0 + rowHeight);
        }

        const float storeBtn = 34;
        panel.Children.Add(new UiNode("opt-store", UiNodeKind.Label)
        {
            Placement = Fit.P(Width - Margin * 2 - storeBtn - 8, 28, Left: Margin, Top: top0 + rowHeight * 2),
            Style = _hint,
            Text = e.Site.Length > 0 ? "Goods go to storage " + e.Site.Split('-')[0] : "Goods go to the job's storage",
        });
        if (e.Site.Length > 0) panel.Children.Add(Small("opt-store-clear", "x", _storeClear, "", Width - Margin - storeBtn, top0 + rowHeight * 2, storeBtn));

        panel.Children.Add(Button("opt-store-pick", "SELECT PER-ITEM STORAGE", _storeSelect, Margin, top0 + rowHeight * 3 + 8, 290));
        panel.Children.Add(new UiNode("opt-hint-2", UiNodeKind.Label)
        {
            Placement = Fit.P(Width - Margin * 2, rowHeight - 2, Left: Margin, Top: top0 + rowHeight * 3 + 8 + 46),
            Style = _hint,
            Text = "The storage count only counts what is in the storage.",
        });
        panel.Children.Add(Button("buyer-back", "BACK", _optsBack, Width - Margin - 140, height - Margin - buttonHeight, 140));
        return panel;
    }

    /// <summary>
    /// The item settings view: the lowest grade bought of each kind of gear, for items that have no limit of their own (the mod's settings).
    /// </summary>
    UiNode ItemSettingsPanel()
    {
        const float rowHeight = 36, buttonHeight = 36, top0 = 78;
        float height = top0 + rowHeight * 5 + 20 + buttonHeight + Margin;
        var panel = Shell("buyer-panel", Fit.P(Width, height, Left: new UiLength(-Width / 2, 0.5f), Top: new UiLength(-height / 2, 0.5f)));
        AddTitle(panel, "ITEM CONFIGURATION (all buyers)");
        string[] kinds = ["weapons", "armour", "crossbows", "robotic limbs"];
        for (int k = 0; k < 4; k++)
        {
            int level = GeneralOf(k);
            string text = level > 0 ? $"Buy {kinds[k]} of at least {SellEntry.GradeName(GradesOfKind(k), level)}" : $"Buy {kinds[k]} of any grade";
            StepRow(panel, "gen-" + k, text, _gradeLess[k], _gradeMore[k], _gradeClear[k], top0 + rowHeight * k);
        }

        panel.Children.Add(new UiNode("gen-hint", UiNodeKind.Label)
        {
            Placement = Fit.P(Width - Margin * 2, rowHeight - 2, Left: Margin, Top: top0 + rowHeight * 4 + 8),
            Style = _hint,
            Text = "A limit set in an item's own ... options wins over these.",
        });
        panel.Children.Add(Button("buyer-back", "BACK", _itemsBack, Width - Margin - 140, height - Margin - buttonHeight, 140));
        return panel;
    }

    /// <summary>
    /// The wait view: each wait setting of every buyers with its on/off switch and its amount (the same settings as the mod's Settings screen).
    /// </summary>
    UiNode WaitPanel()
    {
        const float rowHeight = 36, btn = 34, onWidth = 56, valueWidth = 110, buttonHeight = 36, top0 = 78;
        var rows = WaitRows.Buyer;
        float height = top0 + rowHeight * rows.Length + 40 + buttonHeight + Margin;
        var panel = Shell("buyer-panel", Fit.P(Width, height, Left: new UiLength(-Width / 2, 0.5f), Top: new UiLength(-height / 2, 0.5f)));
        AddTitle(panel, "WAIT CONFIGURATION (this buyer)");
        float right = Width - Margin;
        float stepLeft = right - btn * 2 - 4, onLeft = stepLeft - 8 - onWidth, valueLeft = onLeft - 8 - valueWidth;
        var settings = _cfg.Wait;
        for (int i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            bool on = row.On(settings);
            float y = top0 + i * rowHeight;
            var grey = on ? (Vector4?)null : Greyed;
            panel.Children.Add(new UiNode("buyer-wait-label-" + i, UiNodeKind.Label)
            {
                Placement = Fit.P((row.Value is null ? onLeft : valueLeft) - Margin - 8, rowHeight - 2, Left: Margin, Top: y),
                Style = _hint,
                TextColour = grey,
                Text = row.Label,
            });
            if (row.Value is not null)
            {
                panel.Children.Add(Rim("buyer-wait-rim-" + i, valueWidth, 28, valueLeft, y, on ? _input : _frame));
                panel.Children.Add(new UiNode("buyer-wait-value-" + i, UiNodeKind.Label)
                {
                    Placement = Fit.P(valueWidth, 28, Left: valueLeft, Top: y),
                    Style = _field,
                    TextColour = grey,
                    Text = "  " + row.Value(settings),
                    Pickable = false,
                });
            }

            panel.Children.Add(Small("buyer-wait-on-" + i, on ? "ON" : "OFF", _waitOn[i], "", onLeft, y, onWidth));
            if (row.Step is null) continue;

            panel.Children.Add(Small("buyer-wait-less-" + i, "<", _waitLess[i], "", stepLeft, y, btn));
            panel.Children.Add(Small("buyer-wait-more-" + i, ">", _waitMore[i], "", right - btn, y, btn));
        }

        panel.Children.Add(new UiNode("buyer-wait-hint", UiNodeKind.Label)
        {
            Placement = Fit.P(Width - Margin * 2, rowHeight - 2, Left: Margin, Top: top0 + rowHeight * rows.Length + 8),
            Style = _hint,
            Text = "A job that waits pauses, so the character can do other work. SET applies it.",
        });
        panel.Children.Add(Button("buyer-wait-back", "BACK", _waitBack, Width - Margin - 140, height - Margin - buttonHeight, 140));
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
    /// Where the faithful HUD's speed buttons are and whom it shows (the selected character), as its last build saw them; the panel is an overlay
    /// (its drag is the overlay's) placed against that.
    /// </summary>
    static UiRect s_hudAnchor;
    static CharacterSnapshot? s_hudChar;
    static long s_hudAt;

    /// <summary>
    /// Notes the speed buttons' place and the HUD's character; builds nothing.
    /// </summary>
    static UiNode? NoteHud(UiScreenContext screen)
    {
        TradeViews.Feed(screen.Snapshot);
        s_hudAnchor = screen.Anchor;
        s_hudChar = screen.Character;
        s_hudAt = Environment.TickCount64;
        return null;
    }

    /// <summary>
    /// The trade stats panel of the faithful HUD, for the selected character when it has the buyer or seller job: what it is doing, where it is going
    /// and what it has bought or sold. By default in the upper right corner; the title bar drags it (the place is kept in the settings).
    /// </summary>
    UiNode FaithfulStats(UiFrameContext frame)
    {
        Fit.Begin(frame);
        var none = new UiNode("tradejobs-stats-none") { Visible = false };
        if (Environment.TickCount64 - s_hudAt > 600 || !StatsPanel.StatsWanted(s_hudChar) || s_hudChar is not { } who) return none;

        _fx = true;
        var view = frame.Viewport;
        var settings = SalesSettings.Current;
        var panel = FaithfulPanel(who, (w, h) => Fit.P(w, h,
            // by default in the upper right corner, below the feedback button
            Left: Math.Clamp(view.Width - w - 16 + (float)settings.StatsX, 0, Math.Max(0, view.Width - w)),
            Top: Math.Clamp(190 + (float)settings.StatsY, 0, Math.Max(0, view.Height / Fit.K - h))));
        if (panel is null) return none;

        var root = new UiNode("tradejobs-stats-root") { Pickable = false, Animated = true };
        root.Children.Add(panel);
        return root;
    }

    readonly bool _docksAdded = StatsPanel.AddDocks(context);

    UiNode? FaithfulPanel(CharacterSnapshot who, Func<float, float, UiPlacement> place)
    {
        if (!SalesSettings.Current.ShowStats) return null;

        bool buyer = who.Jobs.Any(j => j.Type == BuyJob.Type);
        if (!buyer && !who.Jobs.Any(j => j.Type == SellJob.Type)) return null;

        var stats = (buyer ? TradeViews.Buy?.Stats : TradeViews.Sell?.Stats)?.GetValueOrDefault(who.LastingId.Value) ?? default;
        var number = System.Globalization.CultureInfo.InvariantCulture;
        string[][] rows =
        [
            ["Current goal", stats.Goal ?? "-"],
            ["Trader target", stats.Trader ?? "-"],
            ["Distance to trade", stats.Distance ?? "-"],
            ["Travel time (estimate)", stats.Eta ?? "-"],
            [buyer ? "Cats spent" : "Cats made", stats.Cats.ToString("N0", number)],
            [buyer ? "Items bought" : "Items sold", stats.Items.ToString("N0", number)],
        ];
        const float width = 460, rowHeight = 24, labelWidth = 170, head = 38, pad = 10;
        // the goal or the reason it stopped goes on as many lines as it needs (four at most, the whole text on hover), inside the panel
        var goalLines = Fit.Wrap(rows[0][1], width - pad * 2 - labelWidth - 14, 1.15f);
        bool goalCut = goalLines.Count > 4;
        if (goalCut) goalLines = [.. goalLines.Take(3), goalLines[3].TrimEnd('.', ',', ' ') + "..."];
        float goalHeight = MathF.Max(46, goalLines.Count * Fit.LineHeight(1.15f) + 6);
        if (StatsPanel.s_statsFolded && !StatsPanel.s_statsAsk)
        {
            // folded: just a small button that opens it again
            var tab = place(170, 28);
            return Small("tradejobs-stats-toggle", "TRADEJOBS: SHOW", _statsToggle, "", 0, 0, 170, "Opens the trade stats panel again.", place: tab);
        }

        float height = StatsPanel.s_statsAsk ? head + 96 : head + goalHeight + (rows.Length - 1) * rowHeight + pad;
        var panel = Shell("tradejobs-stats", place(width, height));
        panel.Children.Add(new UiNode("tradejobs-stats-title", UiNodeKind.Label)
        {
            Placement = Fit.P(width - 190, 30, Left: pad, Top: 4),
            Style = _hint,
            TextColour = new Vector4(0.95f, 0.85f, 0.35f, 1f),
            Text = "TradeJobs: " + who.Name,
            Pickable = false,
        });
        // the title bar moves the panel
        panel.Children.Add(new UiNode("tradejobs-stats-grip", UiNodeKind.Button)
        {
            Placement = Fit.P(width - 190, 30, Left: pad, Top: 4),
            Style = _catch,
            Action = _statsDrag,
            Pointer = UiPointerEvents.Release | UiPointerEvents.Drag,
            Tooltip = "Drag to move the panel.",
        });
        if (StatsPanel.s_statsAsk)
        {
            panel.Children.Add(new UiNode("tradejobs-stats-ask", UiNodeKind.Label)
            {
                Placement = Fit.P(width - pad * 2, 44, Left: pad, Top: head + 2),
                Style = _hint,
                Text = "If you disable this you can re-enable it later in the settings.",
                Pickable = false,
            });
            panel.Children.Add(Small("tradejobs-stats-yes", "DISABLE", _statsOffYes, "", pad, head + 56, 120));
            panel.Children.Add(Small("tradejobs-stats-no", "CANCEL", _statsOffNo, "", width - pad - 120, head + 56, 120));
            return panel;
        }

        panel.Children.Add(Small("tradejobs-stats-toggle", "HIDE", _statsToggle, "", width - pad - 56 - 8 - 70, 5, 70, "Folds the panel to its title bar, or opens it again."));
        panel.Children.Add(Small("tradejobs-stats-off", "OFF", _statsOff, "", width - pad - 56, 5, 56, "Switches this panel off. It can be switched on again in the mod's Settings."));
        float y = head;
        for (int i = 0; i < rows.Length; i++)
        {
            float h = i == 0 ? goalHeight : rowHeight;
            panel.Children.Add(new UiNode("tradejobs-stats-label-" + i, UiNodeKind.Label)
            {
                Placement = Fit.P(labelWidth, rowHeight, Left: pad, Top: y),
                Style = _hint,
                Text = rows[i][0],
                Pickable = false,
            });
            panel.Children.Add(new UiNode("tradejobs-stats-value-" + i, UiNodeKind.Label)
            {
                Placement = Fit.P(width - pad * 2 - labelWidth - 6, h, Left: pad + labelWidth + 6, Top: y),
                Style = _hint,
                TextColour = i == 0 && StatsPanel.Halt(rows[i][1]) is { } halted ? halted.Colour : new Vector4(0.851f, 0.808f, 0.722f, 1f),
                Text = i == 0 ? string.Join("\n", goalLines) : rows[i][1],
                Tooltip = i == 0 && goalCut ? rows[0][1] : "",
                Pickable = i == 0 && goalCut,
            });
            if (i == 0 && StatsPanel.Halt(rows[0][1]) is { } stopped)
            {
                panel.Children.Add(new UiNode("tradejobs-stats-stopped", UiNodeKind.Label)
                {
                    Placement = Fit.P(labelWidth, 20, Left: pad, Top: y + 20),
                    Style = _tiny,
                    TextColour = stopped.Colour,
                    Text = stopped.Tag,
                    Pickable = false,
                });
            }

            y += h;
        }

        return panel;
    }

    /// <summary>
    /// Moves the stats panel with the pointer while its title bar is held; the place is kept in the settings.
    /// </summary>
    static void StatsDrag(UiActionContext a)
    {
        var settings = SalesSettings.Current;
        switch (a.Kind)
        {
            case UiEventKind.Press:
                StatsPanel.s_statsFrom = a.Position;
                break;
            case UiEventKind.Drag:
                settings.StatsX += a.Position.X - StatsPanel.s_statsFrom.X;
                settings.StatsY += a.Position.Y - StatsPanel.s_statsFrom.Y;
                StatsPanel.s_statsFrom = a.Position;
                break;
        }
    }

    /// <summary>
    /// The window this frame.
    /// </summary>
    UiNode Window(UiFrameContext frame)
    {
        Fit.Begin(frame);
        _fx = frame.Mode == Meitou.Data.Ui.UiMode.Faithful;
        if (_open is not { } open) return new UiNode("buyer") { Visible = false };

        if (_pendingLoad)
        {
            var now = TradeViews.Buy;
            TradeViews.Note("buyerwait", "diag: buyer window waiting: view " + (now is null ? "null" : "stamp " + now.Stamp + " from " + _loadStamp));
            if (now is null || now.Stamp == 0 || (_loadFrom is not null && now.Epoch == _loadFrom.Epoch && now.Stamp == _loadStamp)) return new UiNode("buyer") { Visible = false };

            Load(now.Items.GetValueOrDefault(_openLasting) ?? SalesSettings.Current.BuyItemText);
            _pendingLoad = false;
            _focus = true;
        }

        var root = new UiNode("buyer") { Pickable = false, Layer = UiOverlayLayer.Popup, Animated = (_dragFrom >= 0 && _dragMoved) || Environment.TickCount64 - _flashAt < FlashMs + 60 };
        if (_pickStore)
        {
            string ask = _pickWrong ? "Not a storage of yours. Click an item storage." : "Click the storage this item goes to.";
            float textWidth = MathF.Max(410, Fit.TextWidth(ask, 1.3f) + 12), barWidth = textWidth + 14 + 8 + 110 + 14;
            var bar = Shell("buyer-pick", Fit.P(barWidth, 44, Left: new UiLength(-barWidth / 2, 0.5f), Top: 60));
            bar.Children.Add(new UiNode("buyer-pick-text", UiNodeKind.Label)
            {
                Placement = Fit.P(textWidth, 44, Left: 14, Top: 0),
                Style = _title,
                Text = ask,
            });
            bar.Children.Add(Button("buyer-store-cancel", "CANCEL", _storeCancel, 14 + textWidth + 8, 7, 110));
            root.Children.Add(bar);
            return root;
        }

        if (_picking)
        {
            if (TradeViews.Inspected(TradeViews.Buy) is { } clicked)
            {
                _pick = clicked;
                _cfg = _cfg with { Trader = TradeViews.Buy!.Traders.FirstOrDefault(t => t.Id == clicked).Lasting };
                _picking = false;
            }
            else
            {
                var bar = Shell("buyer-pick", Fit.P(520, 44, Left: new UiLength(-260, 0.5f), Top: 60));
                bar.Children.Add(new UiNode("buyer-pick-text", UiNodeKind.Label)
                {
                    Placement = Fit.P(400, 44, Left: 14, Top: 0),
                    Style = _title,
                    Text = "Click the trader to buy from.",
                });
                bar.Children.Add(Button("buyer-pick-cancel", "CANCEL", _cancelPick, 396, 7, 110));
                root.Children.Add(bar);
                return root;
            }
        }

        root.Children.Add(new UiNode("buyer-backdrop", UiNodeKind.Button) { Style = _dim, Action = _cancel });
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
        var panel = Shell("buyer-panel", placement);
        // behind everything else: a click on empty window space closes the dropdown
        if (_dropOpen) panel.Children.Add(new UiNode("buyer-catch", UiNodeKind.Button) { Placement = Fit.P(Width, height, Left: 0, Top: 0), Style = _catch, Action = _dropClose });
        AddTitle(panel, "ITEMS TO BUY: " + open.Name);
        // the two settings windows, small, at the right of the row under the title; the list-full note (when it applies) at the left
        if (_full)
            panel.Children.Add(new UiNode("buyer-hint", UiNodeKind.Label)
            {
                Placement = Fit.P(Width - Margin * 2 - 400, 28, Left: Margin, Top: 54),
                Style = _hint,
                Text = $"The list is full: {MaxEntries} items at most.",
            });
        panel.Children.Add(Small("buyer-wait-open", "WAIT CONFIG", _waitOpen, "", Margin, 54, 150, "When buyers wait before they set out: item count, load value, how full the storage is."));
        panel.Children.Add(Small("buyer-items-open", "ITEM CONFIG", _itemsOpen, "", Width - Margin - 334, 54, 150, "General configuration for all items. An item's own options (...) take priority over these."));
        panel.Children.Add(Small("buyer-rules-open", "TRADER CONFIG", _rulesOpen, "", Width - Margin - 176, 54, 176, "The rules for which traders this character uses."));
        panel.Children.Add(Rim("buyer-box-rim", Width - Margin * 2 - btn - 6, boxHeight, Margin, boxTop, _input));
        panel.Children.Add(new UiNode("buyer-box", UiNodeKind.TextBox)
        {
            Placement = Fit.P(Width - Margin * 2 - btn - 6, boxHeight, Left: Margin, Top: boxTop),
            Style = _field,
            Text = _text,
            MaxLength = SetBuyItemCommand.MaxLength,
            Action = _type,
            Focus = _focus,
        });
        if (_text.Length == 0)
        {
            panel.Children.Add(new UiNode("buyer-box-hint", UiNodeKind.Label)
            {
                Placement = Fit.P(240, boxHeight, Left: Margin + 8, Top: boxTop),
                Style = _hint,
                TextColour = new Vector4(0.467f, 0.467f, 0.467f, 1f),
                Text = "Search...",
                Pickable = false,
            });
        }
        panel.Children.Add(Arrow("buyer-drop", _dropOpen, _drop, "", Width - Margin - btn, boxTop + 4, btn));
        _focus = false;
        float rowWidth = Width - Margin * 2 - scrollWidth - 8;
        panel.Children.Add(Rim("buyer-list-rim", Width - Margin * 2, listHeight, Margin, listTop));
        var box = new UiNode("buyer-list", UiNodeKind.ScrollView)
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
            var row = new UiNode("buyer-row-" + i) { Placement = Fit.P(rowWidth, rowHeight), Pickable = false };
            // behind the row's controls: while dragging it is what the pointer is over between them
            row.Children.Add(new UiNode("buyer-slot-" + i, UiNodeKind.Panel) { Placement = UiPlacement.Fill, Style = _catch, Pickable = _dragMoved });
            const float y = 4, toggleWidth = 60;
            float right = rowWidth - 4;
            var entryGrades = entry.MaxGrade > 0 ? entry.Grades() : null;
            string custom = entry.Keep > 0 || entryGrades is not null || entry.Site.Length > 0
                ? (entry.Site.Length > 0 ? $"This item is being stocked in storage {entry.Site.Split('-')[0]}. " : "") + "Custom settings enabled: " + string.Join(", ", new[] { entry.Keep > 0 ? $"until {entry.Keep}" : null, entryGrades is not null ? $"at least {SellEntry.GradeName(entryGrades, entry.MaxGrade)}" : null, entry.Site.Length > 0 ? "own storage " + entry.Site.Split('-')[0] : null }.OfType<string>())
                    + ". They take priority over the general item configuration."
                : "Options of this item. They take priority over the general item configuration.";
            row.Children.Add(new UiNode("buyer-entry-" + i, UiNodeKind.Label)
            {
                Placement = Fit.P(right - btn * 4 - toggleWidth - 28, 28, Left: 8, Top: y),
                Style = _hint,
                Text = (i + 1) + ".  " + entry.Label + (entry.Site.Length > 0 ? "   ! to storage " + entry.Site.Split('-')[0] : ""),
                TextColour = off || (_dragMoved && i == _dragFrom) ? Greyed : null,
            });
            // the grip: the entry's name is where it is picked up and dragged
            row.Children.Add(new UiNode("buyer-grip-" + i, UiNodeKind.Button)
            {
                Placement = Fit.P(right - btn * 4 - toggleWidth - 28, 28, Left: 8, Top: y),
                Style = _catch,
                Action = _dragAct,
                Argument = i.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Pointer = UiPointerEvents.Release | UiPointerEvents.Drag,
                Tooltip = (entry.Site.Length > 0 ? $"This item is being stocked in storage {entry.Site.Split('-')[0]}. " : "") + "Drag to move it in the list.",
            });
            string at = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            row.Children.Add(Small("buyer-tog-" + i, off ? "OFF" : "ON", _tog, at, right - btn * 4 - toggleWidth - 20, y, toggleWidth));
            row.Children.Add(Small("buyer-opt-" + i, "...", _opts, at, right - btn * 4 - 12, y, btn, custom));
            row.Children.Add(Arrow("buyer-up-" + i, true, _up, at, right - btn * 3 - 8, y, btn, i > 0));
            row.Children.Add(Arrow("buyer-dn-" + i, false, _down, at, right - btn * 2 - 4, y, btn, i < _list.Count - 1));
            row.Children.Add(Small("buyer-del-" + i, "x", _del, at, right - btn, y, btn));
            if (_dragMoved && _dragFrom >= 0 && i == _dragOver && i != _dragFrom)
            {
                // the edge the dragged entry would go over: the top one when it comes from below, the bottom one when it comes from above
                row.Children.Add(new UiNode("buyer-over-wash-" + i, UiNodeKind.Panel) { Placement = UiPlacement.Fill, Style = _edge, Pickable = false });
                row.Children.Add(new UiNode("buyer-over-bar-" + i, UiNodeKind.Panel)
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
            float offset = _ui?.ScrollOffset("buyer-list") ?? 0;
            if (_dragEdge != 0 && _ui is not null)
            {
                offset = Math.Clamp(offset + _dragEdge * DragScrollSpeed * dt, 0, maxScroll);
                _ui.ScrollTo("buyer-list", offset);
            }

            const float zone = 14;
            if (offset > 0.5f)
                panel.Children.Add(new UiNode("buyer-edge-up", UiNodeKind.Panel) { Placement = Fit.P(Width - Margin * 2 - scrollWidth, zone, Left: Margin, Top: listTop), Style = _dragEdge < 0 ? _edge : _catch });
            if (offset < maxScroll - 0.5f)
                panel.Children.Add(new UiNode("buyer-edge-dn", UiNodeKind.Panel) { Placement = Fit.P(Width - Margin * 2 - scrollWidth, zone, Left: Margin, Top: listTop + listHeight - zone), Style = _dragEdge > 0 ? _edge : _catch });
            if (now - _dragLast > 30000) StopDrag();
        }


        panel.Children.Add(new UiNode("buyer-list-rule", UiNodeKind.Panel) { Placement = Fit.P(Width - Margin * 2, 1, Left: Margin, Top: listTop + listHeight + 12), Style = _frame, Pickable = false });
        var all = Candidates();
        int current = TraderIndex(all);
        string shown = current >= 0 ? all[current].Name : _cfg.Trader != 0 ? "(not in the world now)" : "No trader chosen";
        const float chooseWidth = 210;
        float nameWidth = Width - Margin * 2 - chooseWidth - btn - 12;
        panel.Children.Add(Rim("buyer-trader-rim", nameWidth, 28, Margin, tradeTop, _input));
        panel.Children.Add(new UiNode("buyer-trader", UiNodeKind.Label)
        {
            Placement = Fit.P(nameWidth, 28, Left: Margin, Top: tradeTop),
            Style = _field,
            Pickable = true,
            Tooltip = shown,
            Text = "  " + (shown.Length > MaxShown ? shown[..(MaxShown - 3)] + "..." : current < 0 && _cfg.Trader == 0 ? "No trader chosen" : shown),
            TextColour = current < 0 && _cfg.Trader == 0 ? new Vector4(0.467f, 0.467f, 0.467f, 1) : null,
        });
        panel.Children.Add(Small("buyer-trader-choose", "SELECT TRADER", _choose, "", Width - Margin - btn - chooseWidth - 6, tradeTop, chooseWidth));
        if (_cfg.Trader != 0) panel.Children.Add(Small("buyer-trader-clear", "x", _clear, "", Width - Margin - btn, tradeTop, btn));

        const float buttonWidth = 140;
        float top = height - Margin - buttonHeight;
        panel.Children.Add(Button("buyer-copy", "SET + COPY TO OTHER BUYERS", _copy, Margin, top, 310));
        panel.Children.Add(Button("buyer-ok", "SET", _accept, Width - Margin - buttonWidth * 2 - 10, top, buttonWidth, BrassText));
        panel.Children.Add(Button("buyer-no", "CANCEL", _cancel, Width - Margin - buttonWidth, top, buttonWidth));

        if (_dropOpen) panel.Children.Add(Rim("buyer-dropdown-rim", Width - Margin * 2 - btn - 6, (DropRows + 1) * rowHeight + 8, Margin, boxTop + boxHeight + 4));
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
        _dragEdge = over == "buyer-edge-up" ? -1 : over == "buyer-edge-dn" ? 1 : 0;
        if (_dragEdge != 0) return;

        var m = System.Text.RegularExpressions.Regex.Match(over, @"^buyer-(?:slot|grip|entry|tog|opt|up|dn|del)-(\d+)$");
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
        var box = new UiNode("buyer-dropdown") { Placement = Fit.P(width, (DropRows + 1) * rowHeight + 8, Left: Margin, Top: top), Style = _field };
        if (_matches.Count == 0)
        {
            box.Children.Add(new UiNode("buyer-none", UiNodeKind.Label)
            {
                Placement = Fit.P(width - 70, rowHeight, Left: 10, Top: 4),
                Style = _hint,
                Text = "No item matches. Enter still adds what you typed.",
            });
            box.Children.Add(Small("buyer-drop-x", "x", _dropClose, "", width - 58, 6, 48));
            return box;
        }

        _dropAt = Math.Clamp(_dropAt, 0, Math.Max(0, _matches.Count - DropRows));
        for (int i = 0; i < DropRows && _dropAt + i < _matches.Count; i++)
        {
            int index = _dropAt + i;
            box.Children.Add(new UiNode("buyer-choice-" + i, UiNodeKind.Button)
            {
                Placement = Fit.P(width - 8, rowHeight - 2, Left: 4, Top: 4 + i * rowHeight),
                Style = _choice,
                Text = "  " + MatchLabel(_matches[index]),
                Action = _item,
                Argument = index.ToString(System.Globalization.CultureInfo.InvariantCulture),
            });
        }

        float footer = 4 + DropRows * rowHeight;
        box.Children.Add(new UiNode("buyer-drop-count", UiNodeKind.Label)
        {
            Placement = Fit.P(width - 200, rowHeight - 2, Left: 10, Top: footer),
            Style = _hint,
            Text = $"{_dropAt + 1}-{Math.Min(_dropAt + DropRows, _matches.Count)} of {_matches.Count}",
        });
        box.Children.Add(Small("buyer-drop-x", "x", _dropClose, "", width - 166, footer + 2, 48));
        box.Children.Add(Small("buyer-drop-prev", "<", _dropPrev, "", width - 110, footer + 2, 48));
        box.Children.Add(Small("buyer-drop-next", ">", _dropNext, "", width - 56, footer + 2, 48));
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
            panel.Children.Add(new UiNode("buyer-title-bar-rim", UiNodeKind.Panel) { Placement = Fit.P(Width - Margin * 2, 28, Left: Margin, Top: 12), Style = _fBarRim, Pickable = false });
            panel.Children.Add(new UiNode("buyer-title-bar", UiNodeKind.Panel) { Placement = Fit.P(Width - Margin * 2 - 4, 24, Left: Margin + 2, Top: 14), Style = _fBar, Pickable = false });
            panel.Children.Add(new UiNode("buyer-title", UiNodeKind.Label)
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
        panel.Children.Add(new UiNode("buyer-title", UiNodeKind.Label)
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
            panel.Children.Add(Rim("buyer-title-name-rim", boxWidth, 28, boxLeft, 13, _input));
            panel.Children.Add(new UiNode("buyer-title-name", UiNodeKind.Label)
            {
                Placement = Fit.P(boxWidth, 28, Left: boxLeft, Top: 13),
                Style = _nameBox,
                Pickable = true,
                Tooltip = tail,
                Text = (tail.Length > fit ? tail[..(fit - 3)] + "..." : tail),
            });
        }
        panel.Children.Add(new UiNode("buyer-title-rule", UiNodeKind.Panel) { Placement = Fit.P(Width - Margin * 2, 1, Left: Margin, Top: 44), Style = _frame, Pickable = false });
        // the mod's name, in brass spaced capitals at the right of the title row, with a brass rule and stud under it
        const float brandWidth = 170;
        panel.Children.Add(new UiNode("buyer-brand", UiNodeKind.Label)
        {
            Placement = Fit.P(brandWidth, 30, Left: Width - Margin - brandWidth, Top: 12),
            Style = _brand,
            Text = "T R A D E J O B S",
            Pickable = false,
        });
        panel.Children.Add(new UiNode("buyer-brand-rule", UiNodeKind.Panel) { Placement = Fit.P(brandWidth, 1, Left: Width - Margin - brandWidth, Top: 44), Style = _mark, Pickable = false });
        panel.Children.Add(new UiNode("buyer-brand-stud", UiNodeKind.Panel) { Placement = Fit.P(5, 5, Left: Width - Margin - brandWidth - 2, Top: 42), Style = _mark, Pickable = false });
    }

    /// <summary>
    /// A small button of a list row: the game's button skin; ON reads light, OFF grey.
    /// </summary>
    UiNode Small(string id, string caption, string action, string argument, float left, float top, float width, string tooltip = "", bool tiny = false, UiPlacement? place = null) =>
        new(id, UiNodeKind.Button)
        {
            Placement = place ?? Fit.P(width, 28, Left: left, Top: top),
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
