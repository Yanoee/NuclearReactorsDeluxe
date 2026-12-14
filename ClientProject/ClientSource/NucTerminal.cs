using System.Globalization;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Barotrauma.Sounds;
using ReactorSim;

namespace NuclearReactorsDeluxe;

// The SKALA tab: an old green phosphor plant computer (after the SKALA computers of RBMK control rooms). It always shows
// the true numbers, so it's where you check a drifting sensor. Six pages (F1-F6 in the header) over a command line that
// runs the whole plant, every switchboard control included (design/30, 41), and reads the advice codes (ADV). The canvas takes the panel's shape, so there are no
// side bars, and all text is one size that grows with the screen.
public partial class NucReactor
{
    static readonly Color Phosphor = new(60, 255, 110), PhosphorDim = new(24, 110, 48), Glass = new(2, 10, 5);
    static readonly string[] TerminalPages = ["CORE", "TREND", "REACT", "HEAT", "POWER", "LOG"];
    const float BootTime = 6f;  // as long as the ui_boot sound: the drive spinning up and seeking
    const float ScreenH = 380, LineH = 19, AnswersTop = 240, PromptY = 360;  // about a unit a pixel at 1080p
    const int AnswerLines = 5;
    // The boot runs on the clock: switching tabs or closing the console doesn't pause it.
    double bootStart = -99;
    float terminalBoot => (float)(bootStart + BootTime - Timing.TotalTime);
    bool terminalOn;
    int terminalPage, skalaScroll, recallAt;
    GUITextBox? prompt;
    readonly List<string> recall = [];
    readonly List<string> skalaOut = [];

    void BuildTerminal(GUIFrame page)
    {
        var screen = new GUICustomComponent(new RectTransform(Vector2.One, page.RectTransform), DrawTerminal, UpdateTerminal);
        prompt = new GUITextBox(new RectTransform(new Point(100, 24), screen.RectTransform, Anchor.TopLeft), "", Color.Transparent, GUIStyle.MonospacedFont,
            style: "GUITextBoxNoStyle", createPenIcon: false) { MaxTextLength = 60, CaretColor = Color.Transparent };
        prompt.TextBlock.Visible = false;  // the style colours the text in again after the constructor: SKALA draws it itself
        prompt.OnTextChanged += (_, _) => { ShipAlarms.Play("ui_key", 0.25f); return true; };
        prompt.OnEnterPressed = (box, text) =>
        {
            string line = text.Replace("\t", "").Trim();
            if (line != "")
            {
                recall.Remove(line);
                recall.Add(line);
                if (recall.Count > 10) { recall.RemoveAt(0); }
                recallAt = recall.Count;
                Run(line);
                Click("ui_key");
            }
            box.Text = "";
            return true;
        };
        // UP and DOWN go through the last commands; TAB finishes the command word, or lists what it could be.
        prompt.OnKeyHit += (box, key) =>
        {
            if (key == Keys.Tab)
            {
                string typed = box.Text.Replace("\t", "").TrimStart();
                string first = typed.Split(' ')[0].ToUpperInvariant();
                var fits = Words.Where(cmd => first != "" && cmd.StartsWith(first)).ToList();
                if (fits.Count == 1) { box.Text = fits[0] + (typed.Contains(' ') ? typed[typed.IndexOf(' ')..] : " "); }
                else
                {
                    box.Text = typed;
                    if (fits.Count > 1) { skalaOut.Add(string.Join("  ", fits)); skalaScroll = 0; }
                }
                box.CaretIndex = box.Text.Length;
                return;
            }
            if (recall.Count == 0 || key is not (Keys.Up or Keys.Down)) { return; }
            recallAt = Math.Clamp(recallAt + (key == Keys.Up ? -1 : 1), 0, recall.Count);
            box.Text = recallAt < recall.Count ? recall[recallAt] : "";
        };
    }

    void Run(string line)
    {
        skalaOut.Add("> " + line.ToUpperInvariant());
        skalaOut.AddRange(Command(line).Split('\n', StringSplitOptions.RemoveEmptyEntries));
        if (skalaOut.Count > 200) { skalaOut.RemoveRange(0, skalaOut.Count - 200); }
        skalaScroll = 0;
    }

    static readonly string[] Words =
    [
        "STATUS", "POWER", "HEAT", "FUEL", "WATER", "FAULTS", "ADV", "ACK", "TEST", "ID", "HELP", "MAINT", "EXCHANGE", "ROD", "FLOW",
        "TURB", "STOP", "SCRAM", "RESET", "AUTO", "CTR", "OVERDRIVE", "PUMP", "ACCUM", "BATTLE", "GEN", "SHIP", "VENTS", "FIRE", "SEA",
    ];

    // HELP in pages, by what you're doing. HELP 2 turns the page.
    static readonly (string Title, string[] Rows)[] HelpPages =
    [
        ("PLANT", ["STATUS | ROD n | FLOW n | TURB n", "TURB START|TRIP | CTR ROD OUT|IN | STOP | SCRAM | RESET", "AUTO ON|OFF | AUTO TAVG n | PUMP A|B|ALL OFF|SLOW|FAST"]),
        ("FUEL AND WATER", ["FUEL | MAINT ON|OFF", "WATER | EXCHANGE | HEAT", "SEA FLOOD CONFIRM"]),
        ("POWER", ["POWER | GEN START|STOP | SHIP ON|OFF", "ACCUM HOLD|AUTO | OVERDRIVE ON|OFF", "BATTLE SHORT ON|OFF"]),
        ("FAULTS AND ALARMS", ["ADV | ADV ALL | ADV <CODE> | ACK", "FAULTS | TEST R|S|P|G|T | ID <CODE>", "VENTS OPEN|SHUT | FIRE ARM|DISARM|RELEASE|ABORT"]),
    ];

    static string HelpPage(int page)
    {
        page = Math.Clamp(page, 1, HelpPages.Length);
        var (title, rows) = HelpPages[page - 1];
        string next = page < HelpPages.Length ? $"HELP {page + 1}: NEXT PAGE" : "HELP 1: FIRST PAGE";
        return $"HELP  PAGE {page}/{HelpPages.Length}  {title}\n" + string.Join("\n", rows.Select(r => "= " + r)) +
            $"\n{next}.  HELP <WORD>: DETAIL.  TAB FINISHES A WORD";
    }

