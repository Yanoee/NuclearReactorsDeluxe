using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using static NuclearReactorsDeluxe.NucReactor;

namespace NuclearReactorsDeluxe;

// The captain's reactor controls on the nav terminal (design/59, mockups 59-A/B, Art/nav_mockup.py): a small REACTOR strip
// docked left of the sonar while the terminal is open, and its OPEN button brings up the whole bridge panel in the middle.
// Drawn with the switchboard's own parts. Anyone may look; only the captain may touch.
sealed class NavBridge(bool full)
{
    static readonly NavBridge strip = new(false), panel = new(true);
    static GUICustomComponent? stripFrame, panelFrame;
    static NucReactor? reactor;
    static bool open;

    readonly float w = full ? 600 : 300, h = full ? 440 : 210;
    readonly List<(Rectangle box, string tip, Action? click)> hits = [];
    (string tip, Vector2 at)? tip;
    Rectangle pressed;
    bool guardUp, lampTest;
    float knob = -45;

    [HarmonyPatch(typeof(Steering), nameof(Steering.UpdateHUDComponentSpecific))]
    internal static class OnTheNavTerminal
    {
        static void Postfix(Steering __instance, Character character)
        {
            if (character != Character.Controlled) { return; }
            reactor = Item.ItemList.Where(i => i.Submarine == __instance.Item.Submarine && i.Submarine != null && !i.Removed)
                .Select(i => i.GetComponent<NucReactor>()).FirstOrDefault(r => r != null && r.FullMode);
            if (reactor == null) { open = false; panel.guardUp = false; return; }
            HideShutdownButtons(__instance.Item);
            stripFrame ??= new GUICustomComponent(new RectTransform(Vector2.One, GUI.Canvas), (sb, c) => strip.Draw(sb, c), (dt, c) => strip.Update(dt, c));
            panelFrame ??= new GUICustomComponent(new RectTransform(Vector2.One, GUI.Canvas), (sb, c) => panel.Draw(sb, c), (dt, c) => panel.Update(dt, c));
            // The strip under the vanilla button box, left of the sonar; the panel 70 % of the screen high, centred.
            float sh = GameMain.GraphicsHeight * 0.19f, ph = Math.Min(GameMain.GraphicsHeight * 0.7f, GameMain.GraphicsWidth * 0.9f * 440 / 600);
            Place(stripFrame, new Point((int)(GameMain.GraphicsWidth * 0.2135f), (int)(GameMain.GraphicsHeight * 0.693f)), new Point((int)(sh * 300 / 210), (int)sh));
            Place(panelFrame, new Point((int)((GameMain.GraphicsWidth - ph * 600 / 440) / 2), (int)((GameMain.GraphicsHeight - ph) / 2)), new Point((int)(ph * 600 / 440), (int)ph));
            stripFrame.AddToGUIUpdateList(order: 1);
            if (open) { panelFrame.AddToGUIUpdateList(order: 2); }
        }

        // Some boats wire a REACTOR SHUTDOWN button into the helm's button box: gone, the captain has SCRAM on the panel.
        // Hidden, not deleted: the box's buttons are numbered over the network.
        static readonly Type ButtonBox = AccessTools.TypeByName("Barotrauma.Items.Components.CustomInterface");
        static readonly System.Reflection.FieldInfo UiElements = AccessTools.Field(ButtonBox, "uiElements");

        internal static IEnumerable<GUIButton> ShutdownButtons(Item helm) =>
            helm.linkedTo.OfType<Item>().Prepend(helm).SelectMany(i => i.Components).Where(c => c.GetType() == ButtonBox)
                .SelectMany(box => UiElements.GetValue(box) as List<GUIComponent> ?? []).OfType<GUIButton>()
                .Where(b => b.Visible && b.Text.Value.Contains("shutdown", StringComparison.OrdinalIgnoreCase));

        internal static void HideShutdownButtons(Item helm)
        {
            foreach (var button in ShutdownButtons(helm).ToList())
            {
                button.Visible = false;
                button.IgnoreLayoutGroups = true;
                (button.Parent as GUILayoutGroup)?.Recalculate();
            }
        }

        static void Place(GUIComponent c, Point at, Point size)
        {
            if (c.RectTransform.NonScaledSize != size) { c.RectTransform.NonScaledSize = size; }
            if (c.RectTransform.AbsoluteOffset != at) { c.RectTransform.AbsoluteOffset = at; }
        }
    }

    public static void Reset()
    {
        open = false;
        panel.guardUp = false;
        reactor = null;
    }

