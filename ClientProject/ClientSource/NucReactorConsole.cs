using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ReactorSim;

namespace NuclearReactorsDeluxe;

// The reactor console (design/13, restyled in design/20). It takes over vanilla's panel in full mode.
// A control-room panel painted on Content/UI/console.png: the header readouts, eight annunciator windows, tabs over a
// recessed screen (the live plant diagram, core map, electrical, safety, the full alarm board, the log, the CRT terminal),
// three levers, SCRAM under a clear guard, push buttons and toggles, the core loading slots, the heat balance and advice.
public partial class NucReactor
{
    GUIComponent? vanillaPanel, helpButton;
    GUIFrame? console;
    readonly List<Action<Plant>> refreshers = [];
    readonly List<(float power, float tAvg, float tHot)> history = [];
    readonly List<GUIFrame> pages = [];
    float historyTimer;
    int page;
    bool scramCoverOpen, floodCoverOpen, releaseCoverOpen;
    Rectangle scramCap;
    int dragging = -1;
    double lastLeverSend;
    float lastDetent = -1;

    // design/41: PLANT and FUEL became REACTOR; ELECTRICAL and SAFETY became the SWITCHBOARD.
    // design/49: the SWITCHBOARD sits next to REACTOR.
    static readonly string[] TabNames = ["REACTOR", "SWITCHBOARD", "SKALA", "CORE MAP", "ALARMS"];
    static readonly ConsoleArt.Icon[] TabIcons = [ConsoleArt.Icon.Plant, ConsoleArt.Icon.Switchboard, ConsoleArt.Icon.Terminal,
        ConsoleArt.Icon.CoreMap, ConsoleArt.Icon.Alarms];
    const int ReactorPage = 0, SwitchboardPage = 1, TerminalPage = 2, CoreMapPage = 3, AlarmPage = 4;
    static readonly string[] TabTips =
    [
        "The plant, its gauges, the levers, SCRAM and the fuel.",
        "Knobs, buttons and lamps: pumps, turbine, valves, generator, fire, vents.",
        "The plant computer: true numbers, commands, heat, power and the log.",
        "Every channel of the core, the rods and the canisters.",
        "Every alarm window, the faults and what tripped first.",
    ];

    protected override void CreateGUI()
    {
        base.CreateGUI();
        vanillaPanel = Traverse.Create(this).Field("paddedFrame").GetValue<GUIComponent>();
        // Vanilla's "?" opens the vanilla reactor's picture guide, which is wrong for this one: the handbook is the help.
        helpButton = GuiFrame.Children.FirstOrDefault(ch => ch is GUIButton { Style.Identifier.Value: "HelpIcon" });
        refreshers.Clear();
        pages.Clear();

        fitted = false;
        vanillaSize = (GuiFrame.RectTransform.MinSize, GuiFrame.RectTransform.MaxSize);
        console = new GUIFrame(new RectTransform(GuiFrame.Rect.Size - GUIStyle.ItemFrameMargin, GuiFrame.RectTransform, Anchor.Center)
            { AbsoluteOffset = GUIStyle.ItemFrameOffset }, style: null) { Visible = false };
        var rows = new GUILayoutGroup(new RectTransform(Vector2.One, console.RectTransform)) { Stretch = true, RelativeSpacing = 0.012f };

        new GUICustomComponent(new RectTransform(new Vector2(1f, 0.085f), rows.RectTransform), DrawHeader) { CanBeFocused = false };

        var alarmRow = Row(rows, 0.07f);
        new GUICustomComponent(new RectTransform(new Vector2(0.86f, 1f), alarmRow.RectTransform), (sb, c) =>
        {
            ConsoleArt.Draw(sb, c.Rect, ConsoleArt.Well);
            Rectangle inner = c.Rect;
            inner.Inflate(-(int)(c.Rect.Height * 0.16f), -(int)(c.Rect.Height * 0.16f));
            if (Plant is Plant p)
            {
                // design/49: a ninth window, PRE-TRIP, that counts down to the scram.
                var preTrip = Board[Alarms.Index("PRE-TRIP")];
                Windows(sb, inner, Alarms.Main.Length + 1, Alarms.Main.Select((a, i) => (a.Name, a.Level, MainBoard[i]))
                    .Append((p.PreTrip != "" ? $"SCRAM IN {Math.Max(0, p.PreTripLeft):0} s" : "PRE-TRIP", Alarms.Level.Red, preTrip)));
            }
        }) { CanBeFocused = false };
        PanelButton(alarmRow, new Vector2(0.13f, 1f), "ACKNOWLEDGE", () => { Acknowledge(); Click("ui_ack"); }, _ => true,
            "Silences the flashing windows. Fixes nothing.");

        // ---- The tab row, with the advice chip on its right ----
        var tabLine = Row(rows, 0.06f);
        var tabRow = new GUILayoutGroup(new RectTransform(new Vector2(0.64f, 1f), tabLine.RectTransform), isHorizontal: true) { Stretch = true, RelativeSpacing = 0.006f };
        for (int i = 0; i < TabNames.Length; i++) { Tab(tabRow, i); }
        new GUICustomComponent(new RectTransform(new Vector2(0.35f, 1f), tabLine.RectTransform), DrawAdvice, UpdateAdvice)
            { ToolTip = "Click: every advice at SKALA, and acknowledge" };

        // ---- The pages. REACTOR and the SWITCHBOARD lay out their own panels; the others sit on a dark screen. ----
        var screen = new GUIFrame(new RectTransform(new Vector2(1f, 0.73f), rows.RectTransform), style: null);
        new GUICustomComponent(new RectTransform(Vector2.One, screen.RectTransform), (sb, c) =>
        {
            if (page is not (ReactorPage or SwitchboardPage)) { ConsoleArt.Draw(sb, c.Rect, ConsoleArt.Well); }
        }) { CanBeFocused = false };
        for (int i = 0; i < TabNames.Length; i++)
        {
            Vector2 size = i is ReactorPage or SwitchboardPage ? Vector2.One : new Vector2(0.975f, 0.93f);
            pages.Add(new GUIFrame(new RectTransform(size, screen.RectTransform, Anchor.Center), style: null) { Visible = i == page });
        }
        BuildReactorPage(pages[ReactorPage]);
        BuildTerminal(pages[TerminalPage]);
        new GUICustomComponent(new RectTransform(Vector2.One, pages[CoreMapPage].RectTransform), DrawCoreMap);
        board = new GUICustomComponent(new RectTransform(Vector2.One, pages[SwitchboardPage].RectTransform), DrawBoard, UpdateBoard);
        // ALARMS: the full board, the fault list and the first-out panel under it.
        var alarmPage = new GUILayoutGroup(new RectTransform(Vector2.One, pages[AlarmPage].RectTransform)) { Stretch = true, RelativeSpacing = 0.03f };
        new GUICustomComponent(new RectTransform(new Vector2(1f, 0.62f), alarmPage.RectTransform), (sb, c) =>
        {
            if (Plant != null) { Windows(sb, c.Rect, 5, AlarmPageTiles()); }
        }) { CanBeFocused = false };
        var under = Row(alarmPage, 0.35f);
        foreach (var (width, draw) in new (float, Action<SpriteBatch, GUICustomComponent>)[] { (0.57f, DrawFaultStrip), (0.42f, DrawFirstOut) })
        {
            var plate = new GUIFrame(new RectTransform(new Vector2(width, 1f), under.RectTransform), style: null);
            Backdrop(plate, ConsoleArt.Plate);
            new GUICustomComponent(new RectTransform(new Vector2(0.92f, 0.8f), plate.RectTransform, Anchor.Center), draw) { CanBeFocused = false };
        }
    }

    // REACTOR: the plant picture between two columns of gauges, the levers and SCRAM on the right, the fuel strip under it all.
    void BuildReactorPage(GUIFrame page)
    {
        var column = new GUILayoutGroup(new RectTransform(Vector2.One, page.RectTransform)) { Stretch = true, RelativeSpacing = 0.02f };
        var top = Row(column, 0.74f);
        var glass = new GUIFrame(new RectTransform(new Vector2(0.755f, 1f), top.RectTransform), style: null);
        Backdrop(glass, ConsoleArt.Well);
        var picture = new GUILayoutGroup(new RectTransform(new Vector2(0.975f, 0.94f), glass.RectTransform, Anchor.Center), isHorizontal: true) { Stretch = true };
        new GUICustomComponent(new RectTransform(new Vector2(0.135f, 1f), picture.RectTransform), (sb, c) => DrawGauges(sb, c, false)) { CanBeFocused = false };
        new GUICustomComponent(new RectTransform(new Vector2(0.73f, 1f), picture.RectTransform), DrawPlant, UpdatePlantClicks);
        new GUICustomComponent(new RectTransform(new Vector2(0.135f, 1f), picture.RectTransform), (sb, c) => DrawGauges(sb, c, true)) { CanBeFocused = false };

        var controls = new GUIFrame(new RectTransform(new Vector2(0.235f, 1f), top.RectTransform), style: null);
        Backdrop(controls, ConsoleArt.Plate);
        var controlRows = new GUILayoutGroup(new RectTransform(new Vector2(0.88f, 0.92f), controls.RectTransform, Anchor.Center)) { Stretch = true, RelativeSpacing = 0.03f };
        var levers = new GUICustomComponent(new RectTransform(new Vector2(1f, 0.66f), controlRows.RectTransform), DrawLevers, UpdateLevers);
        BuildLeverBox(levers);
        BuildSafetyButtons(controlRows);

        var strip = new GUIFrame(new RectTransform(new Vector2(1f, 0.24f), column.RectTransform), style: null);
        Backdrop(strip, ConsoleArt.Plate);
        fuelStrip = new GUICustomComponent(new RectTransform(new Vector2(0.985f, 0.9f), strip.RectTransform, Anchor.Center), DrawFuelStrip) { CanBeFocused = false };
    }