    // The closest command to a typo, if it's close enough to be the one meant.
    static string? Closest(string word)
    {
        int Distance(string a, string b)
        {
            var d = new int[a.Length + 1, b.Length + 1];
            for (int i = 0; i <= a.Length; i++) { d[i, 0] = i; }
            for (int j = 0; j <= b.Length; j++) { d[0, j] = j; }
            for (int i = 1; i <= a.Length; i++)
            {
                for (int j = 1; j <= b.Length; j++) { d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1)); }
            }
            return d[a.Length, b.Length];
        }
        var best = Words.MinBy(cmd => Distance(word, cmd))!;
        return Distance(word, best) <= Math.Max(1, best.Length / 3) ? best : null;
    }

    // The tube's hum and the box's fan and drive, heard only on the SKALA tab once it's booted. Leaving the tab,
    // closing the console or a blackout clicks the monitor off.
    static SoundChannel? crt, fan;
    static double humSeen;

    public static void UpdateHum()
    {
        bool on = Timing.TotalTime - humSeen < 0.25;
        if (!on && crt != null) { ShipAlarms.Play("skala_off", 0.4f); }
        crt = HumLoop(crt, "skala_crt", on ? 0.2f : 0f);
        fan = HumLoop(fan, "skala_drive", on ? 0.12f : 0f);
    }

    static SoundChannel? HumLoop(SoundChannel? channel, string name, float gain)
    {
        if (gain <= 0f) { channel?.FadeOutAndDispose(); return null; }
        if (channel is { IsPlaying: true }) { return channel; }
        channel = ShipAlarms.Play(name, gain);
        if (channel != null) { channel.Looping = true; }
        return channel;
    }

    Ink TerminalInk(SpriteBatch sb, Rectangle r)
    {
        var ink = new Ink(sb, r, Math.Max(700, ScreenH * r.Width / Math.Max(1, r.Height)), ScreenH);
        ink.TextScale = LineH * 0.8f * ink.Scale / GUIStyle.MonospacedFont.MeasureString("Ay").Y;
        return ink;
    }

    static float Wide(Ink ink) => ink.Area.Width / ink.Scale;

    void UpdateTerminal(float deltaTime, GUICustomComponent c)
    {
        var ink = TerminalInk(null!, c.Rect);
        float W = Wide(ink);
        if (prompt != null)
        {
            Rectangle at = ink.R(52, PromptY - 10, W - 30, PromptY + 10);
            prompt.RectTransform.AbsoluteOffset = at.Location - c.Rect.Location;
            prompt.RectTransform.NonScaledSize = at.Size;
            prompt.Visible = terminalOn && terminalBoot <= 0f;
        }
        if (!terminalOn || terminalBoot > 0f) { return; }
        if (GUI.MouseOn != c && GUI.MouseOn != prompt) { return; }
        int most = Math.Max(0, skalaOut.Count - AnswerLines);
        if (PlayerInput.ScrollWheelSpeed != 0) { skalaScroll = Math.Clamp(skalaScroll + Math.Sign(PlayerInput.ScrollWheelSpeed) * 2, 0, most); }
        if (PlayerInput.KeyHit(Keys.PageUp)) { skalaScroll = Math.Min(most, skalaScroll + AnswerLines - 1); }
        if (PlayerInput.KeyHit(Keys.PageDown)) { skalaScroll = Math.Max(0, skalaScroll - AnswerLines + 1); }
        if (!PlayerInput.PrimaryMouseButtonClicked()) { return; }
        for (int i = 0; i < TerminalPages.Length; i++)
        {
            var (x0, x1) = PageKey(ink, i);
            if (ink.Over(x0, 4, x1, 28)) { terminalPage = i; Click("ui_key"); return; }
        }
        prompt?.Select();
    }

    // The F-keys sit at the right of the header row, left of the clock.
    (float, float) PageKey(Ink ink, int i)
    {
        float right = Wide(ink) - 150;
        for (int k = TerminalPages.Length - 1; k > i; k--) { right -= ink.Measure($"F{k + 1} {TerminalPages[k]}", GUIStyle.MonospacedFont) + 30; }
        return (right - ink.Measure($"F{i + 1} {TerminalPages[i]}", GUIStyle.MonospacedFont) - 20, right);
    }

    void DrawTerminal(SpriteBatch sb, GUICustomComponent c)
    {
        if (Plant is not Plant p) { return; }
        var ink = TerminalInk(sb, c.Rect);
        float W = Wide(ink);
        if (!terminalOn) { ink.Box(0, 0, W, ScreenH, new Color(6, 8, 7)); return; }  // no power: dead glass
        ink.Box(0, 0, W, ScreenH, Glass);
        float flicker = 0.93f + 0.07f * MathF.Sin((float)Timing.TotalTime * 53f) * MathF.Sin((float)Timing.TotalTime * 7f);
        var font = GUIStyle.MonospacedFont;

        void Say(string text, float x, float y, bool bright = true, int align = -1)
        {
            Color color = (bright ? Phosphor : PhosphorDim) * flicker;
            float room = align < 0 ? W - 24 - x : align > 0 ? x - 24 : W - 48;
            ink.Write(text, x + 1, y + 1, color * 0.25f, font, align, room);  // a little bloom
            ink.Write(text, x, y, color, font, align, room);
        }

        if (terminalBoot > 0f)
        {
            float t = BootTime - terminalBoot;
            if (t < 0.5f) { Scanlines(ink); return; }  // the tube warming up
            int kb = Math.Min(64, (int)((t - 0.5f) * 64));
            string[] boot = ["NUC-SKALA v2.1  (C) BOAT SYSTEMS", $"MEMORY TEST ...... {kb,2}K {(kb == 64 ? "OK" : "")}", "DRIVE A: ......... SEEK OK",
                "LOADING NUCOS 3.3 ...", "CORE CARTOGRAM ... LOADED", "SENSOR SCAN ...... 214 POINTS", "PLANT LINK ....... ONLINE", "READY"];
            int lines = t < 1.6f ? 2 : Math.Min(boot.Length, 2 + (int)((t - 1.6f) / 0.45f));
            for (int i = 0; i < lines; i++) { Say(boot[i], 30, 30 + i * 24); }
            if (Timing.TotalTime % 0.8 < 0.4) { ink.Box(30, 30 + lines * 24 - 8, 42, 30 + lines * 24 + 8, Phosphor * flicker); }
            Scanlines(ink);
            return;
        }

        Say("SKALA", 30, 16);
        for (int i = 0; i < TerminalPages.Length; i++)
        {
            var (x0, x1) = PageKey(ink, i);
            bool on = i == terminalPage, hover = ink.Over(x0, 4, x1, 28);
            ink.Box(x0, 4, x1, 28, on ? Phosphor * flicker : Color.Transparent, (hover || on ? Phosphor : PhosphorDim) * flicker, 1);
            ink.Write($"F{i + 1} {TerminalPages[i]}", (x0 + x1) / 2, 16, on ? Glass : Phosphor * flicker, font, 0);
        }
        Say($"{TimeSpan.FromSeconds(p.Time):hh':'mm':'ss}", W - 30, 16, align: 1);
        ink.Line(30, 34, W - 30, 34, PhosphorDim * flicker, 2);

        float col = Math.Min(W * 0.55f, 560);  // where the right-hand numbers line up
        // The newest alarms and the advice, at the right of CORE and HEAT.
        void Corner(float ax)
        {
            var (code, title, _, urgent) = StableAdvice(p);
            Say("ADVICE", ax, 52, false);
            Say(code == "" ? title : $"{code}  {title}", ax, 73, !urgent || adviceAcked.Contains(code) || Timing.TotalTime % 1 < 0.6);
            Say("ALARMS", ax, 105, false);
            var newest = Alarms.Tiles.Select((t, i) => (t, point: Board[i])).Where(a => a.t.Level != Alarms.Level.White && a.point.Up).Take(4).ToList();
            for (int i = 0; i < newest.Count; i++) { Say(newest[i].t.Name, ax, 126 + i * 21, !newest[i].point.Acked); }
            if (newest.Count == 0) { Say("NONE", ax, 126, false); }
        }
        // A text bar meter, [#####.....], as an old line printer would draw it.
        static string Bar(double fraction, int cells) => "[" + new string('#', (int)Math.Round(Math.Clamp(fraction, 0, 1) * cells)).PadRight(cells, '.') + "]";
        float right = W - 250;
        switch (terminalPage)
        {
            case 0:
                (string, string)[] rows =
                [
                    ("T-HOT / T-COLD", $"{p.THot:0.0} / {p.TCold:0.0} C"),
                    ("T-AVG (TRUE)", $"{p.TAvg:0.0} C   AUTO SET {p.TAvgSetpoint:0} C"),
                    ("PRIMARY", $"{p.PrimaryPressure:0.00} MPA   FLOW {p.Flow * 100:0} %"),
                    ("SUBCOOLING", $"{p.SubcoolingMargin:0} C   MARGIN {p.HeatRemovalMargin:0.00}"),
                    ("SG LEVEL / STEAM", $"{p.SteamGeneratorLevel:0} %   {p.SteamPressure:0.00} MPA"),
                    ("POWER (TRUE)", $"{(p.Power is > 1e-5 and < 0.1 ? $"{p.Power * 100:0.###}" : $"{p.Power * 100:0.0}")} %   SUR {p.StartupRate:+0.00;-0.00} DPM"),
                    ("HOT PELLET / CLAD", $"{p.HotPelletTemp:0} / {p.HotCladTemp:0} C"),
                    ("RODS / CENTRAL", $"{p.ControlBank * 100:0} % OUT   {(p.ShutdownBank >= 0.998 ? "OUT" : p.ShutdownBank <= 0.002 ? "IN" : $"{p.ShutdownBank * 100:0} %")}"),
                ];
                for (int i = 0; i < rows.Length; i++) { Say(rows[i].Item1, 40, 52 + i * 20, false); Say(rows[i].Item2, 240, 52 + i * 20); }
                // The channel check: SKALA against the console's own instruments.
                float cx = 620;
                if (cx + 300 < right)
                {
                    Say("CHANNEL CHECK", cx, 52, false);
                    var checks = new List<string>();
                    if (SensorDrift > 0) { checks.Add($"CONSOLE T-AVG READS +{SensorDrift:0} C HIGH"); }
                    if (PowerChannelLow) { checks.Add("CONSOLE POWER CHANNEL READS LOW"); }
                    if (p.PreTrip != "") { checks.Add($"PRE-TRIP: {Alarms.PreTripText(p)}"); }
                    if (checks.Count == 0) { checks.Add("ALL CHANNELS AGREE"); }
                    for (int i = 0; i < checks.Count; i++) { Say(checks[i], cx, 73 + i * 21, checks[i] != "ALL CHANNELS AGREE"); }
                    Say("FAULTS", cx, 147, false);
                    var faults = FaultList.Take(2).ToList();
                    for (int i = 0; i < faults.Count; i++) { Say(FaultLine(faults[i]), cx, 168 + i * 21, faults[i].State == 'D'); }
                    if (faults.Count == 0) { Say("NONE", cx, 168, false); }
                }
                if (right > 700) { Corner(right); }
                break;
            case 1:
                DrawTrend(ink, p, flicker, W);
                break;
            case 2:
                Say("REACTIVITY BALANCE  [PCM]", 40, 48);
                (string, double)[] parts =
                [
                    (p.Canisters == 0 ? "FUEL (NONE)" : $"FUEL ({p.Canisters} x {p.Fuel}, {(1 - p.Burnup) * 100:0} % LEFT)", p.FuelReactivity),
                    ($"RODS ({p.ControlBank * 100:0} % OUT, CENTRAL {(p.ShutdownBankOut ? "OUT" : "IN")})", p.RodReactivity),
                    ("XENON", p.XenonReactivity), ("FUEL TEMPERATURE (DOPPLER)", p.DopplerReactivity), ("WATER TEMPERATURE", p.ModeratorReactivity),
                    ("STEAM VOIDS", p.VoidReactivity), ("BORON", p.Boron),
                ];
                for (int i = 0; i < parts.Length; i++) { Say(parts[i].Item1, 40, 70 + i * 19, false); Say($"{parts[i].Item2:+0;-0;0}", col, 70 + i * 19, align: 1); }
                float ny = 70 + parts.Length * 19;
                ink.Line(40, ny - 8, col, ny - 8, PhosphorDim * flicker, 1);
                Say("NET", 40, ny + 4);
                Say($"{p.Reactivity:+0;-0;0}  {(Math.Abs(p.Reactivity) < 20 ? "CRITICAL" : p.Reactivity > 0 ? "RISING" : "FALLING")}", col, ny + 4, align: 1);
                Say($"ALL RODS OUT: {p.SpareReactivity:+0;-0}", col + 60, 70);
                Say($"MARGIN {MarginWord(p).Word} ({p.MarginUsed * 100:0} %)", col + 60, 112, p.MarginUsed > 0.85);
                if (p.SpareReactivity < 0) { Say("WON'T GO CRITICAL", col + 60, 91); }
                break;
            case 3:
                // HEAT: what the core makes against where it goes, in % of full power.
                double heatIn = Alarms.HeatIn(p), heatOut = Alarms.HeatOut(p), rated = Plant.RatedHeat;
                float trend = history.Count > 10 ? (history[^1].tAvg - history[^11].tAvg) / 5f * 60f : 0f;  // °C per minute
                Say("HEAT IN", 40, 52, false);
                Say($"{Bar(heatIn / 120, 30)} {heatIn,5:0} %", 200, 52);
                Say("HEAT OUT", 40, 73, false);
                Say($"{Bar(heatOut / 120, 30)} {heatOut,5:0} %", 200, 73);
                string word = Math.Abs(trend) < 0.5f ? "STEADY" : trend > 0 ? "RISING" : "FALLING";
                Say($"CORE {word} {trend:+0.0;-0.0} C/MIN", 40, 100, word == "STEADY" || Timing.TotalTime % 1 < 0.6);
                (string, double)[] flows =
                [
                    ("OF IT DECAY HEAT", p.DecayHeat.Sum() * 100), ("TO THE STEAM GENERATOR", p.SteamGeneratorHeat / rated * 100),
                    ("TO THE TURBINE", p.TurbineHeat / rated * 100), ("DUMPED TO THE CONDENSER", p.DumpHeat / rated * 100),
                    ("INTO THE ACCUMULATOR", p.ChargeHeat / rated * 100),
                ];
                for (int i = 0; i < flows.Length; i++)
                {
                    Say(flows[i].Item1, 40, 128 + i * 19, false);
                    Say($"{flows[i].Item2:0.0} %", 400, 128 + i * 19, align: 1);
                }
                if (right > 700) { Corner(right); }
                break;
            case 4:
                // POWER: the electrical side. The sub's batteries and its biggest loads.
                (string, string)[] lines =
                [
                    ("GENERATOR", $"{p.ElectricOutput * Scale:0} KW   VOLTS {p.Voltage:0.00}"),
                    ("TO THE SUB", $"{p.GridOutput * Scale:0} KW   LOAD {Load:0} KW"),
                    ("PLANT PUMPS", $"{p.HouseLoad * Scale:0} KW FROM {PowerSource}"),
                    ("REACTOR BATTERY", $"{p.Battery * 100:0} %"),
                    ("ACCUMULATOR", AccumulatorLevel > 0 ? $"{p.Accumulator * 100:0} %  {AccumulatorState(p)}" : "NOT FITTED"),
                    ("EMERG. GENERATOR", $"{(GeneratorRunning ? "RUNNING" : "STOPPED")}, ABOUT {GeneratorTanks.Sum(t => t.Condition / t.MaxCondition) * 6:0} MIN FUEL"),
                ];
                for (int i = 0; i < lines.Length; i++) { Say(lines[i].Item1, 40, 52 + i * 20, false); Say(lines[i].Item2, 230, 52 + i * 20); }
                var batteries = SubBatteries().ToList();
                float bx = Math.Max(620, W * 0.45f), lx = Math.Max(bx + 300, W * 0.72f);
                Say($"SUB BATTERIES ({batteries.Count})", bx, 52, false);
                for (int i = 0; i < Math.Min(7, batteries.Count); i++)
                {
                    Say($"{Bar(batteries[i].ChargePercentage / 100, 10)} {batteries[i].ChargePercentage,3:0} %", bx, 73 + i * 19);
                }
                if (batteries.Count == 0) { Say("NONE ON THE GRID", bx, 73); }
                if (lx + 200 < W)
                {
                    Say("BIGGEST LOADS  KW", lx, 52, false);
                    var loads = BiggestLoads();
                    for (int i = 0; i < loads.Count; i++)
                    {
                        Say(loads[i].Name.ToUpperInvariant(), lx, 73 + i * 19);
                        Say($"{loads[i].kW:0}", W - 40, 73 + i * 19, align: 1);
                    }
                }
                break;
            default:
                // The alarms up now, then the event log under them: the only place with the plant's history.
                var up = Alarms.Tiles.Select((t, i) => (t, point: Board[i])).Where(a => a.t.Level != Alarms.Level.White && a.point.Up).Take(4).ToList();
                Say(up.Count == 0 ? "ALARMS: NONE" : "ALARMS", 40, 48);
                for (int i = 0; i < up.Count; i++)
                {
                    var (t, point) = up[i];
                    Say($"{t.Name}{(point.Count > 1 ? $" x{point.Count}" : "")}", 60, 68 + i * 19, !point.Acked);
                    Say(!point.Active ? "CLEARED" : point.Acked ? "ACK" : "NEW", col, 68 + i * 19, !point.Acked, align: 1);
                }
                float top = 68 + Math.Max(1, up.Count) * 19;
                ink.Line(40, top - 6, W - 40, top - 6, PhosphorDim * flicker, 1);
                Say("LOG", 40, top + 6, false);
                var log = EventLog.TakeLast((int)((226 - top) / 19)).ToList();
                for (int i = 0; i < log.Count; i++) { Say(log[i], 90, top + 6 + i * 19, i == log.Count - 1); }
                if (log.Count == 0) { Say("NO EVENTS", 90, top + 6); }
                break;
        }

        // The command line: the answers (wheel or PgUp/PgDn scrolls them), then the prompt.
        ink.Line(30, 228, W - 30, 228, PhosphorDim * flicker, 1);
        int end = skalaOut.Count - skalaScroll;
        var shown = skalaOut.Skip(Math.Max(0, end - AnswerLines)).Take(Math.Min(AnswerLines, end)).ToList();
        for (int i = 0; i < shown.Count; i++) { Say(shown[i], 30, AnswersTop + i * LineH, shown[i].StartsWith(">") || (skalaScroll == 0 && i == shown.Count - 1)); }
        if (skalaScroll > 0) { Say($"-- {skalaScroll} MORE BELOW --", W - 30, AnswersTop + (AnswerLines - 1) * LineH, false, 1); }
        ink.Line(30, PromptY - 15, W - 30, PromptY - 15, PhosphorDim * flicker * 0.6f, 1);
        Say(">", 34, PromptY);
        string typed = prompt?.Text.ToUpperInvariant() ?? "";
        if (typed == "") { Say("HELP", 52, PromptY, false); }
        else { Say(typed, 52, PromptY); }
        if (prompt is { Selected: true } && Timing.TotalTime % 1.0 < 0.55)
        {
            float cx = 52 + ink.Measure(typed[..Math.Min(typed.Length, prompt.CaretIndex)], font);
            ink.Box(cx, PromptY - 8, cx + ink.Measure("M", font), PromptY + 8, Phosphor * flicker);
        }
        Scanlines(ink);
    }

    void DrawTrend(Ink ink, Plant p, float flicker, float W)
    {
        float x0 = 80, y0 = 62, x1 = W - 40, y1 = 214;
        ink.Write("T-AVG [C] ----    POWER [%] ....    LAST 10 MIN", x0, 46, Phosphor * flicker, GUIStyle.MonospacedFont);
        ink.Box(x0, y0, x1, y1, Color.Transparent, PhosphorDim * flicker, 1);
        // The scale follows the data in steps of 20, at least 100 tall, so a heat-up from cold shows too.
        float low = history.Count == 0 ? 240 : MathF.Floor(history.Min(h => h.tAvg) / 20) * 20;
        float top = history.Count == 0 ? 340 : MathF.Max(MathF.Ceiling(history.Max(h => h.tAvg) / 20) * 20, low + 100);
        for (int k = 0; k <= 5; k++)
        {
            float y = y0 + (y1 - y0) * k / 5;
            for (float x = x0; x < x1; x += 14) { ink.Box(x, y, x + 2, y + 2, PhosphorDim * flicker); }
            ink.Write($"{top - k * (top - low) / 5:0}", x0 - 10, y, PhosphorDim * flicker, GUIStyle.MonospacedFont, 1);
        }
        if (history.Count < 2) { ink.Write("NO DATA YET", (x0 + x1) / 2, (y0 + y1) / 2, PhosphorDim * flicker, GUIStyle.MonospacedFont, 0); return; }
        float step = (x1 - x0) / 1199f;
        for (int i = 1; i < history.Count; i++)
        {
            float xa = x1 - (history.Count - i) * step, xb = xa + step;
            float ya = y0 + (top - history[i - 1].tAvg) / (top - low) * (y1 - y0), yb = y0 + (top - history[i].tAvg) / (top - low) * (y1 - y0);
            ink.Line(xa, MathHelper.Clamp(ya, y0, y1), xb, MathHelper.Clamp(yb, y0, y1), Phosphor * flicker, 2);
            if (i % 6 == 0)
            {
                float py = y1 - history[i].power / 120 * (y1 - y0);
                ink.Box(xb - 1, MathHelper.Clamp(py, y0, y1) - 1, xb + 1, MathHelper.Clamp(py, y0, y1) + 1, Phosphor * flicker);
            }
        }
    }

    // ---- SKALA commands. Each one goes through Act like a click on the panel, so the server runs it too. ----
    string Command(string line)
    {
        if (Plant is not Plant p) { return "NO PLANT LINK"; }
        string[] w = line.Trim().ToUpperInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        float Number(int i) => w.Length > i && float.TryParse(w[i].TrimEnd('%', 'C'), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : float.NaN;
        string arg = w.Length > 1 ? w[1] : "";
        bool fireArm = w[0] == "FIRE" && arg is "ARM" or "DISARM";
        if ((fireArm || w[0] is not ("HELP" or "STATUS" or "FAULTS" or "ADV" or "ACK" or "TEST" or "ID" or "POWER" or "HEAT" or "FUEL" or "WATER" or "SCRAM" or "GEN" or "VENTS" or "FIRE"))
            && !Qualified(Character.Controlled))
        {
            return "NOT QUALIFIED (NEEDS ENGINEER, MECHANIC, ELEC 50 OR CAPTAIN OVERRIDE). LOOK ONLY: STATUS, POWER, HEAT, FUEL, WATER, FAULTS, ADV, HELP. ANYONE: SCRAM, GEN, VENTS, FIRE RELEASE/ABORT";
        }
        switch (w[0])
        {
            case "ADV": return Alarms.Read(this, p, arg);
            case "HELP" when int.TryParse(arg, out int page): return HelpPage(page);
            case "HELP" when arg != "": return HelpFor(string.Join(" ", w.Skip(1)));
            case "HELP": return HelpPage(1);
            case "STATUS": return Status(p);
            case "ROD" or "RODS" or "FLOW" or "TURB" or "TURBINE" when !float.IsNaN(Number(1)):
                int lever = w[0].StartsWith("ROD") ? 0 : w[0] == "FLOW" ? 1 : 2;
                if (LeverLocked(p, lever)) { return $"{LeverNames[lever]} LOCKED: {LockReason(p)}"; }
                float value = Math.Clamp(Number(1), lever == 1 ? 5 : 0, 100);
                Act((Do)((int)Do.Rods + lever), value / 100f);
                return $"{LeverNames[lever]} SET TO {value:0} %";
            case "TURB" or "TURBINE" when arg == "START":
                if (!p.CanStartTurbine)
                {
                    return !p.TurbineTripped ? "TURBINE ALREADY RUNNING" : !p.HasPower ? "TURBINE: NO POWER FOR THE PLANT" :
                        p.InletShut ? "TURBINE: THE MAIN STEAM STOP VALVE IS SHUT" :
                        "TURBINE: NEEDS 2 % POWER, 285 C AND 4 MPA OF STEAM";
                }
                Act(Do.StartTurbine);
                return "TURBINE STARTING";
            case "TURB" or "TURBINE" when arg == "TRIP":
                if (p.TurbineTripped) { return "TURBINE ALREADY OFF"; }
                Act(Do.TripTurbine);
                return "TURBINE TRIPPED BY HAND";
            case "AUTO" when !HasRegulator: return "AUTO: REGULATOR NOT FITTED";
            case "AUTO" when arg is "ON" or "OFF":
                Act(Do.Auto, arg == "ON");
                return $"AUTO {arg}" + (arg == "ON" ? $": HOLDING T-AVG AT {p.TAvgSetpoint:0} C" : ": RODS ON THE LEVER");
            case "AUTO" when arg == "TAVG" && !float.IsNaN(Number(2)):
                float set = Math.Clamp(Number(2), 290, 310);
                Act(Do.Setpoint, set);
                return $"AUTO T-AVG SETPOINT {set:0} C" + (set != Number(2) ? " (290-310)" : "");
            case "AUTO": return $"AUTO {(AutoTemp ? "ON" : "OFF")}, SETPOINT {p.TAvgSetpoint:0} C. AUTO ON | AUTO OFF | AUTO TAVG n";
            case "CTR" or "CENTRAL" when w.Length > 2 && w[2] is "OUT" or "IN":
                if (p.Automation || p.ReactorTripped) { return $"CENTRAL ROD LOCKED: {(p.Automation ? "AUTO" : "SCRAM")}"; }
                Act(Do.CentralRod, w[2] == "OUT");
                return $"CENTRAL ROD {(w[2] == "OUT" ? "COMING OUT" : "GOING IN")}";
            case "RESET":
                if (!p.ReactorTripped && PowerOn) { return "NOTHING TO RESET"; }
                Act(Do.Reset);
                return "TRIP RESET" + (p.PreTrip != "" ? $", BUT {p.PreTrip.ToUpperInvariant()} STILL THERE" : "");
            case "ACK":
                Acknowledge();
                return "ALARMS AND ADVICE ACKNOWLEDGED";
            case "FAULTS": return FaultList.Count == 0 ? "NO FAULTS" : string.Join("\n", FaultList.Select(FaultLine));
            case "TEST" when arg.Length == 1:
                Act(Do.Test, arg[0]);
                return LastAnswer;
            case "ID" when arg.Length == 2:
                Act(Do.Identify, Pack(arg));
                return LastAnswer;
            case "ACCUM" when AccumulatorLevel == 0: return "ACCUMULATOR NOT FITTED";
            case "ACCUM" when arg is "HOLD" or "AUTO":
                Act(Do.AccumHold, arg == "HOLD");
                return arg == "HOLD" ? "ACCUMULATOR HOLD: KEEPS ITS CHARGE, WON'T FEED THE TURBINE" : "ACCUMULATOR AUTO: FILLS FROM SPARE STEAM, FEEDS THE TURBINE ON A TRIP";
            case "ACCUM": return $"ACCUMULATOR {p.Accumulator * 100:0} %  {p.AccumulatorPressure:0.0} MPA  {AccumulatorState(p)}";
            case "POWER":
                return $"GENERATOR {p.ElectricOutput * Scale:0} KW  TO SUB {p.GridOutput * Scale:0} KW  LOAD {Load:0} KW  VOLTS {p.Voltage:0.00}\n" +
                    $"PUMPS ON {PowerSource}  REACTOR BATTERY {p.Battery * 100:0} %  EMERG. GEN {(GeneratorRunning ? "RUNNING" : "STOPPED")}";
            case "HEAT": return $"HEAT IN {Alarms.HeatIn(p):0} %  HEAT OUT {Alarms.HeatOut(p):0} %. F4 HEAT HAS THE REST";
            case "SCRAM":
                if (p.ReactorTripped) { return "ALREADY SCRAMMED"; }
                Act(Do.Scram);
                Click("ui_scram");
                return "SCRAM: ALL RODS IN";
            case "STOP" when arg == "CANCEL":
                if (!Stopping) { return "NOT STOPPING"; }
                Act(Do.Stop, false);
                return "STOP CANCELLED";
            case "STOP":
                if (p.ReactorTripped) { return "SCRAMMED ALREADY: THE RODS ARE IN"; }
                Act(Do.Stop, true);
                return "STOPPING: TURBINE OFF, RODS IN, CENTRAL ROD IN. STOP CANCEL TO CANCEL";
            case "PUMP" or "PUMPS" when w.Length > 2 && w[1] is "A" or "B" or "ALL" && Enum.TryParse(w[2], true, out PumpSpeed speed) ||
                                        w.Length == 2 && Enum.TryParse(w[1], true, out speed):
                if (p.Automation) { return "PUMPS: AUTO RUNS THEM. AUTO OFF FIRST"; }
                string which = w.Length > 2 ? w[1] : "ALL";
                if (which != "B") { Act(Do.PumpA, (int)speed); }
                if (which != "A") { Act(Do.PumpB, (int)speed); }
                return $"PUMP{(which == "ALL" ? "S A AND B" : " " + which)} {speed.ToString().ToUpperInvariant()}";
            case "PUMP" or "PUMPS": return $"PUMP A {p.Pumps[0].ToString().ToUpperInvariant()}  PUMP B {p.Pumps[1].ToString().ToUpperInvariant()}. PUMP A|B|ALL OFF|SLOW|FAST";
            case "OVERDRIVE" when arg is "ON" or "OFF":
                if (p.OverdriveCooling) { return "OVERDRIVE COOLING DOWN, WAIT"; }
                Act(Do.Overdrive, arg == "ON");
                return $"OVERDRIVE {arg}";
            case "BATTLE" when arg == "SHORT" && w.Length > 2 && w[2] is "ON" or "OFF":
                Act(Do.BattleShort, w[2] == "ON");
                return w[2] == "ON" ? "BATTLE SHORT ON: NO AUTOMATIC TRIPS" : "BATTLE SHORT OFF: TRIPS ARMED";
            case "GEN" when arg is "START" or "STOP":
                if ((arg == "START") == GeneratorRunning) { return $"GENERATOR ALREADY {(GeneratorRunning ? "RUNNING" : "STOPPED")}"; }
                if (arg == "START" && !GeneratorTanks.Any()) { return "GENERATOR: NO DIESEL IN ITS SLOTS"; }
                Act(Do.Generator);
                return arg == "START" ? "CRANKING THE GENERATOR (IT MAY TAKE A FEW TRIES)" : "GENERATOR STOPPING";
            case "SHIP" when arg is "ON" or "OFF":
                Act(Do.ShipPower, arg == "ON");
                return arg == "ON" ? "SHIP POWER BREAKER SHUT: THE PUMPS MAY USE THE SUB'S BATTERIES" : "SHIP POWER BREAKER OPEN: PUMPS ON TURBINE OR GENERATOR";
            case "VENTS" when arg is "OPEN" or "SHUT":
                Act(Do.CircleWilliam, arg == "SHUT");
                return arg == "SHUT" ? "VENT FLAPS SHUT: CIRCLE WILLIAM SET" : "VENT FLAPS OPEN";
            case "FIRE" when arg is "ARM" or "DISARM":
                Act(Do.AutoRelease, arg == "ARM");
                return $"AUTO RELEASE {(arg == "ARM" ? "ARMED" : "OFF")}";
            case "FIRE" when arg == "RELEASE":
                if (AgentCylinder == null) { return "NO FULL AGENT CYLINDER"; }
                if (SuppressionCountdown >= 0) { return "COUNTDOWN ALREADY RUNNING"; }
                Act(Do.Release);
                return "RELEASE: COUNTDOWN STARTED. FIRE ABORT TO STOP IT";
            case "FIRE" when arg == "ABORT":
                if (SuppressionCountdown < 0) { return "NO COUNTDOWN"; }
                Act(Do.Abort);
                return "RELEASE ABORTED";
            case "FIRE": return $"AUTO RELEASE {(SuppressionArmed ? "ARMED" : "OFF")}, {Slots(AgentSlot, 2).Count(a => a.Condition > 0)} FULL CYLINDERS";
            case "SEA" when arg == "FLOOD" && w.Length > 2 && w[2] == "CONFIRM":
                if (p.Flooded) { return "ALREADY FLOODED"; }
                Act(Do.Flood);
                return "SEA FLOOD VALVE OPEN. THE CORE IS LOST";
            case "SEA": return "SEA FLOOD WRECKS THE REACTOR FOR GOOD. TYPE SEA FLOOD CONFIRM";
            case "MAINT" when arg == "ON":
                if (p.MaintLeft > 0) { return $"MAINT ALREADY ON, {p.MaintLeft:0} S LEFT"; }
                if (p.MaintCooldown > 0) { return $"MAINT LOCKED FOR {p.MaintCooldown:0} S"; }
                Act(Do.Maint, true);
                return "MAINT ON: 30 S TO MOVE FUEL AT POWER OR START A COOLANT EXCHANGE";
            case "MAINT" when arg == "OFF":
                if (p.MaintLeft <= 0) { return "MAINT IS OFF"; }
                Act(Do.Maint, false);
                return "MAINT OFF";
            case "MAINT":
                return p.MaintLeft > 0 ? $"MAINT ON, {p.MaintLeft:0} S LEFT" : p.MaintCooldown > 0 ? $"MAINT OFF, LOCKED {p.MaintCooldown:0} S" : "MAINT OFF. MAINT ON|OFF";
            case "FUEL":
                var rods = Rods();
                if (rods.Count == 0) { return "CORE EMPTY"; }
                return $"SUB GETS {SubGets(p):0} OF {SubFull:0} KW  MARGIN {MarginWord(p).Word} ({p.MarginUsed * 100:0} % OF THE RODS' HOLD)\n" +
                    string.Join("\n", rods.Select((r, i) => $"{i + 1} {FuelOf(r).ToString().ToUpperInvariant()}  {r.Condition / r.MaxCondition * 100:0} % LEFT  XENON {(r.GetComponent<NucFuel>()?.Xenon ?? 0) * 100:0}"));
            case "WATER":
                return $"COOLANT {p.Dirt * 100:0} % DIRTY  OUTPUT -{p.Dirt * 50:0} %{(p.Infected ? "  INFECTED" + (p.Cleaned ? ", CLEANER IN" : "") : "")}" +
                    $"{(p.Tritium > 0.01 ? $"  TRITIUM {p.Tritium * 100:0} %" : "")}{(p.FailedFuel ? "  RADIOACTIVE" : "")}" +
                    (p.ExchangeLeft > 0 ? $"\nEXCHANGE RUNNING, {p.ExchangeLeft:0} S" : "");
            case "EXCHANGE":
                if (ExchangeBlocked(p) is string why) { return $"EXCHANGE: {why}"; }
                Act(Do.Exchange);
                return "COOLANT EXCHANGE: 30 S. DIVERS, KEEP CLEAR OF THE BOAT";
        }
        // A known word that didn't fit any form shows how it's used; a typo gets the command it's closest to.
        if (Words.Contains(w[0]) || w[0] is "RODS" or "TURBINE" or "CENTRAL" or "PUMPS") { return HelpFor(w[0]); }
        return Closest(w[0]) is string meant ? $"UNKNOWN: {w[0]}. DID YOU MEAN {meant}?" : $"UNKNOWN: {line.Trim().ToUpperInvariant()}. TYPE HELP";
    }

    string Status(Plant p) =>
        $"POWER {p.Power * 100:0.0} %  T-AVG {p.TAvg:0} C  STEAM {p.SteamPressure:0.0} MPA  OUT {p.GridOutput * Scale:0} KW\n" +
        $"RODS {p.ControlBank * 100:0} %  FLOW {p.FlowValve * 100:0} %  TURB {Math.Min(p.TurbineLimit, 1) * 100:0} %  AUTO {(p.Automation ? $"ON {p.TAvgSetpoint:0} C" : "OFF")}\n" +
        $"REACTOR {(p.ReactorTripped ? "SCRAMMED: " + p.TripCause.ToUpperInvariant() : p.PreTrip != "" ? "PRE-TRIP: " + Alarms.PreTripText(p) : "OK")}  " +
        $"TURBINE {(!p.TurbineTripped ? p.TurbineRunback ? "RUNBACK" : p.OnAccumulator ? "ON ACCUMULATOR" : "ONLINE" : Alarms.TurbineTrip(p) ? "TRIPPED: " + p.TurbineTripCause.ToUpperInvariant() : "OFF")}\n" +
        (AccumulatorLevel > 0 ? $"ACCUMULATOR {p.Accumulator * 100:0} %  {AccumulatorState(p)}  " : "") + $"FAULTS {FaultList.Count(f => f.State != 'R')}  PUMPS ON {PowerSource}";

    string AccumulatorState(Plant p) =>
        p.OnAccumulator ? $"FEEDING THE TURBINE, {Math.Max(0, p.AccumulatorSeconds):0} S LEFT" : p.AccumulatorHold ? "HOLD" : p.ChargeHeat > 0.05 ? "CHARGING" : p.Accumulator >= 0.999 ? "FULL" : "READY";

    // DETECTED faults show only their system and symptom: the code is what the operator has to find.
    public static string FaultLine((string Code, char State) f)
    {
        var info = FaultInfo.First(i => i.Code == f.Code);
        return f.State switch
        {
            'I' => $"{f.Code} {info.Name}: IDENTIFIED, {WorkOrder(f.Code)}",
            'R' => $"{f.Code} {info.Name}: REPAIRED, RUN TEST {f.Code[0]}",
            _ => $"{f.Code[0]}? {info.Symptom}: DETECTED, TEST {f.Code[0]} THEN ID",
        };
    }

    static string HelpFor(string topic) => topic switch
    {
        "R1" => "R1 ROD DRIVE SLOW: RODS MOVE AT HALF SPEED. ID, REPAIR, TEST R",
        "R2" => "R2 ONE ROD STUCK: LESS ROD WORTH. ID, REPAIR, TEST R",
        "S1" => "S1 T-AVG CHANNEL DRIFT: THE PANEL READS 14 C HIGH, SKALA IS TRUE",
        "S2" => "S2 POWER CHANNEL FAILED LOW: THE PANEL READS POWER LOW, SKALA IS TRUE",
        "S3" => "S3 T-AVG CHANNEL DEAD: THE PANEL SHOWS ----, SKALA IS TRUE. FIT A SENSOR HEAD",
        "P1" => "P1 PUMP B BEARING: PUMP B GIVES 70 % AT FAST. FIT A BALL BEARING",
        "P2" => "P2 PUMP B IMPELLER WORN: PUMP B GIVES 70 % AT FAST. FIT A PUMP IMPELLER",
        "G1" => "G1 SG FOULED: LESS HEAT TO THE STEAM, THE CORE RUNS HOTTER. FIT DESCALING COMPOUND",
        "T1" => "T1 GOVERNOR HUNTING: TURBINE SPEED SWINGS +-3 %. FIT A GOVERNOR SERVO VALVE",
        "T2" => "T2 TURBINE BEARING WORN: HIGH BEARING WEAR AND NOISE. FIT A BALL BEARING",
        "T4" => "T4 CONDENSER VACUUM LOW: OUTPUT -25 %, RUNBACK EARLIER (290 C / 4.5 MPA). FIT STEAM PIPE SEALANT",
        "T7" => "T7 STEAM LEAK, MAIN STEAM LINE: SHUT THE MAIN STEAM STOP VALVE (THE TURBINE TRIPS), FIX THE FLANGE WITH A WRENCH, OPEN IT",
        "T8" => "T8 STEAM LEAK, CROSSOVER: SHUT THE CROSSOVER VALVE (OUTPUT -40 %), FIX THE FLANGE WITH A WRENCH, OPEN IT",
        "VALVE" or "VALVES" => "VALVES: SWITCHBOARD DOOR B (V.1 MAIN STEAM STOP, V.2 CROSSOVER, V.3 STEAM DUMP). MAIN STEAM SHUT = NO TURBINE, CROSSOVER SHUT = OUTPUT -40 %",
        "TEST" => "TEST R|S|P|G|T: CHECKS A SYSTEM. TELLS FAULTS WITH THE SAME SYMPTOM APART; PASSES A REPAIRED ONE",
        "ID" => "ID <CODE>: NAMES THE FAULT, OPENS THE CASING FOR REPAIR. WRONG CODE: SYSTEM LOCKED 20 S",
        "AUTO" => "AUTO ON|OFF, AUTO TAVG n: THE REGULATOR HOLDS T-AVG (290-310 C) AND FOLLOWS THE LOAD",
        "ADV" => "ADV: READS THE ADVICE NOW. ADV ALL LISTS EVERY ONE UP. ADV <CODE> READS ANY CODE, LIVE NUMBERS INCLUDED",
        "ACK" => "ACK: QUIETS THE FLASHING ALARMS AND THE ADVICE. FIXES NOTHING",
        "ROD" or "RODS" => "ROD n: THE RODS LEVER, 0-100 % OUT. LOCKED IN AUTO, AFTER A SCRAM, AND UNTIL THE CENTRAL ROD IS OUT",
        "FLOW" => "FLOW n: THE COOLANT FLOW VALVE, 5-100 %",
        "TURB" or "TURBINE" => "TURB n: THE TURBINE LEVER, 0-100 %. TURB START WHEN THE STEAM IS UP, TURB TRIP TO STOP IT",
        "CTR" or "CENTRAL" => "CTR ROD OUT|IN: THE CENTRAL (SHUTDOWN) ROD. OUT FIRST ON A START-UP",
        "SCRAM" => "SCRAM: EVERY ROD IN AT ONCE. RESET AFTER",
        "RESET" => "RESET: CLEARS A SCRAM ONCE ITS CAUSE IS GONE",
        "STATUS" => "STATUS: THE PLANT IN THREE LINES",
        "FAULTS" => "FAULTS: EVERY FAULT FOUND. TEST TELLS THEM APART, ID NAMES ONE",
        "HELP" => "HELP n: A PAGE OF COMMANDS. HELP <WORD>: ONE COMMAND IN DETAIL",
        "ACCUM" => "ACCUM: STORED STEAM RUNS THE TURBINE AFTER A SCRAM. HOLD KEEPS IT, AUTO USES IT",
        "PUMP" or "PUMPS" => "PUMP A|B|ALL OFF|SLOW|FAST: THE COOLANT PUMPS. NOT WHILE AUTO IS ON",
        "MAINT" => "MAINT ON|OFF: 30 S TO MOVE FUEL AT POWER, THEN 2 MIN LOCKED. WITHOUT IT A MOVE SCRAMS, AND A HOT PULL OF ANYTHING BUT LEU EXPLODES",
        "FUEL" or "MARGIN" => "FUEL: WHAT THE LOAD CARRIES AND THE MARGIN. PAST THE MARGIN THE CORE RUNS HOT AND WEARS. HAFNIUM RODS: ONE MORE",
        "WATER" or "DIRT" => "WATER: CRUD BUILDS AS THE CORE RUNS AND TAKES OUTPUT. EXCHANGE IT. BALLAST FLORA IN THE LOOP: REACTOR CLEANER FIRST",
        "EXCHANGE" => "EXCHANGE: IN MAINT, CORE EMPTY, CENTRAL ROD IN, DECAY HEAT GONE. 30 S. FRESH COLD WATER; THE OLD GOES OVER THE SIDE",
        "STOP" => "STOP: THE CALM SHUTDOWN, NO SCRAM. TURBINE OFF, RODS IN, CENTRAL ROD IN. STOP CANCEL",
        "GEN" => "GEN START|STOP: THE EMERGENCY GENERATOR. NEEDS DIESEL IN ITS SLOTS (SWITCHBOARD, DOOR C)",
        "FIRE" => "FIRE ARM|DISARM: AUTO RELEASE. FIRE RELEASE: AGENT AFTER A COUNTDOWN. FIRE ABORT STOPS IT",
        "VENTS" => "VENTS SHUT|OPEN: CIRCLE WILLIAM, EVERY VENT IN THE BOAT",
        "SHIP" => "SHIP ON|OFF: THE BREAKER FROM THE SUB'S BATTERIES TO THE PUMPS. OFF, A COLD START NEEDS THE GENERATOR",
        "SEA" or "FLOOD" => "SEA FLOOD CONFIRM: FLOODS THE CORE. STOPS A MELTDOWN, WRECKS THE REACTOR",
        "BATTLE" => "BATTLE SHORT ON|OFF: EVERY AUTOMATIC TRIP OFF. CAPTAIN'S CALL",
        "OVERDRIVE" => "OVERDRIVE ON|OFF: EXTRA OUTPUT FOR A WHILE, THEN IT MUST COOL",
        "POWER" => "POWER: THE ELECTRICAL SIDE. F5 POWER LISTS THE BATTERIES AND THE BIGGEST LOADS",
        "HEAT" => "HEAT: HEAT IN AGAINST HEAT OUT. F4 HEAT SHOWS WHERE IT GOES",
        "PRE-TRIP" or "PRETRIP" => "PRE-TRIP: FLOW AND PRESSURE TRIP AFTER 8 S, TEMPERATURES AND SG LEVEL AFTER 15 S. FIX IT IN TIME",
        "RUNBACK" => "RUNBACK: BELOW 285 C OR 4 MPA THE TURBINE UNLOADS 5 %/S. IT TRIPS BELOW 275 C OR 3.5 MPA FOR 5 S",
        _ => $"NO HELP FOR {topic}. FAULT CODES: R1 R2 S1 S2 S3 P1 P2 G1 T1 T2 T4 T7 T8",
    };

    // ---- The fault strip under the screen: a pre-trip countdown first, then the faults ----
    void DrawFaultStrip(SpriteBatch sb, GUICustomComponent c)
    {
        if (Plant is not Plant p) { return; }
        if (DeadPanel(sb, c, "PLANT FAULTS")) { return; }
        var ink = Strip(sb, c.Rect, 110);
        ink.TextScale *= 1.2f;
        float w = ink.Area.Width / ink.Scale;
        float y = 12;
        if (p.PreTrip != "")
        {
            bool flash = Timing.TotalTime % 0.8 < 0.5;
            ink.Write("PRE-TRIP  " + Alarms.PreTripText(p), 0, y, flash ? Ink.Red : Ink.Red * 0.6f, GUIStyle.SubHeadingFont, maxWidth: w);
            y += 26;
        }
        else
        {
            ink.Write("PLANT FAULTS", 0, y, Ink.Dim);
            y += 22;
        }
        var list = FaultList;
        if (list.Count == 0) { ink.Write("NONE", 0, y + 4, Ink.Green); return; }
        foreach (var f in list.Take(p.PreTrip != "" ? 3 : 4))
        {
            ink.Write(FaultLine(f), 0, y + 4, f.State == 'D' ? Ink.Amber : f.State == 'I' ? Ink.Text : Ink.Green, maxWidth: w);
            y += 21;
        }
    }

    static void Scanlines(Ink ink)
    {
        Rectangle r = ink.Area;
        for (int y = r.Y; y < r.Bottom; y += 3) { GUI.DrawLine(ink.Batch, new Vector2(r.X, y), new Vector2(r.Right, y), new Color(0, 0, 0, 70)); }
        for (int i = 0; i < 12; i++)
        {
            var edge = new Rectangle(r.X + i * 3, r.Y + i * 3, r.Width - i * 6, r.Height - i * 6);
            GUI.DrawRectangle(ink.Batch, edge, new Color(0, 0, 0, 120 - i * 10), thickness: 3);
        }
    }
}