    public static bool CloseOnEscape()
    {
        if (!open) { return false; }
        bool atHelm = Character.Controlled?.SelectedItem?.GetComponent<Steering>() != null;
        open = false;
        panel.guardUp = false;
        return atHelm;
    }

    static void Click(string sound) => ShipAlarms.Play(sound, 0.6f);

    static void Act(Do what, float value = 1f)
    {
        if (reactor != null) { Net.Act(reactor.Item, (byte)what, value); }
    }

    void Draw(SpriteBatch sb, GUICustomComponent c)
    {
        hits.Clear();
        if (reactor is not NucReactor r) { return; }
        var d = new Ink(sb, c.Rect, w, h);
        if (BoardArt.Hammertone is Texture2D paint) { sb.Draw(paint, d.R(0, 0, w, h), Color.White); }
        d.Box(14, 16, w - 6, h - 4, Color.Black * 0.3f);
        if (BoardArt.Door(0) is Texture2D door) { sb.Draw(door, d.R(10, 10, w - 10, h - 10), new Rectangle(90, 60, 950, 1000), Color.White); }
        d.Box(10, 10, w - 10, h - 10, Color.Transparent, new Color(48, 46, 42), 3);
        var (font, pen) = BoardArt.Fonts(d.Scale);
        var p = r.Plant;
        bool blink = Timing.TotalTime % 0.8 < 0.5;
        bool counting = r.SuppressionCountdown >= 0f;
        bool onLine = p is { ReactorTripped: false, Power: > 0.001 }, scrammed = p?.ReactorTripped == true, fire = r.Item.CurrentHull?.FireSources.Count > 0;
        bool ga = r.GeneralAlarm;

        if (!full)
        {
            Engraved(d, font, "REACTOR", 150, 10);
            Pilot(d, font, 48, 58, 12, LampGreen, onLine, "ON LINE", "The reactor is making power.");
            Pilot(d, font, 116, 58, 12, LampRed, scrammed, "SCRAM", "The rods are in. Only the switchboard resets it.");
            Pilot(d, font, 184, 58, 12, LampRed, fire, "FIRE", "Fire in the reactor room.");
            Pilot(d, font, 252, 58, 12, LampRed, ga && blink, "GEN. AL.", "The general alarm is sounding.");
            Seam(d, 92);
            Scram(d, font, 50, 142, 32, p);
            Say(d, font, "SCRAM", 50, 186, 8, Print);
            Toggle(d, 110, 150, 28, ga);
            Say(d, font, "GEN. ALARM", 110, 186, 8, Print);
            Lens(d, font, 146, 114, 60, LampAmber, false, "SILENCE", "ALARM SILENCE\nQuiets the alarms sounding now. New ones still sound.", () => Act(Do.Silence));
            Say(d, font, "ALARM SILENCE", 176, 186, 8, Print);
            Lens(d, font, 220, 114, 60, LampWhite, open, "OPEN", "", () => { });
            Say(d, font, "FULL PANEL", 250, 186, 8, Print);
            // Nothing on the strip works by itself: a click anywhere on it opens the full panel.
            hits.Clear();
            hits.Add((c.Rect, "~REACTOR PANEL\nClick to open the full bridge panel.", () => { open = !open; if (!open) { panel.guardUp = false; } Click("ui_push"); }));
        }
        else
        {
            Engraved(d, font, "REACTOR STATUS", 300, 20);
            Gauge(d, 110, 80, 40, ("POWER", "%", Math.Clamp((p?.Power ?? 0) * 100, 0, 125), 0, 120, 0, 100, double.NaN), r.PowerSource == "NONE");
            var lamps = new (string name, Color colour, bool lit, string tip)[]
            {
                ("ON LINE", LampGreen, onLine, "The reactor is making power."),
                ("SCRAMMED", LampRed, scrammed, "The rods are in. Only the switchboard resets it."),
                ("REACTOR FIRE", LampRed, fire, "Fire in the reactor room."),
                ("SUPPRESSION", LampAmber, counting && blink, "Agent release counting down."),
                ("DAMPERS SHUT", LampWhite, r.CircleWilliam, "The reactor room's vents are shut."),
                ("GEN. ALARM", LampRed, ga && blink, "The general alarm is sounding."),
            };
            for (int i = 0; i < lamps.Length; i++) { Pilot(d, font, 232 + i * 66, 74, 15, lamps[i].colour, lamps[i].lit, lamps[i].name, lamps[i].tip); }
            Seam(d, 150);
            Engraved(d, font, "REACTOR SCRAM", 105, 162, red: true);
            Scram(d, font, 105, 252, 52, p);
            Say(d, font, "LIFT THE GUARD", 105, 318, 9, Print);

            Engraved(d, font, "REACTOR ROOM FIRE", 300, 162);
            Lens(d, font, 232, 200, 64, LampRed, counting, "RELEASE", "RELEASE\nFloods the reactor room with agent after the countdown. Get everyone out.", () => Act(Do.Release));
            Lens(d, font, 306, 200, 64, LampAmber, false, "ABORT", "ABORT\nStops the countdown.", () => Act(Do.Abort));
            Pilot(d, font, 264, 292, 13, LampAmber, counting, "COUNTDOWN", "Agent release counting down.");
            Pilot(d, font, 338, 292, 13, LampRed, r.AgentCylinder == null, "NO AGENT", "No full agent cylinder at the reactor.");

            // The dampers: a two-way rotary, OPEN and SHUT.
            Engraved(d, font, "VENT DAMPERS", 495, 162);
            bool shut = r.CircleWilliam;
            Part(d, BoardArt.KnobBase, 465, 222, 525, 282);
            foreach (var (word, angle) in new[] { ("OPEN", -45f), ("SHUT", 45f) })
            {
                float a = MathHelper.ToRadians(angle - 90);
                Say(d, font, word, 495 + MathF.Cos(a) * 46, 252 + MathF.Sin(a) * 44, 9, (word == "SHUT") == shut ? Color.Black : Print * 0.75f);
            }
            Shadow(d, 468, 225, 522, 279, 6);
            Turned(d, BoardArt.Knob, 495, 252, 57, MathHelper.ToRadians(knob));
            Say(d, font, "CIRCLE WILLIAM", 495, 318, 9, Print);
            hits.Add((d.R(465, 222, 525, 282), $"VENT DAMPERS: {(shut ? "SHUT" : "OPEN")}\nShut, the reactor room's vents close (Circle William).", () =>
            {
                Act(Do.CircleWilliam, shut ? 0f : 1f);
                Click("ui_switch");
            }));
            Seam(d, 336);

            Engraved(d, font, "GENERAL ALARM", 105, 346, red: true);
            Toggle(d, 66, 392, 34, ga);
            Say(d, font, "ON", 96, 380, 9, Print);
            Say(d, font, "OFF", 96, 408, 9, Print);
            Pilot(d, font, 150, 394, 13, LampRed, ga && blink, "", "The general alarm is sounding.");
            Lens(d, font, 212, 362, 40, LampWhite, false, "TEST", "LAMP TEST\nHold to light every lamp.", () => { }, anyone: true);
            Say(d, font, "LAMP TEST", 232, 412, 8, Print);
            Lens(d, font, 276, 362, 40, LampAmber, false, "SILENCE", "ALARM SILENCE\nQuiets the alarms sounding now. New ones still sound.", () => Act(Do.Silence));
            Say(d, font, "ALARM SILENCE", 296, 412, 8, Print);

            bool ov = r.ManualOverride;
            Engraved(d, font, "CREW OVERRIDE", 462, 346);
            ToggleCustom(d, 408, 392, 34, ov,
                $"REACTOR CREW OVERRIDE: {(ov ? "ON" : "OFF")}\nCaptain only. When ON, any crew member can operate the reactor.",
                () => Act(Do.ManualOverride, ov ? 0f : 1f));
            Say(d, font, "ON", 438, 380, 9, Print);
            Say(d, font, "OFF", 438, 408, 9, Print);
            Pilot(d, font, 512, 392, 13, LampAmber, ov, "UNLOCKED", "Reactor console unlocked for all crew.");
            foreach (var (x, y) in new[] { (22f, 22f), (22f, 418f), (578f, 418f) }) { Part(d, BoardArt.Screw, x - 7, y - 7, x + 7, y + 7); }
            // Close: a black knob in the top right corner with a white X.
            bool overX = d.Over(560, 6, 590, 36);
            Shadow(d, 561, 7, 589, 35, 2);
            Part(d, BoardArt.KnobBase, 560, 6, 590, 36);
            Color cross = overX ? Color.White : new Color(214, 210, 200);
            d.Line(568, 14, 582, 28, cross, 2.5f);
            d.Line(582, 14, 568, 28, cross, 2.5f);
            hits.Add((d.R(560, 6, 590, 36), "CLOSE", () => { open = false; guardUp = false; }));
        }
        if (tip is var (text, at) && GUI.MouseOn == c) { DrawTip(sb, c.Rect, text, at); }
    }

