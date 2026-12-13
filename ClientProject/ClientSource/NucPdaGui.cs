using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ReactorSim;

namespace NuclearReactorsDeluxe;

// The PDA: a rugged case (Art/pda_ui.py, UI/pda_case.png) round a screen with a header (link, battery) and five apps on tabs.
// DOSE always works; PLANT, DIAG, ALARMS and MAP need the reactor link chip (design/14). The handbook is the manual.
public partial class NucPda
{
    static readonly string[] AppNames = ["PLANT", "DIAG", "ALARMS", "DOSE", "MAP"];
    static readonly bool[] NeedsChip = [true, true, true, false, true];
    static readonly ConsoleArt.Piece Case = new(0, 0, 256, 256, 52);

    readonly List<Action<NucReactor?, Character?>> refreshers = [];
    readonly List<(GUIButton tab, GUIFrame app)> apps = [];
    GUITextBlock? blank;
    GUIFrame? appArea;
    GUIListBox? alarmList, logList, diagList;
    NucReactor? linked;
    float refreshTimer;
    int logShown = -1;
    string alarmsShown = "", diagShown = "";

    partial void InitProjSpecific() => CreateGUI();

    public override bool RecreateGUIOnResolutionChange => true;

    protected override void CreateGUI()
    {
        refreshers.Clear();
        apps.Clear();
        alarmsShown = diagShown = "";
        logShown = -1;
        new GUICustomComponent(new RectTransform(Vector2.One, GuiFrame.RectTransform), (sb, c) =>
            ConsoleArt.Draw(sb, c.Rect, Case, null, ConsoleArt.Texture("pda_case.png"))) { CanBeFocused = false };
        int edge = (int)(Case.Border * Math.Max(0.6f, GUI.Scale)) - 6;
        var content = new GUIFrame(new RectTransform(GuiFrame.Rect.Size - new Point(edge * 2), GuiFrame.RectTransform, Anchor.Center), style: null);
        CloseButton(GuiFrame, edge / 2);
        var layout = new GUILayoutGroup(new RectTransform(Vector2.One, content.RectTransform)) { Stretch = true, RelativeSpacing = 0.01f };

        var header = Row(layout, 0.07f);
        new GUITextBlock(new RectTransform(new Vector2(0.3f, 1f), header.RectTransform), "NUC-PDA", font: GUIStyle.SubHeadingFont);
        var link = new GUITextBlock(new RectTransform(new Vector2(0.45f, 1f), header.RectTransform), "", font: GUIStyle.SmallFont, textAlignment: Alignment.Center);
        var battery = new GUITextBlock(new RectTransform(new Vector2(0.25f, 1f), header.RectTransform), "", font: GUIStyle.SmallFont, textAlignment: Alignment.CenterRight);
        refreshers.Add((r, _) =>
        {
            link.Text = !HasChip ? "NO LINK CHIP" : r == null ? "NO SIGNAL" : $"LINK: {r.Item.Submarine?.Info.DisplayName ?? "REACTOR"}";
            link.TextColor = !HasChip ? GUIStyle.Orange : r == null ? GUIStyle.Red : GUIStyle.Green;
            battery.Text = $"BAT {BatteryLeft * 100:0} %";
            battery.TextColor = BatteryLeft < 0.15f ? GUIStyle.Red : GUIStyle.TextColorNormal;
        });

        var tabRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.07f), layout.RectTransform), isHorizontal: true) { Stretch = true, RelativeSpacing = 0.005f };
        var screen = new GUIFrame(new RectTransform(new Vector2(1f, 0.85f), layout.RectTransform), style: "InnerFrameDark");
        appArea = new GUIFrame(new RectTransform(new Vector2(0.95f, 0.94f), screen.RectTransform, Anchor.Center), style: null);
        foreach (string name in AppNames)
        {
            var app = new GUIFrame(new RectTransform(Vector2.One, appArea.RectTransform), style: null) { Visible = apps.Count == 0 };
            if (NeedsChip[apps.Count])
            {
                var note = new GUITextBlock(new RectTransform(new Vector2(0.9f, 0.4f), app.RectTransform, Anchor.Center), TextManager.Get("nuc.pda.nochip"),
                    font: GUIStyle.SubHeadingFont, textAlignment: Alignment.Center, wrap: true) { TextColor = GUIStyle.Orange };
                refreshers.Add((_, _) => note.Visible = !HasChip);
            }
            var tab = new GUIButton(new RectTransform(new Vector2(1f / AppNames.Length, 1f), tabRow.RectTransform), name, style: "GUITabButton")
            {
                Font = GUIStyle.SmallFont,
                Selected = apps.Count == 0
            };
            tab.OnClicked = (button, _) =>
            {
                foreach (var (t, a) in apps) { t.Selected = t == button; a.Visible = t == button; }
                return true;
            };
            apps.Add((tab, app));
        }
        blank = new GUITextBlock(new RectTransform(new Vector2(0.9f, 0.5f), screen.RectTransform, Anchor.Center), "",
            font: GUIStyle.SubHeadingFont, textAlignment: Alignment.Center, wrap: true) { TextColor = GUIStyle.Red, Visible = false };

        StatusApp(apps[0].app);
        DiagApp(apps[1].app);
        AlarmsApp(apps[2].app);
        DoseApp(apps[3].app);
        MapApp(apps[4].app);
    }

    void StatusApp(GUIFrame app)
    {
        var list = Column(app);
        refreshers.Add((_, _) => list.Visible = HasChip);
        Readout(list, "POWER", p => $"{p.Power * 100:0.0} %");
        Readout(list, "T-AVG", p => $"{p.TAvg:0.0} °C");
        Readout(list, "PRIMARY", p => $"{p.PrimaryPressure:0.0} MPA");
        Readout(list, "SG LEVEL", p => $"{p.SteamGeneratorLevel:0} %");
        Readout(list, "GENERATOR", p => $"{p.GridOutput * linked!.Scale:0} KW");
        Readout(list, "VOLTAGE", p => $"{p.Voltage:0.00}");
        Readout(list, "BATTERY", p => $"{p.Battery * 100:0} %");
        Readout(list, "FUEL LEFT", p => p.Canisters == 0 ? "EMPTY" : $"{(1 - p.Burnup) * 100:0} %");
        Readout(list, "MODE", p => p.ReactorTripped ? "TRIPPED" : p.Automation ? "AUTO" : "MANUAL");
        var advice = new GUITextBlock(new RectTransform(new Vector2(1f, 0.16f), list.RectTransform), "", font: GUIStyle.SmallFont, wrap: true,
            textColor: GUIStyle.Orange, textAlignment: Alignment.CenterLeft);
        refreshers.Add((r, _) => { if (r?.Plant is Plant p) { var a = r.StableAdvice(p); advice.Text = a.Code == "" ? "ADVICE: NORMAL" : $"ADVICE {a.Code}  {a.Title}"; } });
    }

    void AlarmsApp(GUIFrame app)
    {
        var list = Column(app);
        refreshers.Add((_, _) => list.Visible = HasChip);
        alarmList = new GUIListBox(new RectTransform(new Vector2(1f, 0.42f), list.RectTransform));
        var ack = new GUIButton(new RectTransform(new Vector2(1f, 0.08f), list.RectTransform), "ACKNOWLEDGE (SILENCES, FIXES NOTHING)", style: "DeviceButton")
        {
            Font = GUIStyle.SmallFont,
            OnClicked = (_, _) => { linked?.Acknowledge(); return true; }
        };
        new GUITextBlock(new RectTransform(new Vector2(1f, 0.05f), list.RectTransform), "EVENT LOG", font: GUIStyle.SmallFont, textColor: GUIStyle.TextColorDim);
        logList = new GUIListBox(new RectTransform(new Vector2(1f, 0.42f), list.RectTransform));
        refreshers.Add((r, _) =>
        {
            ack.Enabled = r != null;
            if (r?.Plant is not Plant p) { return; }
            // One line per alarm on the board, as on a ship's alarm list: its count, and whether it is acknowledged or cleared.
            var lit = Alarms.Tiles.Select((t, i) => (t, point: r.Board[i]))
                .Where(a => a.t.Level == Alarms.Level.White ? a.point.Active : a.point.Up)
                .Select(a => (text: a.t.Name + (a.point.Count > 1 ? $" x{a.point.Count}" : "") +
                    (a.t.Level == Alarms.Level.White ? "" : !a.point.Active ? "  CLEARED, ACK" : a.point.Acked ? "" : "  NEW"), a.t.Level)).ToList();
            string shown = string.Join(",", lit.Select(a => a.text));
            if (shown != alarmsShown)
            {
                alarmsShown = shown;
                alarmList.Content.ClearChildren();
                if (lit.Count == 0) { Line(alarmList, "NO ALARMS", GUIStyle.Green); }
                foreach (var (text, level) in lit) { Line(alarmList, text, LevelColour(level)); }
            }
            if (r.LogVersion == logShown) { return; }
            logShown = r.LogVersion;
            logList.Content.ClearChildren();
            if (r.EventLog.Count == 0) { Line(logList, "NO EVENTS YET", GUIStyle.TextColorDim); }
            foreach (string line in Enumerable.Reverse(r.EventLog))
            {
                Line(logList, line, line.EndsWith("clear") ? GUIStyle.TextColorDim : line.Contains("SCRAM") ? GUIStyle.Red : GUIStyle.TextColorNormal);
            }
        });
    }

    GUITextBlock? answer;

    void Remote(NucReactor.Do what, float value)
    {
        if (linked == null) { return; }
        Net.Act(linked.Item, (byte)what, value);
        if (answer != null) { answer.Text = linked.LastAnswer; }
    }

    // Everything the PDA can find wrong with the plant, the fuel and the boat, worst first.
    void DiagApp(GUIFrame app)
    {
        var list = Column(app);
        refreshers.Add((_, _) => list.Visible = HasChip);
        diagList = new GUIListBox(new RectTransform(new Vector2(1f, 0.55f), list.RectTransform));
        // Fault finding by radio: TEST a system, ID the code. The engineer doesn't have to be at the console.
        var faults = new GUITextBlock(new RectTransform(new Vector2(1f, 0.2f), list.RectTransform), "", font: GUIStyle.SmallFont, wrap: true, textColor: GUIStyle.Orange);
        var tests = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.08f), list.RectTransform), isHorizontal: true) { Stretch = true, RelativeSpacing = 0.01f };
        foreach (char system in NucReactor.Systems.Keys)
        {
            new GUIButton(new RectTransform(new Vector2(0.2f, 1f), tests.RectTransform), $"TEST {system}", style: "DeviceButton")
            {
                Font = GUIStyle.SmallFont,
                OnClicked = (_, _) => { Remote(NucReactor.Do.Test, system); return true; }
            };
        }
        var idRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.08f), list.RectTransform), isHorizontal: true) { Stretch = true, RelativeSpacing = 0.01f };
        var code = new GUITextBox(new RectTransform(new Vector2(0.5f, 1f), idRow.RectTransform), "", font: GUIStyle.SmallFont, createPenIcon: false) { MaxTextLength = 2 };
        new GUIButton(new RectTransform(new Vector2(0.5f, 1f), idRow.RectTransform), "ID FAULT", style: "DeviceButton")
        {
            Font = GUIStyle.SmallFont,
            OnClicked = (_, _) => { Remote(NucReactor.Do.Identify, NucReactor.Pack(code.Text.Trim().ToUpperInvariant())); code.Text = ""; return true; }
        };
        answer = new GUITextBlock(new RectTransform(new Vector2(1f, 0.09f), list.RectTransform), "", font: GUIStyle.SmallFont, wrap: true);
        refreshers.Add((r, _) =>
        {
            tests.Visible = idRow.Visible = r != null;
            faults.Text = r == null ? "" : r.FaultList.Count == 0 ? "PLANT FAULTS: NONE" : "PLANT FAULTS:\n" + string.Join("\n", r.FaultList.Select(NucReactor.FaultLine));
        });
        refreshers.Add((r, _) =>
        {
            if (r?.Plant is not Plant p) { return; }
            var lines = Diagnose(r, p).ToList();
            string shown = string.Join("|", lines.Select(l => l.text));
            if (shown == diagShown) { return; }
            diagShown = shown;
            diagList.Content.ClearChildren();
            foreach (var (text, colour) in lines) { Line(diagList, text, colour); }
        });
    }

    static IEnumerable<(string text, Color colour)> Diagnose(NucReactor r, Plant p)
    {
        Submarine? sub = r.Item.Submarine;
        var red = new List<string>();
        var amber = new List<string>();
        var info = new List<string>();
        if (p.Melted) { red.Add("CORE MELTED"); }
        if (r.Wrecked) { red.Add("REACTOR WRECKED: REPAIR FOR LIMP MODE"); }
        if (p.FuelDamage > 0) { red.Add($"FUEL MELTING ({p.FuelDamage * 100:0} % DAMAGED): COOL IT NOW"); }
        if (p.ReactorTripped) { red.Add($"SCRAM: {p.TripCause.ToUpperInvariant()}"); }
        if (p.FailedFuel) { red.Add("FAILED FUEL: THE COOLANT IS RADIOACTIVE"); }
        if (r.PowerSource == "NONE") { red.Add("COOLANT PUMPS HAVE NO POWER"); }
        if (r.SuppressionCountdown >= 0f) { red.Add($"FIRE SUPPRESSION IN {r.SuppressionCountdown:0} S: GET OUT"); }
        else if (r.Item.CurrentHull?.FireSources.Count > 0) { red.Add("FIRE IN THE REACTOR ROOM"); }
        foreach (var tile in Alarms.Tiles.Where((t, i) => r.Board[i].Active && t.Name != "SCRAM" && t.Name != "FAILED FUEL"))
        {
            (tile.Level == Alarms.Level.Red ? red : tile.Level == Alarms.Level.Amber ? amber : info).Add("ALARM: " + tile.Name);
        }
        foreach (Item i in Item.ItemList.Where(i => i.Submarine == sub || i.GetRootInventoryOwner()?.Submarine == sub))
        {
            if (i.GetComponent<NucFuel>() is NucFuel f && !f.Shielded && f.Heat >= NucFuel.SafeHeat)
            {
                Hull? hull = Hull.FindHull(f.RadiationPosition, i.CurrentHull);
                red.Add($"LOOSE {f.HeatState} CANISTER IN {hull?.DisplayName.Value.ToUpperInvariant() ?? "THE BOAT"}{(f.Leaking ? ": LEAKING" : "")}");
            }
        }
        foreach (var (hull, level) in Radiation.Contamination.Where(h => h.Key.Submarine == sub && h.Value > 0.005f).OrderByDescending(h => h.Value))
        {
            (level >= 1f ? red : amber).Add($"CONTAMINATION IN {hull.DisplayName.Value.ToUpperInvariant()}: {Rate(level)}");
        }
        foreach (var fault in r.FaultList) { amber.Add("FAULT: " + NucReactor.FaultLine(fault)); }
        if (r.LimpMode) { amber.Add("LIMP MODE: 20 % MAX UNTIL AN OUTPOST REPAIR"); }
        if (r.PowerSource == "REACTOR BATTERY") { amber.Add($"PUMPS ON THE REACTOR BATTERY ({p.Battery * 100:0} %)"); }
        if (!r.GeneratorTanks.Any()) { amber.Add("NO FUEL IN THE EMERGENCY GENERATOR"); }
        if (r.AgentCylinder == null) { amber.Add("NO FIRE SUPPRESSION AGENT LEFT"); }
        if (r.Item.Condition < r.Item.MaxCondition * 0.5f) { amber.Add($"REACTOR CONDITION {r.Item.Condition / r.Item.MaxCondition * 100:0} %: REPAIR IT"); }
        if (p.Canisters == 0) { amber.Add("NO FUEL IN THE CORE"); }
        else if (p.Burnup > 0.8) { amber.Add($"REACTOR FUEL LOW: {(1 - p.Burnup) * 100:0} % LEFT"); }
        if (p.MaintLeft > 0) { amber.Add($"MAINT OPEN: {p.MaintLeft:0} S"); }
        if (p.Dirt > 0.4) { amber.Add($"COOLANT DIRTY ({p.Dirt * 100:0} %): EXCHANGE IT"); }
        foreach (var fault in r.FaultList.Where(f => f.State == 'I')) { info.Add($"WORK ORDER {fault.Code}: {NucReactor.WorkOrder(fault.Code)}"); }

        var rods = r.Slots(0, NucReactor.FuelSlots).ToList();
        for (int n = 0; n < rods.Count; n++)
        {
            var f = rods[n].GetComponent<NucFuel>();
            info.Add($"CORE {n + 1}: {rods[n].Name.ToUpperInvariant()}, {rods[n].Condition / rods[n].MaxCondition * 100:0} % LEFT" +
                (f == null ? "" : $", HEAT {f.Heat * 100:0} % ({(p.Power > 0.01 ? "IN USE" : f.HeatState)})"));
        }
        foreach (Item chamber in Item.ItemList.Where(i => i.Submarine == sub && i.GetComponent<NucCoolChamber>() != null))
        {
            var cans = chamber.GetComponent<NucCoolChamber>().Canisters.ToList();
            info.Add($"COOLING CHAMBER: {cans.Count}/4" + string.Concat(cans.Select(c => $", {c.Heat * 100:0} % {c.HeatState}")));
        }

        if (red.Count + amber.Count == 0) { yield return ("NO PROBLEMS FOUND", GUIStyle.Green); }
        foreach (string line in red) { yield return (line, GUIStyle.Red); }
        foreach (string line in amber) { yield return (line, GUIStyle.Orange); }
        foreach (string line in info) { yield return (line, GUIStyle.TextColorNormal); }
    }

    void DoseApp(GUIFrame app)
    {
        var list = Column(app);
        Readout(list, "DOSE RATE HERE", (_, c) => Rate(Here(c)), noLink: true);
        Readout(list, "ON YOU", (_, c) => Rate(Radiation.Carried(c)), noLink: true);
        Readout(list, "YOUR DOSE", (_, c) => $"{Radiation.Dose.GetValueOrDefault(c):0.000} MSV", noLink: true);
        Readout(list, "RADIATION SICKNESS", (_, c) => $"{c.CharacterHealth.GetAfflictionStrengthByIdentifier("radiationsickness".ToIdentifier()):0} %", noLink: true);
        Readout(list, "SUIT", (_, c) => Radiation.SuitFactor(c) switch { 1f => "NONE", 0.3f => "MASK ONLY", _ => "SEALED (AIR)" }, noLink: true);
        Readout(list, "ON SUIT", (_, c) => Rate(Radiation.OnSuit(c)), noLink: true);
        var meter = new GUIProgressBar(new RectTransform(new Vector2(1f, 0.07f), list.RectTransform), 0f, GUIStyle.Green, style: "DeviceProgressBar");
        refreshers.Add((_, c) =>
        {
            if (c == null) { return; }
            float rate = Here(c);
            // Log scale from 0.1 uSv/h to 1 Sv/h.
            meter.BarSize = MathHelper.Clamp((MathF.Log10(Math.Max(rate, 1e-4f)) + 4f) / 7f, 0f, 1f);
            meter.Color = rate < 0.0025f ? GUIStyle.Green : rate < 1f ? GUIStyle.Orange : GUIStyle.Red;
        });
        new GUITextBlock(new RectTransform(new Vector2(1f, 0.32f), list.RectTransform), TextManager.Get("nuc.pda.doseguide"),
            font: GUIStyle.SmallFont, wrap: true, textColor: GUIStyle.TextColorDim);
    }

    // What the PDA's own Geiger tube hears: gamma, the room's contamination and what's on you.
    static float Here(Character c) => Radiation.AmbientAt(c.WorldPosition, c.CurrentHull) + Radiation.Carried(c) + Radiation.OnSuit(c);

    void MapApp(GUIFrame app)
    {
        var list = Column(app);
        refreshers.Add((_, _) => list.Visible = HasChip);
        new GUICustomComponent(new RectTransform(new Vector2(1f, 0.88f), list.RectTransform), DrawMap);
        new GUITextBlock(new RectTransform(new Vector2(1f, 0.1f), list.RectTransform), "GREEN < 2.5 uSV/H   AMBER < 1 MSV/H   RED: GET OUT",
            font: GUIStyle.SmallFont, textAlignment: Alignment.Center, textColor: GUIStyle.TextColorDim);
    }

    void DrawMap(SpriteBatch spriteBatch, GUICustomComponent area)
    {
        Submarine? sub = linked?.Item.Submarine;
        if (sub == null) { return; }
        var hulls = Hull.HullList.Where(h => h.Submarine == sub).ToList();
        if (hulls.Count == 0) { return; }
        float left = hulls.Min(h => h.WorldRect.X), right = hulls.Max(h => h.WorldRect.Right);
        float bottom = hulls.Min(h => h.WorldRect.Y - h.WorldRect.Height), top = hulls.Max(h => h.WorldRect.Y);
        Rectangle box = area.Rect;
        float scale = Math.Min(box.Width / (right - left), box.Height / (top - bottom)) * 0.95f;
        Vector2 ToScreen(Vector2 world) => new(box.Center.X + (world.X - (left + right) / 2) * scale, box.Center.Y - (world.Y - (top + bottom) / 2) * scale);

        foreach (Hull hull in hulls)
        {
            float rate = Radiation.HullRates.GetValueOrDefault(hull);
            Color colour = rate < 0.0025f ? GUIStyle.Green : rate < 1f ? GUIStyle.Orange : GUIStyle.Red;
            Vector2 corner = ToScreen(new Vector2(hull.WorldRect.X, hull.WorldRect.Y));
            var rect = new Rectangle((int)corner.X, (int)corner.Y, (int)(hull.WorldRect.Width * scale), (int)(hull.WorldRect.Height * scale));
            GUI.DrawRectangle(spriteBatch, rect, colour * (0.1f + 0.25f * hull.WaterPercentage / 100f + (hull.FireSources.Count > 0 ? 0.3f : 0f)), isFilled: true);
            GUI.DrawRectangle(spriteBatch, rect, colour * 0.8f, isFilled: false, thickness: 1);
        }
        if (linked != null)
        {
            Vector2 at = ToScreen(linked.Item.WorldPosition);
            GUI.DrawRectangle(spriteBatch, new Rectangle((int)at.X - 5, (int)at.Y - 5, 10, 10), linked.Plant is { ReactorTripped: true } ? GUIStyle.Red : Color.Cyan, isFilled: true);
        }
        if (Character.Controlled is Character me && me.Submarine == sub && Timing.TotalTime % 1 < 0.6)
        {
            Vector2 at = ToScreen(me.WorldPosition);
            GUI.DrawRectangle(spriteBatch, new Rectangle((int)at.X - 3, (int)at.Y - 3, 6, 6), Color.White, isFilled: true);
        }
    }

    public override void UpdateHUDComponentSpecific(Character character, float deltaTime, Camera cam)
    {
        // The built-in Geiger counter.
        if (HasPower && character == Character.Controlled) { ShipAlarms.Geiger(Here(character) * 1000f, 0.35f, deltaTime); }
        ReopenAfterPutAway(GuiFrame);
        if ((refreshTimer -= deltaTime) > 0f) { return; }
        refreshTimer = 0.25f;
        Refresh(character);
    }

    // design/48 B9: an X shuts a handheld's window; it opens again the next time you take the thing out.
    static readonly Dictionary<GUIComponent, double> shownAt = [];

    public static void CloseButton(GUIComponent frame, int inset) =>
        new GUIButton(new RectTransform(new Point(GUI.IntScale(26)), frame.RectTransform, Anchor.TopRight) { AbsoluteOffset = new Point(inset) }, style: "GUICancelButton")
        {
            ToolTip = "Close",
            OnClicked = (_, _) => { frame.Visible = false; return true; },
        };

    public static void ReopenAfterPutAway(GUIComponent frame)
    {
        if (shownAt.Count > 16)
        {
            foreach (var old in shownAt.Keys.Where(k => Timing.TotalTime - shownAt[k] > 60).ToList()) { shownAt.Remove(old); }
        }
        if (Timing.TotalTime - shownAt.GetValueOrDefault(frame, -9) > 0.5) { frame.Visible = true; }
        shownAt[frame] = Timing.TotalTime;
    }

    // Carried with a link chip, the PDA warns once when the core's fuel drops below 20 % and again below 10 %.
    float fuelCheck, fuelWarned = 1f;

    public override void Update(float deltaTime, Camera cam)
    {
        if ((fuelCheck -= deltaTime) > 0f) { return; }
        fuelCheck = 2f;
        if (!HasPower || item.GetRootInventoryOwner() != Character.Controlled || Linked?.Plant is not Plant p || p.Canisters == 0) { return; }
        float left = (float)(1 - p.Burnup), level = left < 0.1f ? 0.1f : left < 0.2f ? 0.2f : 1f;
        if (level < fuelWarned)
        {
            GUI.AddMessage(TextManager.GetWithVariable("nuc.pda.fuellow", "[percent]", $"{left * 100:0}"), level < 0.15f ? Color.Red : Color.Orange);
            ShipAlarms.Play("ui_ack", 0.8f);
        }
        fuelWarned = level;
    }

    public void ShowApp(int index) => apps[index].tab.OnClicked(apps[index].tab, null);

    public void Refresh(Character? character)
    {
        linked = HasPower ? Linked : null;
        if (blank != null)
        {
            blank.Visible = !HasPower;
            blank.Text = "NO BATTERY";
        }
        if (appArea != null) { appArea.Visible = HasPower; }
        if (!HasPower) { return; }
        foreach (var refresh in refreshers) { refresh(linked, character); }
    }

    static GUILayoutGroup Column(GUIFrame app) => new(new RectTransform(Vector2.One, app.RectTransform)) { Stretch = true, RelativeSpacing = 0.015f };

    static GUILayoutGroup Row(GUILayoutGroup parent, float height) =>
        new(new RectTransform(new Vector2(1f, height), parent.RectTransform), isHorizontal: true, childAnchor: Anchor.CenterLeft) { Stretch = true, RelativeSpacing = 0.02f };

    void Readout(GUILayoutGroup parent, string label, Func<Plant, string> value) =>
        Readout(parent, label, (r, _) => value(r!.Plant!), noLink: false);

    void Readout(GUILayoutGroup parent, string label, Func<NucReactor?, Character, string> value, bool noLink)
    {
        var row = Row(parent, 0.075f);
        new GUITextBlock(new RectTransform(new Vector2(0.5f, 1f), row.RectTransform), label, font: GUIStyle.SmallFont);
        var frame = new GUIFrame(new RectTransform(new Vector2(0.5f, 1f), row.RectTransform), style: "DigitalFrameDark");
        var text = new GUITextBlock(new RectTransform(new Vector2(0.92f, 0.9f), frame.RectTransform, Anchor.Center), "",
            textColor: GUIStyle.Green, font: GUIStyle.Font, textAlignment: Alignment.CenterRight);
        refreshers.Add((r, c) => text.Text = (noLink ? c != null : r?.Plant != null) ? value(r, c!) : "---");
    }

    static void Line(GUIListBox list, string text, Color colour) =>
        new GUITextBlock(new RectTransform(new Vector2(1f, 0f), list.Content.RectTransform), text, font: GUIStyle.SmallFont, textColor: colour, wrap: true) { CanBeFocused = false };

    static Color LevelColour(Alarms.Level level) => level switch { Alarms.Level.Red => GUIStyle.Red, Alarms.Level.Amber => GUIStyle.Orange, _ => Color.White };

    static string Rate(float mSvPerHour) => mSvPerHour < 1f ? $"{mSvPerHour * 1000:0.0} uSV/H" : $"{mSvPerHour:0.0} MSV/H";
}