    // Full mode: the frame keeps the board's shape and fills the space between the top buttons and the hotbar, so every
    // resolution shows the same console, only bigger or smaller (design/41). The game's own layout pass puts the XML size
    // back now and then, so this is checked every frame.
    const float BoardAspect = 1824f / 832f;
    bool fitted;
    (Point min, Point max) vanillaSize;

    void FitFrame()
    {
        if (console == null) { return; }
        var frame = GuiFrame.RectTransform;
        if (!console.Visible)
        {
            if (!fitted) { return; }
            fitted = false;
            (frame.MinSize, frame.MaxSize) = vanillaSize;
            DefaultLayout?.ApplyTo(frame);
            return;
        }
        Rectangle area = HUDLayoutSettings.ItemHUDArea;
        int h = (int)Math.Min(area.Height * 0.96f, GameMain.GraphicsWidth * 0.95f / BoardAspect);
        var size = new Point((int)(h * BoardAspect), h);
        if (!fitted || frame.NonScaledSize != size)
        {
            fitted = true;
            frame.MinSize = Point.Zero;
            frame.MaxSize = new Point(int.MaxValue, int.MaxValue);
            frame.NonScaledSize = size;
            frame.RelativeOffset = new Vector2(0, (area.Center.Y - GameMain.GraphicsHeight / 2f) / GameMain.GraphicsHeight);
            console.RectTransform.NonScaledSize = size - GUIStyle.ItemFrameMargin;
        }
        ConsoleArt.Scale = console.Rect.Height / 790f;
    }

    public void ShowPage(int index)
    {
        page = index;
        for (int i = 0; i < pages.Count; i++) { pages[i].Visible = i == index; }
        if (index == TerminalPage) { BootTerminal(); }
    }

    // SKALA boots the first time it's looked at with power, and again only after it lost power; then it stays on.
    void BootTerminal()
    {
        if (terminalOn || blackout) { return; }
        terminalOn = true;
        bootStart = Timing.TotalTime;
        Click("ui_boot");
    }

    // What the panel's power channel reads: 40 % low with the S2 fault. SKALA always shows the true value.
    double PanelPower(Plant p) => p.Power * (PowerChannelLow ? 0.6 : 1);

    string StateLine(Plant p) =>
        (Wrecked ? "WRECKED" : p.ReactorTripped ? "SCRAMMED" : p.Canisters == 0 ? "NO FUEL" : !p.TurbineTripped ? "AT POWER" :
            p.Power > 0.02 ? $"HEATING UP, {p.TAvg:0} °C" : p.ShutdownBank > 0 ? "STARTING UP" : p.TAvg < 100 ? "COLD, SHUT DOWN" : "SHUT DOWN") +
        (LimpMode ? "  ·  LIMP MODE 20 %" : "") +
        (p.Automation ? "  ·  AUTO" : "  ·  MANUAL") +
        (GeneratorRunning ? "  ·  GENERATOR RUNNING" : "") +
        (CircleWilliam ? "  ·  CIRCLE WILLIAM" : "");

    // ---- Drawing helpers ----

    static void Backdrop(GUIComponent parent, ConsoleArt.Piece piece) =>
        new GUICustomComponent(new RectTransform(Vector2.One, parent.RectTransform), (sb, c) => ConsoleArt.Draw(sb, c.Rect, piece)) { CanBeFocused = false };

    // A canvas of the given height whose width follows the rectangle, with text that scales along.
    static Ink Strip(SpriteBatch sb, Rectangle r, float height) => new Ink(sb, r, r.Width * height / Math.Max(1, r.Height), height).Scaled(0.75f, 1.3f);