    // SCRAM under its guard: the first click lifts it, the red cap scrams, anywhere else on it lets it drop.
    void Scram(Ink d, ScalableFont font, float cx, float cy, float rr, ReactorSim.Plant? p)
    {
        float cap = rr * 0.72f;
        Shadow(d, cx - rr, cy - rr, cx + rr, cy + rr, rr / 10);
        d.Art(ConsoleArt.ScramBase, cx - rr, cy - rr, cx + rr, cy + rr);
        bool pushed = guardUp && pressed == d.R(cx - cap, cy - cap, cx + cap, cy + cap);
        if (!pushed) { d.Art(ConsoleArt.Glow, cx - cap + 6, cy - cap + 10, cx + cap + 12, cy + cap + 16, Color.Black * 0.6f); }
        float sink = pushed ? 3 : 0;
        d.Art(ConsoleArt.ScramCap, cx - cap + sink, cy - cap + sink * 2, cx + cap - sink, cy + cap + sink, new Color(225, 225, 225));
        if (guardUp) { d.Art(ConsoleArt.GuardOpen, cx - rr, cy - rr - rr * 80 / 88, cx + rr, cy - rr); }
        else { d.Art(ConsoleArt.GuardShut, cx - rr * 1.04f, cy - rr * 1.04f, cx + rr * 1.04f, cy + rr * 1.04f); }
        hits.Add((d.R(cx - rr, cy - rr, cx + rr, cy + rr), "REACTOR SCRAM\nLift the guard, then push the cap. Every rod goes in.", () =>
        {
            Click(guardUp ? "ui_guard_drop" : "ui_guard");
            guardUp = !guardUp;
        }));
        if (guardUp)
        {
            hits.Add((d.R(cx - cap, cy - cap, cx + cap, cy + cap), "REACTOR SCRAM\nPush: every rod goes in.", () =>
            {
                if (p is { ReactorTripped: false }) { Act(Do.Scram); }
                Click("ui_scram");
                guardUp = false;
            }));
        }
    }