    // Text centred in a box: shrunk to fit, or put on two lines when that reads bigger.
    static void Label(SpriteBatch sb, string text, Rectangle box, Color color, GUIFont? font = null, float maxScale = 1.15f)
    {
        font ??= GUIStyle.SmallFont;
        float lineH = font.MeasureString("Ay").Y;
        float Fit(string[] lines) => Math.Min(maxScale * GUI.Scale / Math.Max(0.5f, GUI.Scale),
            Math.Min(box.Width * 0.9f / lines.Max(l => Math.Max(1f, font.MeasureString(l).X)), box.Height * 0.92f / (lineH * lines.Length)));
        string[] best = [text];
        float scale = Fit(best);
        int space = text.LastIndexOf(' ', Math.Min(text.Length - 1, text.Length / 2 + 3));
        if (space > 0)
        {
            string[] two = [text[..space], text[(space + 1)..]];
            if (Fit(two) > scale * 1.2f) { best = two; scale = Fit(two); }
        }
        float y = box.Center.Y - lineH * scale * best.Length / 2f;
        foreach (string line in best)
        {
            float w = font.MeasureString(line).X * scale;
            font.DrawString(sb, line, new Vector2((int)(box.Center.X - w / 2), (int)y), color, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
            y += lineH * scale;
        }
    }

    static List<string> Wrap(string text, GUIFont font, float scale, float width)
    {
        var lines = new List<string>();
        string line = "";
        foreach (string word in text.Split(' '))
        {
            string next = line == "" ? word : line + " " + word;
            if (line != "" && font.MeasureString(next).X * scale > width) { lines.Add(line); line = word; }
            else { line = next; }
        }
        if (line != "") { lines.Add(line); }
        return lines;
    }

    // Annunciator windows: lit glass in the alarm's colour with dark letters. A new alarm flashes fast until acknowledged,
    // one that cleared before it was acknowledged flashes slowly, an acknowledged one burns steady while it lasts. A count
    // shows how often it came back while up. White status lamps are just lit while true.
    void Windows(SpriteBatch sb, Rectangle area, int columns, IEnumerable<(string name, Alarms.Level level, AlarmPoint point)> tiles)
    {
        bool fast = Timing.TotalTime % 0.8 < 0.45, slow = Timing.TotalTime % 2.4 < 1.2;
        var list = tiles.ToList();
        int rows = (list.Count + columns - 1) / columns, gap = Math.Max(3, area.Height / (rows * 12));
        float w = (area.Width - gap * (columns - 1)) / (float)columns, h = Math.Min((area.Height - gap * (rows - 1)) / (float)rows, w * 0.55f);
        for (int i = 0; i < list.Count; i++)
        {
            var (name, level, point) = list[i];
            bool on = level == Alarms.Level.White ? point.Active : point.Up;
            bool lit = level == Alarms.Level.White ? point.Active : point.Up && (point.Acked || (point.Active ? fast : slow));
            if (point.Up && point.Count > 1 && level != Alarms.Level.White) { name += $" x{point.Count}"; }
            var r = new Rectangle((int)(area.X + i % columns * (w + gap)), (int)(area.Y + i / columns * (h + gap)), (int)w, (int)h);
            Color colour = level switch { Alarms.Level.Red => new Color(255, 84, 62), Alarms.Level.Amber => new Color(255, 182, 50), _ => new Color(235, 236, 226) };
            lit &= !blackout;
            if (lit)
            {
                Rectangle halo = r;
                halo.Inflate(r.Height * 0.6f, r.Height * 0.6f);
                ConsoleArt.Draw(sb, halo, ConsoleArt.Glow, colour * 0.35f);
            }
            // Tinted glass in a chrome bezel, like an old MASTER CAUTION: lit, the whole glass glows its colour;
            // off, it's smoked glass with just a hint of the colour in it. The bezel goes on top, untinted.
            Color glass = lit ? new Color(colour.ToVector3() * colour.ToVector3()) : blackout ? new Color(150, 150, 150) : Color.Lerp(Color.White, colour, 0.5f);  // lit: the colour, deeper
            ConsoleArt.Draw(sb, r, lit ? ConsoleArt.AnnunOn : ConsoleArt.AnnunOff, glass);
            ConsoleArt.Draw(sb, r, ConsoleArt.AnnunFrame);
            Rectangle text = r;
            text.Inflate(-r.Height * 0.22f, -r.Height * 0.2f);
            Label(sb, name, text, lit ? Color.Lerp(colour, Color.Black, 0.85f) : blackout ? new Color(70, 70, 66) : on ? colour * 0.85f : Color.Lerp(colour, Color.Black, 0.5f));
        }
        // An empty place on the grid gets a blank SPARE window, like a real panel (design/50 Q2).
        for (int i = list.Count; i % columns != 0; i++)
        {
            var r = new Rectangle((int)(area.X + i % columns * (w + gap)), (int)(area.Y + i / columns * (h + gap)), (int)w, (int)h);
            ConsoleArt.Draw(sb, r, ConsoleArt.AnnunOff, new Color(150, 150, 150));
            ConsoleArt.Draw(sb, r, ConsoleArt.AnnunFrame);
            Rectangle text = r;
            text.Inflate(-r.Height * 0.3f, -r.Height * 0.28f);
            Label(sb, "SPARE", text, new Color(70, 70, 66));
        }
    }

    GUIButton PanelButton(GUILayoutGroup parent, Vector2 size, string text, Action press, Func<Plant, bool> enabled, string? tip = null, Func<string>? live = null,
        Func<Plant, string>? why = null)
    {
        var button = new GUIButton(new RectTransform(size, parent.RectTransform), style: null) { ToolTip = tip ?? "", PlaySoundOnSelect = false };
        button.Frame.Visible = false;
        button.OnClicked = (_, _) => { press(); return true; };
        new GUICustomComponent(new RectTransform(Vector2.One, button.RectTransform), (sb, c) =>
        {
            bool down = button.State == GUIComponent.ComponentState.Pressed, hover = button.State == GUIComponent.ComponentState.Hover;
            Color tint = !button.Enabled ? new Color(120, 120, 120) : hover ? Color.White : new Color(220, 224, 224);
            ConsoleArt.Draw(sb, c.Rect, down ? ConsoleArt.ButtonDown : ConsoleArt.ButtonUp, tint);
            Rectangle inner = c.Rect;
            inner.Inflate(-c.Rect.Height * 0.3f, -c.Rect.Height * 0.2f);
            if (down) { inner.Y += 2; }
            if (!button.Enabled && why != null && Plant is Plant p)
            {
                // A dead button says why under its name.
                int top = (int)(inner.Height * 0.58f);
                Label(sb, text, new Rectangle(inner.X, inner.Y, inner.Width, top), new Color(96, 102, 102));
                Label(sb, why(p), new Rectangle(inner.X, inner.Y + top, inner.Width, inner.Height - top), Ink.Amber * 0.7f, maxScale: 0.8f);
                return;
            }
            Label(sb, live?.Invoke() ?? text, inner, button.Enabled ? (hover ? Color.White : Ink.Text) : new Color(96, 102, 102));
        }) { CanBeFocused = false };
        refreshers.Add(p => button.Enabled = enabled(p));
        return button;
    }

    void Tab(GUILayoutGroup row, int index)
    {
        var tab = new GUIButton(new RectTransform(new Vector2(1f / TabNames.Length, 1f), row.RectTransform), style: null)
            { PlaySoundOnSelect = false, ToolTip = TabTips[index] };
        tab.Frame.Visible = false;
        tab.OnClicked = (_, _) => { ShowPage(index); Click("ui_tab"); return true; };
        new GUICustomComponent(new RectTransform(Vector2.One, tab.RectTransform), (sb, c) =>
        {
            bool on = page == index, hover = tab.State == GUIComponent.ComponentState.Hover;
            Rectangle r = c.Rect;
            ConsoleArt.Draw(sb, r, on ? ConsoleArt.TabOn : ConsoleArt.TabOff, on || hover ? Color.White : new Color(200, 204, 204));
            int s = (int)(r.Height * 0.5f), pad = (int)(r.Height * 0.3f);
            var icon = new Rectangle(r.X + pad, r.Center.Y - s / 2 - 1, s, s);
            // The tab with the control the advice points at blinks until you go there.
            bool called = !on && Plant is Plant p && AdvisedPage(p) == index && Timing.TotalTime % 1.0 < 0.6;
            if (called) { ConsoleArt.Draw(sb, r, ConsoleArt.Glow, Ink.Teal * 0.25f); }
            ConsoleArt.Draw(sb, icon, ConsoleArt.IconPiece(TabIcons[index]), on || called ? Ink.Teal : hover ? Ink.Text : Ink.Dim);
            Label(sb, TabNames[index], new Rectangle(icon.Right + pad / 2, r.Y + 2, r.Right - icon.Right - pad, r.Height - 6), on ? Color.White : hover ? Ink.Text : Ink.Dim);
        }) { CanBeFocused = false };
    }

    // ---- Header: the state, and four readouts ----
    void DrawHeader(SpriteBatch sb, GUICustomComponent c)
    {
        ConsoleArt.Draw(sb, c.Rect, ConsoleArt.Plate);
        if (Plant is not Plant p) { return; }
        var ink = Strip(sb, c.Rect, 64);
        if (blackout)
        {
            ink.Art(ConsoleArt.LampOff, 20, 20, 44, 44);
            ink.Write("REACTOR", 58, 19, Ink.Dim * 0.6f);
            return;
        }
        float W = ink.Area.Width / ink.Scale;
        Color state = Wrecked || p.ReactorTripped ? Ink.Red : p.Power > 1e-4 ? Ink.Green : Ink.Amber;
        ink.Art(ConsoleArt.Glow, 8, 8, 56, 56, state * 0.5f);
        ink.Art(ConsoleArt.LampOn, 20, 20, 44, 44, state);
        ink.Write("REACTOR", 58, 19, Ink.Dim);
        ink.Write(StateLine(p), 58, 42, state == Ink.Green ? Color.White : state, GUIStyle.SubHeadingFont, maxWidth: W * 0.44f - 64);

        var chips = new (string name, string value, Color colour, float weight)[]
        {
            ("CORE TEMP", SensorBlank ? "---- °C" : $"{p.TAvg + SensorDrift:0} °C", p.THot > 320 ? Ink.Red : p.TAvg + SensorDrift > 305 ? Ink.Amber : Ink.Green, 1f),
            ("POWER", p.Canisters == 0 ? "0 %" : PanelPower(p) < 0.1 ? $"{PanelPower(p) * 100:0.###} %" : $"{PanelPower(p) * 100:0} %", Ink.Text, 0.85f),
            ("OUTPUT / LOAD", $"{p.GridOutput * Scale:0} / {Load:0} kW", p.Voltage < 0.95 ? Ink.Amber : Ink.Text, 1.5f),
            ("FUEL", p.Canisters == 0 ? "EMPTY" : $"{p.Canisters} × {p.Fuel.ToString().ToUpperInvariant()}  {(1 - p.Burnup) * 100:0} %",
                p.Canisters == 0 || p.Burnup > 0.85 ? Ink.Amber : Ink.Text, 1.5f),
        };
        float x = W * 0.45f, gap = 12, unit = (W - 14 - x - gap * (chips.Length - 1)) / chips.Sum(ch => ch.weight);
        foreach (var (name, value, colour, weight) in chips)
        {
            float w = unit * weight;
            ink.Write(name, x + 4, 12, Ink.Dim, maxWidth: w - 8);
            ink.Art(ConsoleArt.Bezel, x, 21, x + w, 58);
            ink.Write(value, x + w / 2, 40, colour, GUIStyle.SubHeadingFont, 0, w - 22);
            x += w + gap;
        }
    }

    // ---- Under the levers: SCRAM under its guard and STOP REACTOR. Everything else is on the SWITCHBOARD. ----
    void BuildSafetyButtons(GUILayoutGroup parent)
    {
        var row = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.31f), parent.RectTransform), isHorizontal: true) { Stretch = true, RelativeSpacing = 0.05f };
        var scram = new GUIButton(new RectTransform(new Vector2(0.4f, 1f), row.RectTransform), style: null)
        {
            ToolTip = "SCRAM: every rod in. Lift the guard first.",
            PlaySoundOnSelect = false,
            OnClicked = (_, _) =>
            {
                if (!scramCoverOpen) { scramCoverOpen = true; Click("ui_guard"); return true; }
                // Open: the red cap scrams (once; it's already in if the reactor is scrammed), anywhere else shuts the guard.
                if (scramCap.Contains(PlayerInput.MousePosition) && Plant is { ReactorTripped: false })
                {
                    Act(Do.Scram);
                    Click("ui_scram");
                }
                else { Click("ui_guard_drop"); }
                scramCoverOpen = false;
                return true;
            }
        };
        scram.Frame.Visible = false;
        new GUICustomComponent(new RectTransform(Vector2.One, scram.RectTransform), (sb, c) =>
        {
            Rectangle r = c.Rect;
            int top = (int)(r.Height * 0.12f), labelH = (int)(r.Height * 0.26f);
            Rectangle body = ConsoleArt.Fit(new Rectangle(r.X, r.Y + top, r.Width, r.Height - top - labelH), ConsoleArt.ScramBase);
            ConsoleArt.Draw(sb, body, ConsoleArt.ScramBase);
            Rectangle cap = ConsoleArt.Fit(body, ConsoleArt.ScramCap, 0.66f);
            scramCap = cap;
            bool pushed = scramCoverOpen && scram.State == GUIComponent.ComponentState.Pressed;
            if (pushed) { cap.Inflate(-2, -2); cap.Y += 3; }
            else
            {
                // The mushroom stands proud of its collar: a soft shadow down and to the right.
                Rectangle shade = cap;
                shade.Inflate(cap.Width / 8, cap.Height / 8);
                shade.Offset(cap.Width / 10, cap.Height / 7);
                ConsoleArt.Draw(sb, shade, ConsoleArt.Glow, Color.Black * 0.6f);
            }
            ConsoleArt.Draw(sb, cap, ConsoleArt.ScramCap, scram.State == GUIComponent.ComponentState.Hover && scramCoverOpen ? Color.White : new Color(225, 225, 225));
            if (scramCoverOpen)
            {
                int h = body.Height * 40 / 88;
                ConsoleArt.Draw(sb, new Rectangle(body.X, body.Y - h, body.Width, h), ConsoleArt.GuardOpen);
            }
            else { ConsoleArt.Draw(sb, body, ConsoleArt.GuardShut); }
            // The SCRAM lamp (design/49): amber and slow when close to a trip, red and fast with the seconds in a pre-trip,
            // steady red once scrammed. The beacon on the reactor flashes with it.
            var state = Plant is Plant p && !blackout ? Alarms.ScramLamp(p) : Alarms.Lamp.Off;
            bool lit = ScramLampLit(state);
            Color colour = state == Alarms.Lamp.Near ? Ink.Amber : Ink.Red;
            int s = labelH;
            var lamp = new Rectangle(r.X + 2, r.Bottom - labelH, s, s);
            if (lit)
            {
                Rectangle halo = lamp;
                halo.Inflate(s * 0.8f, s * 0.8f);
                ConsoleArt.Draw(sb, halo, ConsoleArt.Glow, colour * 0.55f);
            }
            ConsoleArt.Draw(sb, lamp, lit ? ConsoleArt.LampOn : ConsoleArt.LampOff, lit ? colour : Color.White);
            // The red SCRAM plate beside it; in a pre-trip the seconds left show on the plate.
            string word = state == Alarms.Lamp.PreTrip && Plant is Plant q ? $"{Math.Max(0, q.PreTripLeft):0} s" : "SCRAM";
            var plate = new Rectangle(lamp.Right + 4, r.Bottom - labelH + labelH / 8, r.Right - lamp.Right - 6, labelH * 3 / 4);
            ConsoleArt.Draw(sb, plate, BoardArt.PlateRed, blackout ? new Color(90, 90, 90) : Color.White, BoardArt.Sheet);
            Rectangle text = plate;
            text.Inflate(-plate.Height * 0.3f, -plate.Height * 0.18f);
            Label(sb, word, text, new Color(245, 240, 230), GUIStyle.SubHeadingFont);
        }) { CanBeFocused = false };

        var buttons = new GUILayoutGroup(new RectTransform(new Vector2(0.55f, 1f), row.RectTransform), childAnchor: Anchor.Center);
        PanelButton(buttons, new Vector2(1f, 0.62f), "STOP REACTOR", () => Press(Do.Stop, !Stopping),
            p => Stopping || !p.ReactorTripped && (!p.TurbineTripped || p.ShutdownBank > 0),
            "A calm stop, no scram: turbine off, rods in, central rod in. The pumps stay on. Press again to cancel.",
            () => Stopping ? (Timing.TotalTime % 1.2 < 0.8 ? "STOPPING..." : "CANCEL") : "STOP REACTOR",
            why: p => p.ReactorTripped ? "SCRAMMED" : "STOPPED");
    }

    void Press(Do what, bool on = false)
    {
        Act(what, on);
        Click(what is Do.Reset or Do.Stop ? "ui_scram" : "ui_button");
    }

    // A bar meter: a recessed track, a lit fill with a light top edge.
    static void Meter(Ink ink, float x, float y, float w, float h, float fraction, Color colour)
    {
        ink.Box(x, y, x + w, y + h, new Color(4, 7, 8), new Color(58, 66, 68), 1);
        float fx = x + 2 + (w - 4) * Math.Clamp(fraction, 0, 1);
        if (fx <= x + 2) { return; }
        ink.Box(x + 2, y + 2, fx, y + h - 2, colour * 0.85f);
        ink.Box(x + 2, y + 2, fx, y + 2 + (h - 4) * 0.3f, Color.Lerp(colour, Color.White, 0.35f));
    }

    static Color FuelColour(Item rod) => rod.Prefab.Identifier.Value switch
    {
        "nuc_fuel_thmox" => new Color(80, 150, 255),
        "nuc_fuel_heu" => new Color(250, 220, 60),
        "nuc_fuel_mox" => new Color(255, 150, 50),
        "nuc_fuel_fumox" => new Color(190, 110, 255),
        _ => new Color(60, 230, 110),
    };

    // ---- Levers: rods, coolant flow, turbine. Drag them or use the wheel. ----
    static readonly string[] LeverNames = ["RODS", "FLOW", "TURBINE"];

    float LeverValue(Plant p, int i) => i switch
    {
        0 => (float)(p.Automation || p.RodTarget < 0 ? p.ControlBank : p.RodTarget),
        1 => (float)p.FlowValve,
        _ => Math.Min((float)p.TurbineLimit, 1f),
    };

    string LockReason(Plant p) => Stopping ? "STOPPING" : !p.HasPower ? "NO POWER" : p.Automation ? "AUTO" : p.ReactorTripped ? "SCRAM" : p.ShutdownBankOut ? $"CTR ROD {p.ShutdownBank * 100:0} %" : "CTR ROD IN";

    // A lever being dragged moves here every frame, and goes to the server ten times a second and once more when let go.
    void SetLever(Plant p, int i, float v, bool final = false)
    {
        v = MathHelper.Clamp(v, 0, 1);
        if (!final && Timing.TotalTime - lastLeverSend < 0.1)
        {
            if (i == 0) { p.RodTarget = v; }
            else if (i == 1) { p.FlowValve = Math.Max(0.05f, v); }
            else { p.TurbineLimit = v; }
        }
        else
        {
            lastLeverSend = Timing.TotalTime;
            Act((Do)((int)Do.Rods + i), v);
        }
        float detent = MathF.Round(v * 10);
        if (detent != lastDetent) { lastDetent = detent; Click("ui_lever"); }
    }

    // The lever canvas is 360 wide and as tall as the space allows; the slot runs from Top to Bottom.
    static Ink LeverInk(SpriteBatch sb, Rectangle r) => new Ink(sb, r, 360, 360f * r.Height / Math.Max(1, r.Width)).Scaled(0.8f, 1.3f);
    const float LeverTop = 52;
    static float LeverX(int i) => 72 + i * 114;
    static float LeverBottom(Ink ink) => ink.Area.Height / ink.Scale - 70;

    void DrawLevers(SpriteBatch sb, GUICustomComponent c)
    {
        if (Plant is not Plant p) { return; }
        var ink = LeverInk(sb, c.Rect);
        float top = LeverTop, bottom = LeverBottom(ink);
        for (int i = 0; i < 3; i++)
        {
            float x = LeverX(i);
            Color cap = i == 0 ? Ink.Green : i == 1 ? Ink.Cold : Ink.Amber;
            bool locked = LeverLocked(p, i);
            bool advised = AdviceTarget(p) == (i == 0 ? "rods" : i == 2 ? "turbine" : "-") && Timing.TotalTime % 1.0 < 0.6;
            ink.Write(LeverNames[i], x, 16, advised ? Ink.Teal : locked ? Ink.Dim : Color.White, GUIStyle.SubHeadingFont, 0, 110);
            if (locked)
            {
                string why = LockReason(p);
                float w = Math.Min(ink.Measure(why, GUIStyle.Font), 92), left = x - (w + 16) / 2;
                ink.Art(ConsoleArt.IconPiece(ConsoleArt.Icon.Lock), left, 30, left + 12, 42, Ink.Amber);
                ink.Write(why, left + 16, 36, Ink.Amber, GUIStyle.Font, -1, 92);
            }
            else if (i == 0 && p.RodBlock && p.RodTarget > p.ControlBank + 0.01)
            {
                ink.Write("ROD BLOCK", x, 36, Ink.Amber, align: 0, maxWidth: 90);
            }
            ink.Art(ConsoleArt.Slot, x - 12, top - 8, x + 12, bottom + 8);
            for (int t = 0; t <= 10; t++)
            {
                float y = bottom - (bottom - top) * t / 10f, w = t % 5 == 0 ? 14 : 8;
                ink.Line(x - 16 - w, y, x - 16, y, new Color(130, 140, 140), 2);
                if (t % 5 == 0) { ink.Write($"{t * 10}", x - 44, y, Ink.Dim, align: 1); }
            }
            float v = LeverValue(p, i), hy = bottom - (bottom - top) * v;
            if (i == 0)
            {
                // The real rod position, when the lever (the demand) is somewhere else: a ghost knob and an arrow.
                float ay = bottom - (bottom - top) * (float)p.ControlBank;
                if (Math.Abs(ay - hy) > 6) { ink.Art(ConsoleArt.Handle, x - 38, ay - 17, x + 38, ay + 17, Color.White * 0.22f); }
                ink.Line(x + 26, ay - 7, x + 36, ay, Ink.Amber, 3);
                ink.Line(x + 36, ay, x + 26, ay + 7, Ink.Amber, 3);
            }
            Color tint = locked ? new Color(130, 130, 130) : dragging == i ? Color.White : new Color(225, 225, 225);
            ink.Art(ConsoleArt.Handle, x - 34, hy - 13, x + 42, hy + 21, Color.Black * 0.5f);
            ink.Art(ConsoleArt.Handle, x - 38, hy - 17, x + 38, hy + 17, tint);
            ink.Art(ConsoleArt.Cap, x - 32, hy - 13, x + 32, hy - 5, locked ? cap * 0.45f : cap);
            ink.Art(ConsoleArt.Bezel, x - 32, bottom + 22, x + 32, bottom + 64);
            float shown = i == 0 ? (float)p.ControlBank : v;
            if (blackout) { ink.Write("888", x, bottom + 43, Ink.Amber * 0.07f, GUIStyle.DigitalFont, 0, 56); }
            else if (typing != i) { ink.Write($"{shown * 100:0}", x, bottom + 43, locked ? Ink.Amber * 0.6f : Ink.Amber, GUIStyle.DigitalFont, 0, 56); }
            // The step keys either side of the number: 1 % a click, 5 % with shift.
            for (int s = -1; s <= 1; s += 2)
            {
                float bx = x + s * 44;
                bool hover = !locked && ink.Over(bx - 11, bottom + 26, bx + 11, bottom + 60);
                ink.Box(bx - 11, bottom + 26, bx + 11, bottom + 60, new Color(20, 26, 28), hover ? Color.White : new Color(90, 100, 100), 1);
                Color arrow = locked ? Ink.Dim : hover ? Color.White : Ink.Text;
                ink.Line(bx - 6, bottom + 43 + s * 3, bx, bottom + 43 - s * 4, arrow, 2);
                ink.Line(bx, bottom + 43 - s * 4, bx + 6, bottom + 43 + s * 3, arrow, 2);
            }
        }
    }

    // Click the number under a lever to type a value: Enter sets it, Esc leaves it.
    int typing = -1;
    GUITextBox? leverBox;

    void BuildLeverBox(GUICustomComponent levers)
    {
        leverBox = new GUITextBox(new RectTransform(new Point(60, 30), levers.RectTransform, Anchor.TopLeft), "", Ink.Amber, GUIStyle.DigitalFont,
            Alignment.Center, style: "GUITextBoxNoStyle", createPenIcon: false) { Visible = false, MaxTextLength = 3 };
        leverBox.OnEnterPressed = (box, text) =>
        {
            if (Plant is Plant p && typing >= 0 && float.TryParse(text, out float value) && !LeverLocked(p, typing))
            {
                SetLever(p, typing, value / 100f, final: true);
            }
            typing = -1;
            box.Deselect();
            return true;
        };
        leverBox.OnDeselected += (box, _) => { typing = -1; box.Visible = false; };
    }

    void UpdateLevers(float deltaTime, GUICustomComponent c)
    {
        if (Plant is not Plant p) { return; }
        if (!Qualified(Character.Controlled))
        {
            dragging = -1;
            if (GUI.MouseOn == c && PlayerInput.PrimaryMouseButtonClicked()) { Act(Do.Rods); }
            return;
        }
        var ink = LeverInk(null!, c.Rect);
        float bottom = LeverBottom(ink);
        if (!PlayerInput.PrimaryMouseButtonHeld() && dragging >= 0)
        {
            SetLever(p, dragging, LeverValue(p, dragging), final: true);
            dragging = -1;
        }
        if (leverBox != null && typing >= 0)
        {
            Rectangle at = ink.R(LeverX(typing) - 30, bottom + 24, LeverX(typing) + 30, bottom + 62);
            leverBox.RectTransform.AbsoluteOffset = at.Location - c.Rect.Location;
            leverBox.RectTransform.NonScaledSize = at.Size;
        }
        int over = -1;
        for (int i = 0; i < 3; i++) { if (ink.Over(LeverX(i) - 45, LeverTop - 20, LeverX(i) + 45, bottom + 20)) { over = i; } }
        bool clicked = GUI.MouseOn == c && PlayerInput.PrimaryMouseButtonDown();
        for (int i = 0; i < 3 && clicked; i++)
        {
            float x = LeverX(i), step = PlayerInput.IsShiftDown() ? 0.05f : 0.01f;
            int key = ink.Over(x - 55, bottom + 26, x - 33, bottom + 60) ? -1 : ink.Over(x + 33, bottom + 26, x + 55, bottom + 60) ? 1 : 0;
            bool number = ink.Over(x - 32, bottom + 22, x + 32, bottom + 64);
            if (key == 0 && !number) { continue; }
            clicked = false;
            if (LeverLocked(p, i)) { continue; }
            if (key != 0) { SetLever(p, i, LeverValue(p, i) + key * step, final: true); Click("ui_button"); }
            else if (leverBox != null)
            {
                typing = i;
                leverBox.Text = "";
                leverBox.Visible = true;
                leverBox.Select();
            }
        }
        if (clicked && over >= 0)
        {
            if (!LeverLocked(p, over)) { dragging = over; }
        }
        if (dragging >= 0 && LeverLocked(p, dragging)) { dragging = -1; }
        if (dragging >= 0) { SetLever(p, dragging, (bottom - ink.Mouse.Y) / (bottom - LeverTop)); }
        else if (GUI.MouseOn == c && over >= 0 && PlayerInput.ScrollWheelSpeed != 0 && !LeverLocked(p, over))
        {
            SetLever(p, over, LeverValue(p, over) + Math.Sign(PlayerInput.ScrollWheelSpeed) * 0.01f, final: true);
        }
    }


    // ---- FIRST OUT, under the alarm board: what tripped first, the reactor's and the turbine's, and a pre-trip counting down ----
    void DrawFirstOut(SpriteBatch sb, GUICustomComponent c)
    {
        if (Plant is not Plant p) { return; }
        if (DeadPanel(sb, c, "FIRST OUT")) { return; }
        var ink = Strip(sb, c.Rect, 110);
        ink.TextScale *= 1.2f;
        float w = ink.Area.Width / ink.Scale;
        ink.Write("FIRST OUT", 0, 12, Ink.Dim);
        bool flash = Timing.TotalTime % 0.8 < 0.5;
        (string name, string value, Color colour)[] rows =
        [
            ("REACTOR", p.ReactorTripped ? p.TripCause.ToUpperInvariant() : "NOT TRIPPED", p.ReactorTripped ? Ink.Red : Ink.Green),
            ("TURBINE", Alarms.TurbineTrip(p) ? p.TurbineTripCause.ToUpperInvariant() : p.TurbineTripped ? "OFF" : "ONLINE", Alarms.TurbineTrip(p) ? Ink.Red : Ink.Green),
            ("PRE-TRIP", p.PreTrip == "" ? "NONE" : Alarms.PreTripText(p), p.PreTrip == "" ? Ink.Green : flash ? Ink.Red : Ink.Red * 0.6f),
        ];
        for (int i = 0; i < rows.Length; i++)
        {
            float y = 40 + i * 24;
            ink.Write(rows[i].name, 0, y, Ink.Dim);
            ink.Write(rows[i].value, w * 0.3f, y, rows[i].colour, GUIStyle.SubHeadingFont, maxWidth: w * 0.7f);
        }
    }

    // The sub's biggest consumers on the reactor's grid (SKALA F5 POWER).
    List<(string Name, float kW)> BiggestLoads()
    {
        var grid = item.Connections?.FirstOrDefault(conn => conn.Name == "power_out")?.Grid;
        if (grid == null) { return []; }
        return grid.Connections.Select(conn => conn.Item).Distinct().Where(i => i != item)
            .Select(i => (i.Name, kW: i.GetComponents<Powered>().Sum(pw => pw is PowerContainer ? 0f : pw.CurrPowerConsumption)))
            .Where(l => l.kW > 1f).GroupBy(l => l.Name).Select(g => (Name: g.Count() > 1 ? $"{g.Key} x {g.Count()}" : g.Key, kW: g.Sum(l => l.kW)))
            .OrderByDescending(l => l.kW).Take(7).ToList();
    }

    // The control the advice is about (design/41 phase 5): it blinks on its page, and its tab blinks from the others.
    // An acknowledged advice points at nothing.
    string AdviceTarget(Plant p) => adviceAcked.Contains(StableAdvice(p).Code) ? "" : StableAdvice(p).Code switch
    {
        "P0a" or "C0a" or "C0b" or "X0b" => "pumps",
        "E0a" or "E0b" or "T0a" or "T0b" => "gen",
        "R0a" => "reset",
        "T0g" => "start",
        "T0c" or "T0d" or "T0f" => "valves",
        "R0e" => "ctr",
        "H0a" => "vents",
        "E0c" => "turbine",
        "F0a" => "fuel",
        "R0c" or "R0d" or "C0c" or "C0d" or "C0e" or "C0f" or "C0g" or "C0h" or "C0j" or "C0k" or "R0g" or "R0h" or "E0d" or "T0e" => "rods",
        _ => "",
    };

    int AdvisedPage(Plant p) => AdviceTarget(p) switch
    {
        "" => -1,
        "rods" or "turbine" or "fuel" => ReactorPage,
        _ => SwitchboardPage,
    };

    // ---- Advice: a chip at the end of the tab row with a code and a word (ADV <code> at SKALA reads it). Urgent ones flash red.
    // "+2" when more is waiting. A click lists them all at SKALA and acknowledges them. ----
    readonly HashSet<string> adviceAcked = [];
    int adviceMore;

    void DrawAdvice(SpriteBatch sb, GUICustomComponent c)
    {
        ConsoleArt.Draw(sb, c.Rect, ConsoleArt.Well);
        if (Plant is not Plant p || blackout) { return; }
        var ink = Strip(sb, c.Rect, 40);
        float w = ink.Area.Width / ink.Scale;
        var (code, title, _, urgent) = StableAdvice(p);
        bool acked = adviceAcked.Contains(code);
        bool flash = urgent && !acked && Timing.TotalTime % 0.8 < 0.5;
        Color colour = urgent ? (flash || acked ? Ink.Red : Ink.Red * 0.55f) : code == "" ? Ink.Green : new Color(255, 186, 60);
        if (GUI.MouseOn == c) { ConsoleArt.Draw(sb, c.Rect, ConsoleArt.Glow, Ink.Teal * 0.15f); }
        ink.Write("ADV", 14, 20, Ink.Dim);
        float small = ink.TextScale;
        ink.TextScale *= 1.4f;  // the big fonts force capitals, and the code's last letter is small: "F0a"
        ink.Write(code == "" ? "NORMAL" : code, 52, 20, colour, GUIStyle.MonospacedFont, maxWidth: 74);
        ink.TextScale = small;
        bool lookOnly = !Qualified(Character.Controlled);
        float right = lookOnly || ManualOverride || code != "" ? 124 : 0, more = adviceMore > 0 ? 44 : 0;
        ink.Write(code == "" ? "" : title, 136, 20, colour, GUIStyle.SubHeadingFont, maxWidth: w - 150 - right - more);
        if (more > 0) { ink.Write($"+{adviceMore}", w - 14 - right, 20, new Color(255, 186, 60), GUIStyle.SubHeadingFont, align: 1, maxWidth: more - 6); }
        if (lookOnly) { ink.Write("LOOK ONLY", w - 14, 20, Ink.Red, align: 1, maxWidth: right - 10); }
        else if (ManualOverride) { ink.Write("CREW OVERRIDE", w - 14, 20, Ink.Amber, align: 1, maxWidth: right - 10); }
        else if (code != "") { ink.Write($"SKALA: ADV {code}", w - 14, 20, Ink.Dim, align: 1, maxWidth: right - 10); }
    }

    void UpdateAdvice(float deltaTime, GUICustomComponent c)
    {
        if (Plant is not Plant p) { return; }
        var codes = Alarms.AllAdvice(this, p).Select(a => a.Code).ToList();
        adviceAcked.RemoveWhere(code => !codes.Contains(code));  // cleared: it may come back and call again
        adviceMore = Math.Max(0, codes.Count - 1);
        if (GUI.MouseOn == c && PlayerInput.PrimaryMouseButtonClicked())
        {
            ShowPage(TerminalPage);
            Run("ADV ALL");
            Acknowledge();
        }
    }

    // An urgent advice nobody has looked at yet: the console beeps softly while it blinks.
    public bool AdviceCalling(Plant p)
    {
        var (code, _, _, urgent) = StableAdvice(p);
        return urgent && !adviceAcked.Contains(code);
    }

    (string Code, string Title, string Text, bool Urgent) adviceShown;
    string adviceNext = "";
    double adviceSince;

    // A different code has to stay the pick for 2 s before it replaces the shown one (urgent ones at once),
    // so it doesn't flicker while the rods move.
    public (string Code, string Title, string Text, bool Urgent) StableAdvice(Plant p)
    {
        var now = Alarms.Advice(this, p);
        if (now.Code == adviceShown.Code || adviceShown.Title == null || now.Urgent) { adviceShown = now; adviceNext = now.Code; }
        else if (now.Code != adviceNext) { adviceNext = now.Code; adviceSince = Timing.TotalTime; }
        else if (Timing.TotalTime - adviceSince > 2) { adviceShown = now; }
        return adviceShown;
    }

    // ---- CORE MAP (design/49): the rods and the core's numbers on the left, the map in the middle with its quarters numbered
    // like the canister slots, the canisters and the last ten minutes on the right. Hovering a quarter or a canister outlines
    // both. ----
    void DrawCoreMap(SpriteBatch sb, GUICustomComponent c)
    {
        if (Plant is not Plant p) { return; }
        var ink = new Ink(sb, c.Rect, Math.Max(1500, 560f * c.Rect.Width / Math.Max(1, c.Rect.Height)), 560).Scaled(0.85f, 1.3f);
        float W = ink.Area.Width / ink.Scale, mid = W / 2 + 40;
        const float cell = 46, cy = 260;
        Color white = new(236, 240, 238);

        // Left: the central rod and the bank, a white arrow where the bank is going.
        float lx = 34, top = 72, bottom = 452;
        if (blackout)
        {
            // No power: dead glass, only the hardware shows.
            for (int k = 0; k < 2; k++) { ink.Art(ConsoleArt.Bezel, lx + 22 + k * 120, top - 6, lx + 58 + k * 120, bottom + 6); }
            float dx = lx + 290, dw = Math.Min(250, mid - 236 - dx - 16);
            for (int i = 0; i < 8 && dw > 150; i++) { ink.Art(ConsoleArt.Bezel, dx, 56 + i * 44, dx + dw, 92 + i * 44); }
            ink.Circle(mid, cy, 222, new Color(10, 12, 13), filled: true);
            ink.Circle(mid, cy, 222, new Color(70, 76, 78), 4);
            for (int i = 0; i < FuelSlots; i++) { ink.Art(ConsoleArt.Bezel, W - 470, 50 + i * 58, W - 30, 100 + i * 58); }
            ink.Art(ConsoleArt.Bezel, W - 470, 312, W - 30, 540);
            return;
        }
        ink.Write("RODS", lx, 28, white, GUIStyle.SubHeadingFont);
        ink.Write("% out", lx, 48, Ink.Dim);
        (string name, double at, double target, Color colour)[] banks =
            [("CENTRAL", p.ShutdownBank, p.ShutdownBankOut ? 1 : 0, Ink.Green), ("BANK R1-R4", p.ControlBank, p.Automation || p.RodTarget < 0 ? p.ControlBank : p.RodTarget, Ink.Amber)];
        for (int k = 0; k < banks.Length; k++)
        {
            float bx = lx + 40 + k * 120;
            var (name, at, target, colour) = banks[k];
            ink.Art(ConsoleArt.Bezel, bx - 18, top - 6, bx + 18, bottom + 6);
            float fill = bottom - (bottom - top) * (float)Math.Clamp(at, 0, 1);
            if (fill < bottom - 1) { ink.Box(bx - 12, fill, bx + 12, bottom, colour * 0.8f); ink.Box(bx - 12, fill, bx + 12, fill + 4, Color.Lerp(colour, Color.White, 0.4f)); }
            float ty = bottom - (bottom - top) * (float)Math.Clamp(target, 0, 1);
            if (Math.Abs(ty - fill) > 3)
            {
                ink.Line(bx - 18, ty, bx + 18, ty, white, 1.5f);
                ink.Line(bx + 20, ty, bx + 30, ty - 6, white, 2);
                ink.Line(bx + 20, ty, bx + 30, ty + 6, white, 2);
            }
            for (int t = 0; t <= 4; t++)
            {
                float y = bottom - (bottom - top) * t / 4;
                ink.Line(bx - 26, y, bx - 20, y, new Color(110, 118, 118), 1);
                ink.Write($"{t * 25}", bx - 30, y, Ink.Dim, align: 1);
            }
            ink.Write(name, bx, bottom + 24, Ink.Text, align: 0, maxWidth: 116);
            ink.Write($"{at * 100:0}", bx, bottom + 46, colour, GUIStyle.MonospacedFont, 0);
        }
        ink.Write(p.Automation ? "AUTO holds the rods" : p.RodBlock ? "ROD BLOCK" : "white mark: where the bank is going", lx, bottom + 76,
            p.RodBlock ? Ink.Amber : Ink.Dim, maxWidth: 270);

        float nx = lx + 290, nw = Math.Min(250, mid - 236 - nx - 16);
        (string name, string value, Color colour)[] numbers =
        [
            ("POWER", PanelPower(p) is > 1e-5 and < 0.1 ? $"{PanelPower(p) * 100:0.###} %" : $"{PanelPower(p) * 100:0.0} %", Ink.Text),
            ("T-HOT", $"{p.THot:0} °C", p.THot > 320 ? Ink.Red : Ink.Text),
            ("T-COLD", $"{p.TCold:0} °C", Ink.Text),
            ("HOT PELLET", $"{p.HotPelletTemp:0} °C", p.HotPelletTemp > 2000 ? Ink.Red : Ink.Text),
            ("HOT CLADDING", $"{p.HotCladTemp:0} °C", p.HotCladTemp > 630 ? Ink.Red : p.HotCladTemp > 400 ? Ink.Amber : Ink.Text),
            ("TO BOILING", $"{p.SubcoolingMargin:0} °C", p.SubcoolingMargin < 20 ? Ink.Amber : Ink.Text),
            ("XENON", $"{Math.Round(p.XenonReactivity) + 0:0} pcm", Ink.Text),
            ("SPARE", $"{p.SpareReactivity:+0;-0} pcm", p.SpareReactivity < 0 ? Ink.Amber : Ink.Text),
        ];
        if (nw > 150)
        {
            ink.Write("CORE", nx, 28, white, GUIStyle.SubHeadingFont);
            for (int i = 0; i < numbers.Length; i++)
            {
                float y = 56 + i * 44;
                ink.Art(ConsoleArt.Bezel, nx, y, nx + nw, y + 36);
                ink.Write(numbers[i].name, nx + 12, y + 18, Ink.Dim, maxWidth: nw * 0.5f);
                ink.Write(numbers[i].value, nx + nw - 12, y + 18, numbers[i].colour, GUIStyle.MonospacedFont, 1, nw * 0.45f);
            }
        }

        // Which quarter the mouse is on, from the map or a canister card.
        float rx = W - 470, rw = 440;
        int hovered = -1;
        Vector2 m = ink.Mouse;
        if (Vector2.Distance(m, new Vector2(mid, cy)) < 3.7f * cell) { hovered = m.X <= mid + cell / 2 ? (m.Y <= cy + cell / 2 ? 0 : 2) : (m.Y <= cy + cell / 2 ? 1 : 3); }
        for (int i = 0; i < FuelSlots; i++) { if (ink.Over(rx, 50 + i * 58, rx + rw, 100 + i * 58)) { hovered = i; } }

        // Middle: the map.
        ink.Circle(mid, cy, 222, new Color(16, 22, 24), filled: true);
        ink.Circle(mid, cy, 222, new Color(118, 128, 130), 4);
        foreach (var (r, col, temp, label, kind, quarter) in Cartogram(p))
        {
            float x = mid + (col - 4.5f) * cell, y = cy + (r - 4.5f) * cell;
            Color fill = kind == 'B' ? (Breeder > 0 ? new Color(44, 40, 70) : new Color(30, 34, 36)) : kind == 'E' ? new Color(22, 26, 28) : HeatColour(temp);
            bool lit = kind != 'B' && quarter == hovered;
            ink.Box(x + 2, y + 2, x + cell - 2, y + cell - 2, fill, lit ? white : Color.Black * 0.6f, lit ? 1.5f : 1);
            bool bright = fill.R * 0.3f + fill.G * 0.59f + fill.B * 0.11f > 140;
            ink.Write(label, x + cell / 2, y + cell / 2, kind == 'B' ? new Color(170, 160, 220) : bright ? Color.Black : Color.White, align: 0, maxWidth: cell - 8);
        }
        for (int q = 0; q < 4; q++)
        {
            float qx = mid + (q % 2 == 0 ? -160 : 160), qy = cy + (q < 2 ? -160 : 160);
            ink.Circle(qx, qy, 15, new Color(10, 12, 12), filled: true);
            ink.Circle(qx, qy, 15, q == hovered ? white : new Color(130, 140, 140), 1.5f);
            ink.Write($"{q + 1}", qx, qy, white, GUIStyle.SubHeadingFont, 0);
        }
        float sx0 = mid - 200, sx1 = mid + 200, sy = cy + 246;
        for (int k = 0; k < 80; k++) { ink.Box(sx0 + k * (sx1 - sx0) / 80, sy, sx0 + (k + 1) * (sx1 - sx0) / 80 + 0.5f, sy + 10, HeatColour(40 + k * 4)); }
        foreach (int t in new[] { 40, 200, 280, 320, 360 }) { ink.Write($"{t}°", sx0 + (t - 40) / 320f * (sx1 - sx0), sy + 22, Ink.Dim, align: 0); }
        ink.Write($"water °C   ·   1-4 = canister slot   ·   CR central rod   ·   R control rods{(Breeder > 0 ? "   ·   B blanket" : "")}", mid, sy + 40, Ink.Dim, align: 0, maxWidth: 560);

        // Right: the canisters, numbered like the map, then the trend.
        ink.Write("CANISTERS", rx, 28, white, GUIStyle.SubHeadingFont);
        for (int i = 0; i < FuelSlots; i++)
        {
            float y = 50 + i * 58;
            ink.Art(ConsoleArt.Bezel, rx, y, rx + rw, y + 50);
            if (i == hovered) { ink.Box(rx, y, rx + rw, y + 50, Color.Transparent, white, 1.5f); }
            ink.Write($"{i + 1}", rx + 18, y + 25, white, GUIStyle.SubHeadingFont, 0);
            Item? rod = item.OwnInventory?.GetItemAt(i);
            if (rod == null || SlotLocked(i)) { ink.Write(SlotLocked(i) ? "locked: needs hafnium rods" : "empty", rx + 54, y + 25, SlotLocked(i) ? Ink.Amber : Ink.Dim); continue; }
            var fuel = rod.GetComponent<NucFuel>();
            Color colour = FuelColour(rod);
            ink.Box(rx + 36, y + 10, rx + 44, y + 40, colour);
            float left = rod.Condition / rod.MaxCondition;
            ink.Write($"{rod.Name.Replace(" Fuel Canister", "").ToUpperInvariant()}{(rod.Quality > 0 ? $" Q{rod.Quality}" : "")}", rx + 54, y + 16, Ink.Text, maxWidth: 110);
            ink.Write($"{left * 100:0} % left", rx + 54, y + 35, left < 0.2f ? Ink.Amber : Ink.Dim, maxWidth: 110);
            ink.Write("FUEL", rx + 170, y + 15, Ink.Dim);
            Segmented(ink, rx + 170, y + 24, 12, left, colour, 10);
            if (fuel == null) { continue; }
            bool hot = p.Power <= 0.01 && fuel.Heat >= NucFuel.SafeHeat;
            ink.Write(p.Power > 0.01 ? "HEAT" : fuel.HeatState.ToString().ToUpperInvariant(), rx + 330, y + 15, hot ? Ink.Amber : Ink.Dim, maxWidth: 100);
            Segmented(ink, rx + 330, y + 24, 8, fuel.Heat, hot ? Ink.Red : new Color(240, 140, 60), 9);
        }
        ink.Write(Breeder > 0 ? $"BREEDER BLANKET: {Blanket.Count}/2" : "BREEDER BLANKET: NOT FITTED", rx, 290, Breeder > 0 ? Ink.Text : Ink.Dim, maxWidth: rw);

        float gx0 = rx, gy0 = 312, gx1 = rx + rw, gy1 = 540;
        ink.Art(ConsoleArt.Bezel, gx0, gy0, gx1, gy1);
        ink.Write("LAST 10 MIN", gx0 + 10, gy0 + 14, Ink.Dim);
        var last = history.Count > 0 ? history[^1] : default;
        ink.Write($"power {last.power:0} %", gx1 - 110, gy0 + 14, Ink.Green, align: 1);
        ink.Write($"T-avg {last.tAvg:0} °C", gx1 - 10, gy0 + 14, Ink.Amber, align: 1);
        // One grid for both: 0 / 50 / 100 % power on the left, 40 / 200 / 360 °C on the right.
        float span = gy1 - gy0 - 44, px0 = gx0 + 44, px1 = gx1 - 54;
        float Py(float v) => gy1 - 12 - Math.Clamp(v / 100f, 0, 1) * span;
        float Ty(float v) => gy1 - 12 - Math.Clamp((v - 40) / 320f, 0, 1) * span;
        for (int k = 0; k < 3; k++)
        {
            float y = Py(k * 50);
            ink.Line(px0, y, px1, y, Ink.Dim * 0.35f, 1);
            ink.Write($"{k * 50}", px0 - 6, y, Ink.Green * 0.8f, align: 1);
            ink.Write($"{40 + k * 160}", px1 + 6, y, Ink.Amber * 0.8f);
        }
        for (int k = 1; k < history.Count; k++)
        {
            float xa = px0 + (k - 1) * (px1 - px0) / 1199f, xb = px0 + k * (px1 - px0) / 1199f;
            ink.Line(xa, Py(history[k - 1].power), xb, Py(history[k].power), Ink.Green, 2);
            ink.Line(xa, Ty(history[k - 1].tAvg), xb, Ty(history[k].tAvg), Ink.Amber, 2);
        }
        if (history.Count > 0)
        {
            var now = history[^1];
            float x = px0 + (history.Count - 1) * (px1 - px0) / 1199f;
            ink.Circle(x, Py(now.power), 3, Ink.Green, filled: true);
            ink.Circle(x, Ty(now.tAvg), 3, Ink.Amber, filled: true);
        }
    }

    // No power: the panel's glass is dead, only its printed name shows.
    bool DeadPanel(SpriteBatch sb, GUICustomComponent c, string name)
    {
        if (!blackout) { return false; }
        ConsoleArt.Draw(sb, c.Rect, ConsoleArt.Bezel);
        var ink = Strip(sb, c.Rect, 110);
        ink.TextScale *= 1.2f;
        ink.Write(name, 10, 14, new Color(80, 82, 80));
        return true;
    }

    // A bar of lit segments, like the canister cards' FUEL and HEAT.
    static void Segmented(Ink ink, float x, float y, int count, float fraction, Color colour, float w)
    {
        int lit = (int)Math.Round(Math.Clamp(fraction, 0, 1) * count);
        for (int k = 0; k < count; k++) { ink.Box(x + k * (w + 2), y, x + k * (w + 2) + w, y + 12, k < lit ? colour : new Color(30, 36, 36)); }
    }

    public IEnumerable<(int row, int col, double temp, string label, char kind, int quarter)> Cartogram(Plant p)
    {
        for (int r = 0; r < 9; r++)
        {
            for (int c = 0; c < 9; c++)
            {
                int dx = c - 4, dy = r - 4;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                if (dist > 4.6) { continue; }
                int quarter = dx <= 0 ? (dy <= 0 ? 0 : 2) : (dy <= 0 ? 1 : 3);
                if (dist > 3.7) { yield return (r, c, 0, Breeder > 0 ? "B" : "", 'B', quarter); continue; }
                bool fuelled = item.OwnInventory?.GetItemAt(quarter) != null && !SlotLocked(quarter);
                if (!fuelled && (r, c) != (4, 4)) { yield return (r, c, 0, "", 'E', quarter); continue; }
                double temp = p.TCold + (p.THot - p.TCold) * (fuelled ? 1.0 : 0.3) * (0.6 + 0.4 * Math.Exp(-dist / 2.2));
                string label = (r, c) == (4, 4) ? "CR" : (r, c) is (1, 4) or (4, 1) or (7, 4) or (4, 7) ? "R" : $"{temp:0}";
                yield return (r, c, temp, label, 'F', quarter);
            }
        }
    }

    // Water temperature, 40 to 360 °C: deep blue cold, teal at working heat, yellow then red past it.
    static Color HeatColour(double t) =>
        t < 200 ? Color.Lerp(new Color(40, 60, 140), new Color(50, 110, 170), (float)Math.Clamp((t - 40) / 160, 0, 1)) :
        t < 280 ? Color.Lerp(new Color(50, 110, 170), new Color(60, 170, 170), (float)((t - 200) / 80)) :
        t < 320 ? Color.Lerp(new Color(60, 170, 170), new Color(240, 200, 70), (float)((t - 280) / 40)) :
        Color.Lerp(new Color(240, 200, 70), new Color(230, 60, 46), (float)Math.Clamp((t - 320) / 40, 0, 1));

    public static bool ScramLampLit(Alarms.Lamp state) => state switch
    {
        Alarms.Lamp.Near => Timing.TotalTime % 1.6 < 1.0,
        Alarms.Lamp.PreTrip => Timing.TotalTime % 0.5 < 0.3,
        Alarms.Lamp.Tripped => true,
        _ => false,
    };

    // The ALARMS page (design/49): all 34 windows, the eight from the top row among them, grouped reactor, core, coolant,
    // turbine, power, the rest. The top row's FUEL LOW is LOW FUEL here.
    static readonly string[] AlarmOrder =
    [
        "SCRAM", "PRE-TRIP", "HIGH POWER", "HIGH SUR", "ROD BLOCK", "OVERHEAT", "HIGH TEMP", "LOW SUBCOOL", "NO MARGIN", "LOW FUEL",
        "COOLANT LOW", "LOW FLOW", "PZR PRESSURE", "PORV OPEN", "SAFETY INJECTION", "PUMP POWER", "DIRTY COOLANT", "TURBINE TRIP", "TURBINE OFF",
        "TURBINE RUNBACK", "SG LEVEL LOW", "STEAM DUMP OPEN", "ON ACCUMULATOR", "ACCUMULATOR LOW", "HIGH VOLTS", "ON BATTERY", "BATTERY LOW",
        "PLANT FAULT", "RADIATION", "FAILED FUEL", "FIRE", "XENON TRANSIENT", "MAINT", "BATTLE SHORT",
    ];

    IEnumerable<(string, Alarms.Level, AlarmPoint)> AlarmPageTiles()
    {
        foreach (string name in AlarmOrder)
        {
            int i = Alarms.Index(name);
            if (i >= 0) { yield return (name, Alarms.Tiles[i].Level, Board[i]); continue; }
            i = Array.FindIndex(Alarms.Main, a => a.Name == name);
            if (i >= 0) { yield return (name, Alarms.Main[i].Level, MainBoard[i]); }
        }
    }

    // Acknowledging also quiets the advice that's up: it stops flashing and pointing until it clears and comes back.
    public void Acknowledge()
    {
        foreach (var point in Board.Concat(MainBoard)) { point.Acknowledge(); }
        if (Plant is Plant p) { adviceAcked.UnionWith(Alarms.AllAdvice(this, p).Select(a => a.Code)); }
    }

    static GUILayoutGroup Row(GUILayoutGroup parent, float height) =>
        new(new RectTransform(new Vector2(1f, height), parent.RectTransform), isHorizontal: true, childAnchor: Anchor.CenterLeft) { Stretch = true, RelativeSpacing = 0.01f };

    void Act(Do what, bool on) => Act(what, on ? 1f : 0f);

    void Act(Do what, float value = 0f)
    {
        if (!AnyoneMay(what) && !Qualified(Character.Controlled))
        {
            GUI.AddMessage("Not qualified: Engineer, Mechanic, Electrical 50, or Captain's Crew Override required", GUIStyle.Red);
            return;
        }
        Net.Act(item, (byte)what, value);
    }

    internal static string LastClick = "";  // for the click self-test
    static void Click(string sound) => LastClick = sound + (ShipAlarms.Play(sound, 0.6f) == null ? " (silent)" : "");

    // The objective list in the top right corner would show through the console: hidden while it's up.
    [HarmonyPatch]
    static class NoObjectivesOverTheConsole
    {
        static readonly Type? Manager = AccessTools.TypeByName("Barotrauma.ObjectiveManager");
        static readonly System.Reflection.FieldInfo? List = Manager == null ? null : AccessTools.Field(Manager, "objectiveGroup");

        static bool Prepare() => List != null;

        static System.Reflection.MethodBase TargetMethod() => AccessTools.Method(Manager, "AddToGUIUpdateList");

        static void Prefix()
        {
            if (List!.GetValue(null) is GUIComponent list)
            {
                list.Visible = Character.Controlled?.SelectedItem?.GetComponent<NucReactor>() is not { console.Visible: true };
            }
        }
    }

    public override void UpdateHUDComponentSpecific(Character character, float deltaTime, Camera cam)
    {
        base.UpdateHUDComponentSpecific(character, deltaTime, cam);
        RefreshConsole(deltaTime);
    }

    public void RefreshConsole(float deltaTime = 0f)
    {
        if (console == null) { return; }
        console.Visible = FullMode && Plant != null;
        if (vanillaPanel != null) { vanillaPanel.Visible = !console.Visible; }
        if (helpButton != null) { helpButton.Visible = !console.Visible; }
        FitFrame();
        MoveSlots(console.Visible);
        if (Plant is not Plant p) { return; }
        if (p.RodTarget < 0) { p.RodTarget = p.ControlBank; }

        foreach (var refresh in refreshers) { refresh(p); }
        if (blackout) { terminalOn = false; }  // SKALA boots again when power is back
        else if (console.Visible && page == TerminalPage) { BootTerminal(); }
        if (console.Visible && page == TerminalPage && terminalOn && terminalBoot < 2f) { humSeen = Timing.TotalTime; }
    }

    partial void RecordHistory(Plant p, float deltaTime)
    {
        if ((historyTimer -= deltaTime) > 0f) { return; }
        historyTimer = 0.5f;
        history.Add(((float)p.Power * 100f, (float)p.TAvg, (float)p.THot));
        if (history.Count > 1200) { history.RemoveAt(0); }
    }

}