    // GENERAL ALARM: a bat toggle, up is on.
    void Toggle(Ink d, float cx, float cy, float size, bool on) =>
        ToggleCustom(d, cx, cy, size, on,
            $"GENERAL ALARM: {(on ? "ON" : "OFF")}\nSounds through the whole boat until switched off.",
            () => Act(Do.GeneralAlarm, on ? 0f : 1f));

    void ToggleCustom(Ink d, float cx, float cy, float size, bool on, string toggleTip, Action onClick)
    {
        Shadow(d, cx - size / 2, cy - size / 2, cx + size / 2, cy + size / 2, 3);
        d.Art(ConsoleArt.Toggle, cx - size / 2, cy - size / 2, cx + size / 2, cy + size / 2);
        float bw = size * 0.45f;
        if (on) { d.Art(ConsoleArt.BatUp, cx - bw / 2, cy - size, cx + bw / 2, cy); }
        else { d.Art(ConsoleArt.BatDown, cx - bw / 2, cy, cx + bw / 2, cy + size); }
        hits.Add((d.R(cx - size * 0.6f, cy - size, cx + size * 0.6f, cy + size), toggleTip, () =>
        {
            onClick();
            Click("ui_switch");
        }));
    }

    void Pilot(Ink d, ScalableFont font, float cx, float cy, float r, Color colour, bool lit, string label, string tip)
    {
        lit |= lampTest;
        Shadow(d, cx - r, cy - r, cx + r, cy + r, 3);
        if (lit) { d.Art(ConsoleArt.Glow, cx - r * 2.3f, cy - r * 2.3f, cx + r * 2.3f, cy + r * 2.3f, colour * 0.45f); }
        Part(d, BoardArt.PilotGlass, cx - r, cy - r, cx + r, cy + r, lit ? Color.Lerp(colour, Color.White, 0.22f) : Color.Lerp(colour, Color.Black, 0.72f));
        Part(d, BoardArt.Pilot, cx - r, cy - r, cx + r, cy + r);
        if (label != "") { Say(d, font, label, cx, cy + r + 10, 9, Print); }
        hits.Add((d.R(cx - r, cy - r, cx + r, cy + r), label == "" ? tip : $"{label}\n{tip}", null));
    }

    // anyone: the buttons that change nothing on the boat (lamp test, opening the panel).
    void Lens(Ink d, ScalableFont font, float x0, float y0, float size, Color colour, bool lit, string word, string tip, Action click, bool anyone = false)
    {
        lit |= lampTest;
        float cx = x0 + size / 2, cy = y0 + size / 2;
        bool down = pressed == d.R(x0, y0, x0 + size, y0 + size);
        float sink = down ? size * 0.07f : 0;
        Shadow(d, x0, y0, x0 + size, y0 + size, down ? 0 : size * 0.1f);
        if (lit) { d.Art(ConsoleArt.Glow, cx - size * 0.9f, cy - size * 0.9f, cx + size * 0.9f, cy + size * 0.9f, colour * 0.45f); }
        Part(d, BoardArt.LensGlass, x0 + sink, y0 + sink * 2, x0 + size - sink, y0 + size, lit ? Color.Lerp(colour, Color.White, 0.22f) : Color.Lerp(colour, Color.Black, 0.75f));
        Part(d, BoardArt.Lens, x0, y0, x0 + size, y0 + size);
        Say(d, font, word, cx, cy + sink * 1.5f, Math.Min(Math.Min(11, size * 0.24f), size * 0.56f / Math.Max(1, Wide(d, font, word, 1))), lit ? new Color(40, 20, 10) : colour * 0.45f);
        hits.Add((d.R(x0, y0, x0 + size, y0 + size), (anyone ? "~" : "") + tip, () => { click(); Click("ui_push"); }));
    }

    void Seam(Ink d, float y)
    {
        d.Line(24, y, w - 24, y, new Color(150, 146, 136), 1);
        d.Line(24, y + 1.5f, w - 24, y + 1.5f, new Color(255, 255, 250), 1);
    }

    void DrawTip(SpriteBatch sb, Rectangle rect, string text, Vector2 at)
    {
        var ink = new Ink(sb, rect, w, h).Scaled(0.85f, 1.3f);
        string[] lines = text.TrimStart('~').Split('\n');
        float lineH = GUIStyle.SmallFont.LineHeight * ink.TextScale / ink.Scale + 2;
        float tw = lines.Max(l => ink.Measure(l)) + 24, th = lineH * lines.Length + 16;
        Vector2 m = (at - ink.P(0, 0)) / ink.Scale + new Vector2(18, 14);
        m.X = Math.Min(m.X, w - tw);
        if (m.Y + th > h) { m.Y = Math.Max(0, m.Y - th - 32); }
        ink.Box(m.X, m.Y, m.X + tw, m.Y + th, new Color(8, 12, 13, 245), Ink.Teal, 2);
        for (int k = 0; k < lines.Length; k++) { ink.Write(lines[k], m.X + 12, m.Y + 8 + lineH * (k + 0.5f), k == 0 ? Ink.Teal : Ink.Text); }
    }

    void Update(float deltaTime, GUICustomComponent c)
    {
        knob += ((reactor?.CircleWilliam == true ? 45 : -45) - knob) * Math.Min(1f, deltaTime * 14f);
        tip = null;
        lampTest = false;
        bool held = PlayerInput.PrimaryMouseButtonHeld();
        if (!held) { pressed = default; }
        if (GUI.MouseOn != c) { return; }
        Vector2 mouse = PlayerInput.MousePosition;
        var hit = hits.LastOrDefault(h => h.box.Contains(mouse));
        if (hit.tip == null)
        {
            if (PlayerInput.PrimaryMouseButtonClicked() && guardUp) { guardUp = false; Click("ui_guard_drop"); }
            return;
        }
        tip = (hit.tip, mouse);
        if (hit.click == null) { return; }
        GUI.MouseCursor = CursorState.Hand;
        bool test = hit.tip.StartsWith("~LAMP TEST");
        bool allowed = hit.tip.StartsWith('~') || hit.tip == "CLOSE" || IsCaptain(Character.Controlled);
        if (PlayerInput.PrimaryMouseButtonDown() && allowed) { pressed = hit.box; }
        lampTest = test && held;
        if (!PlayerInput.PrimaryMouseButtonClicked()) { return; }
        if (allowed) { hit.click(); }
        else { GUI.AddMessage("Captain only.", GUIStyle.Red); }
    }

    // AutoTest: both boards for this reactor, drawn into the batch at the given rects.
    public static void DrawForTest(SpriteBatch sb, NucReactor r, Rectangle stripAt, Rectangle panelAt)
    {
        reactor = r;
        var c = new GUICustomComponent(new RectTransform(stripAt.Size, null), (_, _) => { });
        c.RectTransform.AbsoluteOffset = stripAt.Location;
        strip.Draw(sb, c);
        c.RectTransform.NonScaledSize = panelAt.Size;
        c.RectTransform.AbsoluteOffset = panelAt.Location;
        panel.Draw(sb, c);
    }
}
