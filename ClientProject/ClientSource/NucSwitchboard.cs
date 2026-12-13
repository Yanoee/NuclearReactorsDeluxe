using System.IO;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ReactorSim;

namespace NuclearReactorsDeluxe;

// The SWITCHBOARD page (design/41 phase 3), after real ship switchboards: three cream doors with engraved plates, rotary
// selectors with pilot lamps, square lit push buttons, seven-segment readouts and taped notes.
//   A  REACTOR CONTROL: central rod, AUTO and its setpoint, scram reset, overdrive, the coolant pumps, battle short.
//   B  TURBINE · STEAM: the turbine, its valve, the steam valves V.1 V.2 V.3, the accumulator, the generator.
//   C  EMERGENCY · ELECTRICAL: the emergency generator and its tanks, what the plant runs on, fire suppression and its
//      cylinders, the vent flaps, the sea flood valve, lamp test and the dimmer.
// design/49: the doors fill the page on hammertone grey, split by screwed sub-plates. Buttons go in when pushed and the
// latching ones stay in; knobs turn, covers lift, the generator's handle pulls. With no power the board goes dark.
// Colours: red is open, running or withdrawn; green is closed, stopped or safe. Art from Art/switchboard_ui.py.
public partial class NucReactor
{
    internal GUICustomComponent? board;
    // push: the sound a push control makes going in ("" for knobs, plates and covers)
    internal readonly List<(Rectangle box, string tip, Action? click, bool ok, string push)> boardHits = [];
    (string tip, Vector2 at)? boardTip;
    bool battleCoverOpen, lampTest, dimmed;
    internal string pressing = "";
    string pressSound = "";
    string advised = "";  // the push control held down, by its tip and its box
    Rectangle pressed;
    float floodHold, frame;
    double lastBoardDraw;
    readonly Dictionary<string, float> shown = [];  // knob angles and cover lifts as drawn, easing to where they should be
    // The generator's pull starter: -1 when nobody is pulling, else the good pulls so far (three start it).
    int genPulls = -1;
    double genSince, genLastPull, genStarted = -9;

    // No power on the plant: every lamp and display on the console is out.
    bool blackout => PowerSource == "NONE";

    internal static class BoardArt
    {
        public static readonly ConsoleArt.Piece Plate = new(0, 0, 96, 24, 12), PlateRed = new(0, 24, 96, 24, 12), Tape = new(0, 48, 96, 28, 10),
            Sticky = new(96, 0, 64, 64), Lens = new(160, 0, 48, 48), LensGlass = new(208, 0, 48, 48), Pilot = new(256, 0, 32, 32),
            PilotGlass = new(288, 0, 32, 32), Knob = new(320, 0, 48, 48), KnobBase = new(368, 0, 48, 48), KeyUp = new(416, 0, 48, 32, 10),
            KeyDown = new(416, 32, 48, 32, 10), Tee = new(464, 0, 48, 48), Screw = new(0, 80, 16, 16), Steel = new(96, 64, 96, 96, 16),
            Drum = new(192, 64, 64, 32, 8), Cover = new(320, 64, 64, 40, 8), KeySwitch = new(192, 96, 48, 48), Lamp = new(256, 96, 64, 40);

        public static Texture2D? Sheet => ConsoleArt.Texture("switchboard.png");
        public static Texture2D? Door(int i) => ConsoleArt.Texture($"door{i}.png");
        public static Texture2D? Hammertone => ConsoleArt.Texture("hammertone.png");

        // Engraving and pen, at the size they're drawn. Each size is made once and kept: the console, the nav strip and the
        // bridge panel all draw at different sizes in the same frame, and remaking fonts every frame ran FreeType out.
        static readonly Dictionary<(string, uint), ScalableFont> fonts = new();
        static readonly string FontDir = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(BoardArt).Assembly.Location)!, "..", "..", "Content", "Fonts"));

        public static (ScalableFont engraving, ScalableFont pen) Fonts(float scale)
        {
            ScalableFont Font(string file, float size)
            {
                var key = (file, (uint)Math.Max(6, Math.Round(size * scale)));
                if (!fonts.TryGetValue(key, out var font)) { fonts[key] = font = new ScalableFont(file, key.Item2, GameMain.Instance.GraphicsDevice, dynamicLoading: true); }
                return font;
            }
            return (Font("Content/Fonts/Oswald-Bold.ttf", 13), Font(Path.Combine(FontDir, "PatrickHand-Regular.ttf"), 18));
        }
    }

    internal static readonly Color LampRed = new(240, 56, 40), LampGreen = new(60, 226, 96), LampAmber = new(255, 172, 40), LampWhite = new(244, 240, 226),
        Print = new(30, 28, 24);

    static Ink BoardInk(SpriteBatch? sb, Rectangle r) => new Ink(sb!, r, 580f * r.Width / Math.Max(1, r.Height), 580);

    // Each door has its own canvas, 580 x 564 units, side by side across the page.
    static Ink DoorInk(SpriteBatch? sb, Rectangle r, int door)
    {
        var ink = BoardInk(sb, r);
        float w = (ink.Area.Width / ink.Scale - 16 - 24) / 3, x = 8 + door * (w + 12);
        return new Ink(sb!, ink.R(x, 8, x + w, 572), 580, 564).Scaled(0.5f, 3f);
    }

    static (float x, float y, float size) TankSocket(int k) => (190 + k * 120, 82, 76);
    static (float x, float y, float size) AgentSocket(int k) => (110 + k * 76, 364, 64);

    Rectangle? BoardSlotRect(int i)
    {
        if (board == null || page != SwitchboardPage || i < GeneratorSlot || i >= BlanketSlot) { return null; }
        var door = DoorInk(null, board.Rect, 2);
        var (x, y, s) = i < AgentSlot ? TankSocket(i - GeneratorSlot) : AgentSocket(i - AgentSlot);
        return door.R(x, y, x + s, y + s);
    }

    // ---- Drawing pieces ----

    internal static void Part(Ink d, ConsoleArt.Piece piece, float x0, float y0, float x1, float y1, Color? tint = null)
    {
        if (BoardArt.Sheet is Texture2D sheet) { ConsoleArt.Draw(d.Batch, d.R(x0, y0, x1, y1), piece, tint, sheet); }
    }

    internal static void Turned(Ink d, ConsoleArt.Piece piece, float cx, float cy, float size, float angle, Color? tint = null)
    {
        if (BoardArt.Sheet is not Texture2D tex) { return; }
        Rectangle src = piece.Rect;
        d.Batch.Draw(tex, d.P(cx, cy), src, tint ?? Color.White, angle, new Vector2(src.Width, src.Height) / 2, size * d.Scale / src.Width, SpriteEffects.None, 0);
    }

    // Text in one of the board's fonts, size in units; align -1 left, 0 centre, 1 right; vertically centred.
    internal static void Say(Ink d, ScalableFont font, string text, float x, float y, float size, Color colour, int align = 0, float angle = 0f)
    {
        float s = size * d.Scale / font.Size;
        Vector2 m = font.MeasureString(text);
        var origin = new Vector2(align < 0 ? 0 : align == 0 ? m.X / 2 : m.X, m.Y / 2);
        font.DrawString(d.Batch, text, d.P(x, y), colour, angle, origin, new Vector2(s), SpriteEffects.None, 0f);
    }

    internal static float Wide(Ink d, ScalableFont font, string text, float size) => font.MeasureString(text).X * size / font.Size;

    // An engraved name plate, centred on cx, its top at y.
    internal static void Engraved(Ink d, ScalableFont font, string name, float cx, float y, bool red = false, float size = 12)
    {
        float w = Wide(d, font, name, size) + 40;
        Part(d, red ? BoardArt.PlateRed : BoardArt.Plate, cx - w / 2, y, cx + w / 2, y + 22);
        Say(d, font, name, cx, y + 11, size, red ? new Color(250, 240, 236) : Print);
    }

    // A strip of masking tape with pen on it; the writing shrinks to stay on the tape.
    internal static void Taped(Ink d, ScalableFont pen, float x0, float y0, float x1, float y1, float angle, params string[] lines)
    {
        float cx = (x0 + x1) / 2, cy = (y0 + y1) / 2, rad = MathHelper.ToRadians(angle);
        if (BoardArt.Sheet is Texture2D tex)
        {
            Rectangle src = BoardArt.Tape.Rect;
            d.Batch.Draw(tex, d.P(cx, cy), src, Color.White, rad, new Vector2(src.Width, src.Height) / 2,
                new Vector2((x1 - x0) * d.Scale / src.Width, (y1 - y0) * d.Scale / src.Height), SpriteEffects.None, 0);
        }
        float step = (y1 - y0 - 8) / lines.Length, size = Math.Min(17, step * 0.95f);
        foreach (string line in lines) { size = Math.Min(size, (x1 - x0 - 16) / Math.Max(1, Wide(d, pen, line, 1))); }
        for (int k = 0; k < lines.Length; k++)
        {
            float dy = (k - (lines.Length - 1) / 2f) * step;
            Say(d, pen, lines[k], cx - MathF.Sin(rad) * dy, cy + MathF.Cos(rad) * dy, size, Ink2, 0, rad);
        }
    }

    static readonly Color Ink2 = new(40, 36, 60);  // ballpoint

    // A blanking plate screwed over the place an upgrade would go.
    static void Blanked(Ink d, ScalableFont pen, float x0, float y0, float x1, float y1, string what)
    {
        Part(d, BoardArt.Steel, x0, y0, x1, y1);
        foreach (var (sx, sy) in new[] { (x0 + 6, y0 + 6), (x1 - 18, y0 + 6), (x0 + 6, y1 - 18), (x1 - 18, y1 - 18) }) { Part(d, BoardArt.Screw, sx, sy, sx + 12, sy + 12); }
        float cy = (y0 + y1) / 2;
        Taped(d, pen, x0 + 26, cy - 22, x1 - 26, cy + 22, -3, "NOT FITTED", what);
    }

    // Where two sub-plates meet: a dark seam with a lit lower lip, a screw in each plate's corners.
    static void Seam(Ink d, float y)
    {
        d.Box(16, y - 3, 564, y + 3, new Color(26, 26, 24));
        d.Line(16, y - 3.5f, 564, y - 3.5f, new Color(120, 116, 104), 1);
        d.Line(16, y + 3.5f, 564, y + 3.5f, new Color(250, 248, 238), 1);
        foreach (float sx in new[] { 24f, 556f })
        {
            Part(d, BoardArt.Screw, sx - 4, y - 15, sx + 4, y - 7);
            Part(d, BoardArt.Screw, sx - 4, y + 7, sx + 4, y + 15);
        }
    }

    void Glow(Ink d, float cx, float cy, float r, Color colour) => d.Art(ConsoleArt.Glow, cx - r, cy - r, cx + r, cy + r, colour * (dimmed ? 0.15f : 0.45f));

    // The soft shadow a raised part throws down and to the right; it shrinks to nothing as the part goes in.
    internal static void Shadow(Ink d, float x0, float y0, float x1, float y1, float lift) =>
        d.Art(ConsoleArt.Glow, x0 - 2 + lift, y0 + lift * 1.5f, x1 + 2 + lift * 1.5f, y1 + 4 + lift * 2, Color.Black * (0.55f * Math.Min(1, lift / 3)));

    Color LitGlass(Color colour) => dimmed ? Color.Lerp(colour, Color.Black, 0.3f) : Color.Lerp(colour, Color.White, 0.22f);

    // A drawn value easing towards its target: knobs turn and covers lift instead of jumping.
    float Ease(string key, float target, float speed = 14)
    {
        float now = shown.TryGetValue(key, out float was) ? was + (target - was) * Math.Min(1, frame * speed) : target;
        shown[key] = now;
        return now;
    }

    // A round pilot lamp. Lamp test lights them all; with no power none of them.
    // A pilot lamp. Like a real push-to-test lamp it lights while pushed, so a dark one can be checked for a dead bulb.
    void Pilot(Ink d, ScalableFont font, float cx, float cy, Color colour, bool lit, string label = "")
    {
        bool pushed = pressed == d.R(cx - 13, cy - 13, cx + 13, cy + 13);
        lit = (lit || lampTest || pushed) && !blackout;
        Shadow(d, cx - 13, cy - 13, cx + 13, cy + 13, pushed ? 0 : 3);
        if (lit) { Glow(d, cx, cy, 30, colour); }
        Part(d, BoardArt.PilotGlass, cx - 13, cy - 13, cx + 13, cy + 13, lit ? LitGlass(colour) : Color.Lerp(colour, Color.Black, 0.72f));
        Part(d, BoardArt.Pilot, cx - 13, cy - 13, cx + 13, cy + 13);
        if (label != "") { Say(d, font, label, cx, cy + 22, 9, Print); }
        Hit(d, cx - 13, cy - 13, cx + 13, cy + 13, $"{label} LAMP\nPush to test the bulb.".TrimStart(), () => { }, push: "ui_push");
    }

    // A square lit push button with its word on the glass. It goes in while held; a latching one stays in.
    // One that can't be pushed now stays dark in its own colour.
    void Lens(Ink d, ScalableFont font, float x0, float y0, float size, Color colour, bool lit, string word, string tip, Action? click = null,
        bool ok = true, bool? latched = null)
    {
        lit = (lit || lampTest) && !blackout;
        bool latching = latched != null;  // a latching one sounds different from a plain push
        bool dead = !ok && click != null && latched != true;  // can't be pushed now: darker in its own colour; the tip says why
        float cx = x0 + size / 2, cy = y0 + size / 2;
        // Held, it goes right in and its shadow goes; a latched one stays half in.
        float depth = ok && pressed == d.R(x0, y0, x0 + size, y0 + size) ? 1 : latched == true ? 0.5f : 0;
        bool down = depth > 0;
        float sink = size * 0.07f * depth;
        Shadow(d, x0, y0, x0 + size, y0 + size, size * 0.1f * (1 - depth));
        if (lit) { Glow(d, cx, cy, size * 0.9f, colour); }
        Color glass = lit ? LitGlass(colour) : Color.Lerp(colour, Color.Black, dead ? 0.86f : 0.75f);
        Part(d, BoardArt.LensGlass, x0 + sink, y0 + sink * 2, x0 + size - sink, y0 + size, down && !lit ? Color.Lerp(glass, Color.Black, 0.25f) : glass);
        Part(d, BoardArt.Lens, x0, y0, x0 + size, y0 + size);
        Say(d, font, word, cx, cy + sink * 1.5f, Math.Min(Math.Min(11, size * 0.24f), size * 0.56f / Math.Max(1, Wide(d, font, word, 1))), lit ? new Color(40, 20, 10) : colour * 0.45f);
        Hit(d, x0, y0, x0 + size, y0 + size, tip, click, ok, latching ? "ui_latch" : "ui_push");
    }

    // A rotary selector: the knob turns to the chosen position; a click turns it to the next.
    void Rotary(Ink d, ScalableFont font, float cx, float cy, float r, string[] positions, int at, string tip, Action? click, bool ok = true)
    {
        float Angle(int k) => positions.Length == 2 ? (k == 0 ? -45 : 45) : (k - 1) * 60f;
        Part(d, BoardArt.KnobBase, cx - r, cy - r, cx + r, cy + r);
        for (int k = 0; k < positions.Length; k++)
        {
            float a = MathHelper.ToRadians(Angle(k) - 90);
            d.Line(cx + MathF.Cos(a) * (r + 1), cy + MathF.Sin(a) * (r + 1), cx + MathF.Cos(a) * (r + 5), cy + MathF.Sin(a) * (r + 5), Print, 2);
            Say(d, font, positions[k], cx + MathF.Cos(a) * (r + 16), cy + MathF.Sin(a) * (r + 14), 9, k == at ? Color.Black : Print * 0.75f);
        }
        Shadow(d, cx - r * 0.9f, cy - r * 0.9f, cx + r * 0.9f, cy + r * 0.9f, r * 0.2f);
        Turned(d, BoardArt.Knob, cx, cy, r * 1.9f, MathHelper.ToRadians(Ease(tip, Angle(at))), ok ? Color.White : new Color(170, 170, 170));
        Hit(d, cx - r, cy - r, cx + r, cy + r, tip, click, ok);
    }

    void Key(Ink d, ScalableFont font, float x0, float y0, float x1, float y1, string word, string tip, Action? click, bool ok = true)
    {
        bool down = ok && pressed == d.R(x0, y0, x1, y1);
        Shadow(d, x0, y0, x1, y1, down ? 0 : 3);
        Part(d, down ? BoardArt.KeyDown : BoardArt.KeyUp, x0, y0 + (down ? 2 : 0), x1, y1 + (down ? 2 : 0));
        Say(d, font, word, (x0 + x1) / 2, (y0 + y1) / 2 + (down ? 1 : 0), 10, ok ? new Color(226, 224, 216) : new Color(120, 120, 116));
        Hit(d, x0, y0, x1, y1, tip, click, ok, "ui_push");
    }

    // A clear flip guard hinged along its top: it folds up out of the way when lifted.
    void Guard(Ink d, string key, float x0, float y0, float x1, float y1, bool up)
    {
        float lift = Ease(key, up ? 1 : 0, 10);
        if (lift < 0.98f) { ConsoleArt.Draw(d.Batch, d.R(x0, y0, x1, y0 + (y1 - y0) * (1 - lift)), ConsoleArt.GuardShut); }
        if (lift > 0.4f) { ConsoleArt.Draw(d.Batch, d.R(x0, y0 - 16 * lift, x1, y0), ConsoleArt.GuardOpen); }
    }

    void Readout(Ink d, float x0, float y0, float x1, float y1, string value, Color colour, int digits, string tip)
    {
        Segments(d, x0, y0, x1, y1, lampTest ? new string('8', digits) : value, dimmed ? colour * 0.6f : colour, digits, "");
        Hit(d, x0, y0, x1, y1, tip);
    }

    // Two small black keys for a setpoint, up and down.
    void Arrows(Ink d, float x, float y, string tip, Action up, Action down, bool ok)
    {
        for (int k = 0; k < 2; k++)
        {
            float y0 = y + k * 21;
            d.Box(x, y0, x + 20, y0 + 19, new Color(24, 24, 24), new Color(90, 90, 86), 1);
            float cx = x + 10, cy = y0 + 9.5f, s = k == 0 ? -1 : 1;
            d.Line(cx - 5, cy - s * 3, cx, cy + s * 3, ok ? LampWhite : Ink.Dim, 2);
            d.Line(cx, cy + s * 3, cx + 5, cy - s * 3, ok ? LampWhite : Ink.Dim, 2);
            Action step = k == 0 ? up : down;
            Hit(d, x, y0, x + 20, y0 + 19, tip, () => { step(); Click("ui_key"); }, ok);
        }
    }

    void Hit(Ink d, float x0, float y0, float x1, float y1, string tip, Action? click = null, bool ok = true, string push = "") =>
        boardHits.Add((d.R(x0, y0, x1, y1), tip, click, ok, push));

    // The control the advice chip is about gets a blinking teal frame.
    void Pointed(Ink d, string what, float x0, float y0, float x1, float y1)
    {
        if (advised == what && Timing.TotalTime % 1.0 < 0.6) { d.Box(x0 - 5, y0 - 5, x1 + 5, y1 + 5, Color.Transparent, Ink.Teal, 3); }
    }

    // ---- The board. Each door's inside runs from about 22 to 556 across and 16 to 548 down; the latches sit on the
    // right edge at 153 and 401, so nothing goes past 520 there. ----

    void DrawBoard(SpriteBatch sb, GUICustomComponent c)
    {
        if (Plant is not Plant p) { return; }
        boardHits.Clear();
        frame = (float)Math.Clamp(Timing.TotalTime - lastBoardDraw, 0, 0.1);
        lastBoardDraw = Timing.TotalTime;
        advised = AdviceTarget(p);
        if (BoardArt.Hammertone is Texture2D paint) { sb.Draw(paint, c.Rect, Color.White); }
        else { ConsoleArt.Draw(sb, c.Rect, ConsoleArt.Plate); }
        var (font, pen) = BoardArt.Fonts(DoorInk(sb, c.Rect, 0).Scale);
        for (int i = 0; i < 3; i++)
        {
            var d = DoorInk(sb, c.Rect, i);
            d.Box(4, 6, 586, 570, Color.Black * 0.35f);  // the door's shadow on the cabinet
            if (BoardArt.Door(i) is Texture2D door) { sb.Draw(door, d.R(0, 0, 580, 564), Color.White); }
            Engraved(d, font, i switch { 0 => "A   REACTOR CONTROL", 1 => "B   TURBINE · STEAM", _ => "C   EMERGENCY · ELECTRICAL" }, 290, 18);
        }
        DoorA(DoorInk(sb, c.Rect, 0), font, pen, p);
        DoorB(DoorInk(sb, c.Rect, 1), font, pen, p);
        DoorC(DoorInk(sb, c.Rect, 2), font, pen, p);
        // No power: the board is dark but for the emergency lamp, on its own battery over the generator.
        if (blackout) { GUI.DrawRectangle(sb, c.Rect, Color.Black * 0.4f, isFilled: true); }
        var lamp = DoorInk(sb, c.Rect, 2);
        if (blackout) { lamp.Art(ConsoleArt.Glow, 454, 4, 554, 104, new Color(255, 210, 140) * 0.8f); }
        Part(lamp, BoardArt.Lamp, 478, 40, 530, 66, blackout ? Color.White : new Color(176, 172, 160));
        if (boardTip != null && GUI.MouseOn == c) { tipOn = (this, c.Rect); }
    }

    // The hover tip goes on after the inventory, so the slots never cover it.
    static (NucReactor reactor, Rectangle rect)? tipOn;

    void DrawBoardTip(SpriteBatch sb, Rectangle rect)
    {
        if (boardTip is not var (tip, at)) { return; }
        var ink = BoardInk(sb, rect).Scaled(0.85f, 1.3f);
        string[] lines = tip.Split('\n');
        float lineH = GUIStyle.SmallFont.LineHeight * ink.TextScale / ink.Scale + 2;
        float w = lines.Max(l => ink.Measure(l)) + 24, h = lineH * lines.Length + 16, W = ink.Area.Width / ink.Scale;
        Vector2 m = (at - ink.P(0, 0)) / ink.Scale + new Vector2(18, 14);
        m.X = Math.Min(m.X, W - w);
        // No room under the cursor, or the generator's diesel slots are under it: above it, never over what you point at.
        if (m.Y + h > 580 || tip.StartsWith("EMERGENCY GENERATOR")) { m.Y = Math.Max(0, m.Y - h - 32); }
        ink.Box(m.X, m.Y, m.X + w, m.Y + h, new Color(8, 12, 13, 245), Ink.Teal, 2);
        for (int k = 0; k < lines.Length; k++) { ink.Write(lines[k], m.X + 12, m.Y + 8 + lineH * (k + 0.5f), k == 0 ? Ink.Teal : Ink.Text); }
    }

    [HarmonyLib.HarmonyPatch(typeof(Inventory), nameof(Inventory.DrawFront))]
    static class TipOverSlots
    {
        static void Postfix(Inventory __instance, SpriteBatch spriteBatch)
        {
            if (tipOn is var (reactor, rect) && __instance == reactor.item.OwnInventory)
            {
                reactor.DrawBoardTip(spriteBatch, rect);
                tipOn = null;
            }
        }
    }

    // The board's own LEDs and readouts show the tanks and cylinders: no vanilla bar over them.
    [HarmonyLib.HarmonyPatch(typeof(Inventory), "DrawItemStateIndicator")]
    static class NoBarsOnTheBoard
    {
        static bool Prefix(Inventory inventory) =>
            !(inventory is ItemInventory { Owner: Item owner } && owner.GetComponent<NucReactor>() is { } r && r.console is { Visible: true } && r.page == SwitchboardPage);
    }

    void DoorA(Ink d, ScalableFont font, ScalableFont pen, Plant p)
    {
        bool manual = !p.Automation;
        Engraved(d, font, "CENTRAL ROD", 140, 52);
        Rotary(d, font, 80, 114, 24, ["IN", "OUT"], p.ShutdownBankOut ? 1 : 0,
            "CENTRAL ROD\nOut before the other rods, all the way. In with a scram.",
            () => { Act(Do.CentralRod, !p.ShutdownBankOut); Click("ui_switch"); }, manual && !p.ReactorTripped && (!blackout || p.ShutdownBankOut));
        Pointed(d, "ctr", 56, 90, 104, 138);
        bool moving = p.ShutdownBank > 0.002 && p.ShutdownBank < 0.998, blink = Timing.TotalTime % 0.8 < 0.4;
        Pilot(d, font, 168, 106, LampGreen, p.ShutdownBank <= 0.002 || moving && !p.ShutdownBankOut && blink, "IN");
        Pilot(d, font, 210, 106, LampRed, p.ShutdownBank >= 0.998 || moving && p.ShutdownBankOut && blink, "OUT");

        Engraved(d, font, "AUTO REGULATOR", 410, 52);
        if (HasRegulator)
        {
            Rotary(d, font, 318, 114, 24, ["MAN", "AUTO"], AutoTemp ? 1 : 0, "AUTO\nThe regulator takes the rods and holds T-avg.",
                () => { Act(Do.Auto, !AutoTemp); Click("ui_switch"); }, !blackout || AutoTemp);
            Readout(d, 360, 92, 450, 132, $"{p.TAvgSetpoint:0}", LampRed, 3, "T-AVG SETPOINT\nWhat AUTO holds, 290 to 310 °C.");
            Arrows(d, 456, 92, "T-AVG SETPOINT\nOne degree a click.", () => Act(Do.Setpoint, (float)p.TAvgSetpoint + 1), () => Act(Do.Setpoint, (float)p.TAvgSetpoint - 1), true);
            Say(d, font, "T-AVG SET °C", 405, 146, 9, Print);
            Pilot(d, font, 510, 106, LampGreen, p.Automation, "AUTO");
        }
        else { Blanked(d, pen, 290, 80, 520, 156, "regulator upgrade"); }

        Seam(d, 168);
        Engraved(d, font, "SCRAM RESET", 105, 178);
        Lens(d, font, 66, 200, 78, LampAmber, p.ReactorTripped && Timing.TotalTime % 1.6 < 1.1, "RESET",
            "SCRAM RESET\nClears a scram once its cause is gone. Dark: nothing to clear.", () => Act(Do.Reset), !blackout && (p.ReactorTripped || !PowerOn));
        Pointed(d, "reset", 66, 200, 144, 278);
        Say(d, pen, "lit = reset possible", 105, 294, 14, Ink2);
        Engraved(d, font, "OVERDRIVE", 270, 178);
        Rotary(d, font, 240, 238, 24, ["NORM", "120%"], p.Overdrive > 1 ? 1 : 0, "OVERDRIVE\nExtra output for a short spell. Wears the reactor.",
            () => { Act(Do.Overdrive, !(p.Overdrive > 1)); Click("ui_switch"); }, (!p.OverdriveCooling && !blackout) || p.Overdrive > 1);
        Pilot(d, font, 306, 232, LampAmber, p.Overdrive > 1, p.OverdriveCooling ? "COOLING" : "ON");
        Taped(d, pen, 360, 190, 530, 296, -2, "RESTART:", "1. RESET", "2. CTR ROD OUT", "3. RODS UP SLOW", "(watch SUR!)");

        Seam(d, 320);
        Engraved(d, font, "PRIMARY COOLANT PUMPS", 290, 330);
        for (int i = 0; i < 2; i++)
        {
            float x = i == 0 ? 0 : 270;
            int at = (int)p.Pumps[i];
            Do pump = i == 0 ? Do.PumpA : Do.PumpB;
            Engraved(d, font, i == 0 ? "PUMP A" : "PUMP B", x + 150, 362);
            Rotary(d, font, x + 92, 420, 24, ["OFF", "SLOW", "FAST"], at, $"COOLANT PUMP {(i == 0 ? 'A' : 'B')}\nOff, slow, fast. AUTO runs them itself.",
                () => { Act(pump, (at + 1) % 3); Click("ui_switch"); }, manual);
            Pointed(d, "pumps", x + 68, 396, x + 116, 444);
            Pilot(d, font, x + 160, 414, LampGreen, at == 0, "OFF");
            Pilot(d, font, x + 196, 414, LampAmber, at == 1, "SLOW");
            Pilot(d, font, x + 232, 414, LampRed, at == 2, "FAST");
            if (i == 1 && p.WornPumpBearing) { Say(d, pen, "bearing worn!", x + 196, 452, 15, LampRed * 0.9f); }
        }
        if (p.Automation) { Say(d, pen, "pumps: hands off while AUTO is on", 290, 458, 15, Ink2); }

        Seam(d, 470);
        Engraved(d, font, "BATTLE SHORT", 105, 480, red: true);
        float kx = 70, ky = 510;
        Shadow(d, kx, ky, kx + 64, ky + 30, 3);
        Part(d, BoardArt.KeyUp, kx, ky, kx + 64, ky + 30);
        Say(d, font, p.TripsBypassed ? "ON" : "OFF", kx + 32, ky + 15, 11, p.TripsBypassed ? LampRed : new Color(255, 220, 140));
        Guard(d, "battle", kx - 4, ky - 4, kx + 68, ky + 34, battleCoverOpen || p.TripsBypassed);
        Hit(d, kx - 4, ky - 4, kx + 68, ky + 34, "BATTLE SHORT\nEvery automatic trip off. Lift the cover, then the key.", () =>
        {
            if (!battleCoverOpen && !p.TripsBypassed) { battleCoverOpen = true; Click("ui_guard"); return; }
            Act(Do.BattleShort, !p.TripsBypassed);
            Click("ui_switch");
            battleCoverOpen = false;
        });
        Pilot(d, font, 176, 516, LampRed, p.TripsBypassed, "TRIPS OFF");
        Taped(d, pen, 222, 488, 404, 534, 3, "BATTLE SHORT =", "no trips at all. captain's call");
    }

    void DoorB(Ink d, ScalableFont font, ScalableFont pen, Plant p)
    {
        Engraved(d, font, "TG-1 TURBINE", 140, 52);
        bool faulted = Alarms.TurbineTrip(p), flash = Timing.TotalTime % 0.8 < 0.45;
        // A latching pair: the one pushed stays in and the other jumps out.
        Lens(d, font, 66, 82, 62, LampRed, !p.TurbineTripped, "START", "TURBINE START\nNeeds a hot core and steam. Stays in while it runs.",
            () => Act(Do.StartTurbine), p.CanStartTurbine, latched: !p.TurbineTripped);
        Pointed(d, "start", 66, 82, 128, 144);
        Lens(d, font, 150, 82, 62, LampGreen, p.TurbineTripped && (!faulted || flash), "TRIP", "TURBINE TRIP\nStops the turbine. Flashing after a trip.",
            () => Act(Do.TripTurbine), !p.TurbineTripped, latched: p.TurbineTripped);
        Say(d, font, "PUSH-TO-LOCK", 140, 151, 8, Print * 0.8f);
        string state = p.TurbineTripped ? (faulted ? $"TRIP: {p.TurbineTripCause.ToUpperInvariant()}" : p.Omega > 0.05 ? $"COASTING {p.Omega * 3600:0}" : "STOPPED") :
            p.OnAccumulator ? "ON ACCUMULATOR" : p.TurbineRunback ? "RUNBACK" : "RUNNING";
        Vfd(d, 40, 160, 240, 182, [(state, faulted ? Ink.Red : Ink.Teal)]);

        Engraved(d, font, "GOVERNOR VALVE", 400, 52);
        Readout(d, 330, 86, 450, 130, $"{p.Throttle * 100:0}", LampRed, 3, "GOVERNOR VALVE\nHow far open. The TURBINE lever on REACTOR is its limit.");
        Say(d, font, $"VALVE %   LIMIT {p.TurbineLimit * 100:0}", 390, 144, 9, Print);
        Pilot(d, font, 500, 106, LampAmber, p.TurbineRunback, "RUNBACK");

        Seam(d, 196);
        Engraved(d, font, "STEAM VALVES", 290, 206);
        for (int k = 0; k < 2; k++)
        {
            float cx = 110 + k * 178;
            bool shut = k == 0 ? p.InletShut : p.CrossoverShut;
            int v = k;
            string tip = k == 0 ? "MAIN STOP VALVE V.1\nThe main steam line to the turbine." : "CROSSOVER VALVE V.2\nThe small pipe over the casing. Shut: less output.";
            Engraved(d, font, k == 0 ? "MAIN STOP V.1" : "CROSSOVER V.2", cx, 238);
            Lens(d, font, cx - 52, 268, 46, LampRed, !shut, "OPEN", tip, () => { if (shut) { Act(Do.Valve, v * 2); } }, latched: !shut);
            Lens(d, font, cx + 6, 268, 46, LampGreen, shut, "SHUT", tip, () => { if (!shut) { Act(Do.Valve, v * 2 + 1); } }, latched: shut);
            Pointed(d, "valves", cx - 52, 268, cx + 52, 314);
        }
        Engraved(d, font, "STEAM DUMP V.3", 466, 238);
        Rotary(d, font, 444, 302, 18, ["AUTO", "OPEN", "SHUT"], p.DumpMode,
            "STEAM DUMP V.3\nAUTO spills spare steam to the condenser by itself. OPEN or SHUT holds it there.",
            () => { Act(Do.DumpMode, (p.DumpMode + 1) % 3); Click("ui_switch"); });
        Pilot(d, font, 514, 288, LampRed, p.SteamDump > 0.05, "DUMP OPEN");
        Taped(d, pen, 70, 324, 510, 346, -1, "steam leak? shut its valve HERE, then wrench it at the turbine");

        Seam(d, 372);
        Engraved(d, font, "STEAM ACCUMULATOR", 140, 382);
        if (AccumulatorLevel > 0)
        {
            Rotary(d, font, 76, 444, 24, ["HOLD", "AUTO"], p.AccumulatorHold ? 0 : 1, "ACCUMULATOR\nHOLD keeps the charge. AUTO fills it and feeds the turbine on a trip.",
                () => { Act(Do.AccumHold, !p.AccumulatorHold); Click("ui_switch"); });
            Readout(d, 128, 424, 238, 460, $"{p.Accumulator * 100:0}", LampRed, 3, "ACCUMULATOR CHARGE %");
            Say(d, font, "CHARGE %", 183, 472, 9, Print);
            Pilot(d, font, 76, 504, LampAmber, p.OnAccumulator, "ON ACCUM");
        }
        else { Blanked(d, pen, 36, 412, 262, 536, "accumulator upgrade"); }

        Engraved(d, font, "GENERATOR", 410, 382);
        (string label, string value, string tip)[] meters =
        [
            ("kW OUT", $"{p.ElectricOutput * Scale:0}", "GENERATOR OUTPUT kW"),
            ("LOAD kW", $"{Load:0}", "WHAT THE SUB DRAWS kW"),
            ("RPM", $"{p.Omega * 3600:0}", "TURBINE SPEED\n3600 is right."),
        ];
        for (int k = 0; k < 3; k++)
        {
            Readout(d, 300, 410 + k * 38, 440, 442 + k * 38, meters[k].value, LampRed, 4, meters[k].tip);
            Say(d, font, meters[k].label, 448, 426 + k * 38, 9, Print, -1);
        }
        Vfd(d, 300, 524, 540, 544, [($"VOLTS {p.Voltage:0.00}   TO SUB {p.GridOutput * Scale:0} kW", p.Voltage < 0.95 || p.Voltage > 1.1 ? Ink.Amber : Ink.Teal)]);
    }

    void DoorC(Ink d, ScalableFont font, ScalableFont pen, Plant p)
    {
        Engraved(d, font, "EMERG. GENERATOR", 140, 52);
        // The pull starter: a T-handle that slides out of its cup while pulled.
        const string teeTip = "EMERGENCY GENERATOR\nPull in the green three times to start it. Pull once to stop it. Burns diesel.";
        float pulled = Ease("tee", pressed == d.R(40, 84, 110, 154) ? 1 : 0, 18);
        Part(d, BoardArt.KnobBase, 49, 90, 101, 142);
        d.Box(73, 116, 77, 116 + pulled * 18, new Color(150, 152, 154));
        Shadow(d, 43, 96 + pulled * 18, 107, 120 + pulled * 18, 3 + pulled * 4);
        Part(d, BoardArt.Tee, 43, 92 + pulled * 18, 107, 156 + pulled * 18);
        Hit(d, 40, 84, 110, 154, teeTip, PullGenerator, GeneratorRunning || GeneratorTanks.Any(), "ui_push");
        Pointed(d, "gen", 40, 84, 110, 154);
        Say(d, font, "PULL", 75, 170, 10, Print);
        Pilot(d, font, 146, 104, LampRed, GeneratorRunning, "RUN");
        for (int k = 0; k < 3; k++)
        {
            var (x, y, s) = TankSocket(k);
            Socket(d, GeneratorSlot + k, x, y, s);
            Item? tank = item.OwnInventory?.GetItemAt(GeneratorSlot + k);
            Readout(d, x - 14, y + s + 8, x + s + 14, y + s + 28, tank == null ? "" : $"{tank.Condition / tank.MaxCondition * 100:0}", LampRed, 3, "TANK %");
        }
        Say(d, pen, "diesel  ·  1 can = 6 min", 330, 66, 15, Ink2);

        Seam(d, 200);
        Engraved(d, font, "PLANT POWER FROM", 290, 210);
        (string name, string source, Color colour)[] sources =
        [
            ("TURBINE", "TURBINE", LampGreen), ("ACCUM.", "ACCUMULATOR", LampGreen), ("GENERATOR", "GENERATOR", LampAmber),
            ("SUB BATT.", "SUB BATTERIES", LampAmber), ("REACT. BATT.", "REACTOR BATTERY", LampRed),
        ];
        Hit(d, 40, 232, 540, 280, $"PLANT POWER FROM\nWhat runs the reactor's own pumps: {PowerSource}.");
        for (int k = 0; k < sources.Length; k++) { Pilot(d, font, 70 + k * 96, 250, sources[k].colour, PowerSource == sources[k].source, sources[k].name); }
        var batteries = SubBatteries().ToList();
        Readout(d, 50, 286, 140, 314, $"{p.Battery * 100:0}", LampRed, 3, "REACTOR BATTERY %\nThe pumps' last resort. Joins in once the generator has run.");
        Say(d, font, "REACT. BATT %", 146, 300, 9, Print, -1);
        Readout(d, 310, 286, 400, 314, batteries.Count == 0 ? "" : $"{batteries.Average(b => b.ChargePercentage):0}", LampRed, 3, $"SUB BATTERIES %\n{batteries.Count} on the grid. SKALA POWER lists them.");
        Say(d, font, "SUB BATT %", 406, 300, 9, Print, -1);
        if (PowerSource == "NONE" && Timing.TotalTime % 0.8 < 0.45) { Say(d, pen, "NO POWER!", 250, 300, 18, LampRed); }
        Rotary(d, font, 496, 296, 12, ["OPEN", "SHUT"], ShipPower ? 1 : 0,
            "SHIP POWER BREAKER\nShut: the pumps may run on the sub's batteries. Open: they need the turbine or the generator.",
            () => { Act(Do.ShipPower, !ShipPower); Click("ui_switch"); });
        Say(d, font, "SHIP PWR", 496, 318, 8, Print);

        Seam(d, 330);
        Engraved(d, font, "FIXED FIRE SUPPRESSION", 290, 340);
        Rotary(d, font, 62, 394, 20, ["OFF", "ARMED"], SuppressionArmed ? 1 : 0, "AUTO RELEASE\nArmed: releases by itself on a fire in this room.",
            () => { Act(Do.AutoRelease, !SuppressionArmed); Click("ui_switch"); });
        Say(d, font, "AUTO RELEASE", 62, 424, 8, Print);
        for (int k = 0; k < 2; k++)
        {
            var (x, y, s) = AgentSocket(k);
            Socket(d, AgentSlot + k, x, y, s);
        }
        var agents = Slots(AgentSlot, 2).ToList();
        Vfd(d, 110, 432, 250, 450, [(agents.Count == 0 ? "NO CYLINDERS" : string.Join("  ", agents.Select(a => $"{a.Name.Replace(" Cylinder", "").ToUpperInvariant()} {(a.Condition > 0 ? "OK" : "EMPTY")}")),
            agents.Any(a => a.Condition > 0) ? Ink.Teal : Ink.Amber)]);
        // RELEASE: the mushroom under a clear guard. Lift the guard, then press.
        ConsoleArt.Draw(d.Batch, d.R(276, 364, 336, 424), ConsoleArt.ScramBase);
        ConsoleArt.Draw(d.Batch, d.R(286, 374, 326, 414), ConsoleArt.ScramCap);
        Guard(d, "release", 276, 364, 336, 424, releaseCoverOpen);
        Hit(d, 276, 348, 336, 424, "RELEASE\nFloods this room with agent after a countdown. Lift the guard, then press.", () =>
        {
            if (!releaseCoverOpen) { releaseCoverOpen = true; Click("ui_guard"); return; }
            releaseCoverOpen = false;
            Act(Do.Release);
        }, AgentCylinder != null && SuppressionCountdown < 0);
        Engraved(d, font, "RELEASE", 306, 426, red: true);
        Key(d, font, 352, 368, 420, 394, "ABORT", "ABORT\nStops the countdown.", () => Act(Do.Abort), SuppressionCountdown >= 0);
        Readout(d, 352, 400, 420, 426, SuppressionCountdown >= 0 ? $"{SuppressionCountdown:0}" : "", LampRed, 2, "COUNTDOWN s");
        int fires = item.CurrentHull?.FireSources.Count ?? 0;
        Vfd(d, 432, 366, 518, 442,
        [
            ("ROOM", Ink.Teal * 0.7f), ($"{RoomRate * 1000:0} uSv/h", RoomRate > 1f ? Ink.Red : Ink.Teal),
            ($"FIRES {fires}", fires > 0 ? Ink.Red : Ink.Teal), ($"O2 {item.CurrentHull?.OxygenPercentage ?? 0:0} %", Ink.Teal),
        ]);
        if (agents.Any(a => a.Prefab.Identifier == "nuc_agent_co2" && a.Condition > 0)) { Taped(d, pen, 350, 430, 432, 458, 2, "CO2:", "clear the room!"); }

        Seam(d, 460);
        Engraved(d, font, "VENT FLAPS", 92, 468);
        Lens(d, font, 50, 492, 38, LampRed, !CircleWilliam, "OPEN", "VENT FLAPS (CIRCLE WILLIAM)\nOpen: the vents run.",
            () => { if (CircleWilliam) { Act(Do.CircleWilliam, false); } }, latched: !CircleWilliam);
        Lens(d, font, 96, 492, 38, LampGreen, CircleWilliam, "SHUT", "VENT FLAPS (CIRCLE WILLIAM)\nShut: every vent in the boat closes. Smoke and dust stay put.",
            () => { if (!CircleWilliam) { Act(Do.CircleWilliam, true); } }, latched: CircleWilliam);
        Pointed(d, "vents", 50, 492, 134, 530);
        Say(d, font, "CIRCLE WILLIAM", 92, 538, 8, Print);

        // SEA FLOOD on its stainless plate: lift the guard, then hold the key 3 s.
        Part(d, BoardArt.Steel, 166, 466, 376, 544);
        Engraved(d, font, "SEA FLOOD · CORE LOST", 271, 472, red: true, size: 9);
        Part(d, BoardArt.Drum, 182, 496, 242, 520);
        d.Box(188, 500, 236, 516, p.Flooded ? new Color(150, 24, 18) : new Color(40, 150, 90));
        Say(d, font, p.Flooded ? "FLOODED" : "DRY", 212, 508, 10, LampWhite);
        const string floodTip = "SEA FLOOD\nStops a meltdown and wrecks the reactor. Lift the guard, hold the key 3 s.";
        Part(d, BoardArt.KnobBase, 282, 494, 310, 522);
        Turned(d, BoardArt.KeySwitch, 296, 508, 26, MathHelper.ToRadians(p.Flooded ? 60 : Ease("floodkey", floodHold / 3f * 60, 20)));
        if (floodHold > 0) { d.Circle(296, 508, 17, LampRed * 0.9f, 4 * floodHold / 3f + 1); }
        Guard(d, "flood", 278, 492, 314, 526, floodCoverOpen || p.Flooded);
        Hit(d, 276, 476, 316, 528, floodTip, () => { if (!floodCoverOpen && !p.Flooded) { floodCoverOpen = true; Click("ui_guard"); } }, !p.Flooded);
        Say(d, font, "LIFT", 346, 502, 8, Print);
        Say(d, font, "HOLD 3 s", 346, 514, 8, Print);

        // Lamp test and the dimmer, on a dark plate in the corner.
        Part(d, BoardArt.Steel, 384, 466, 518, 544, new Color(120, 124, 126));
        Lens(d, font, 396, 474, 40, LampWhite, false, "TEST", "LAMP TEST\nHold: every lamp and display lights. A dark one is a dead bulb.", () => { });
        Say(d, font, "LAMP TEST", 416, 532, 8, new Color(220, 222, 218));
        Rotary(d, font, 482, 496, 12, ["BRT", "DIM"], dimmed ? 1 : 0, "DIMMER\nTurns the board's lamps down.", () => { dimmed = !dimmed; Click("ui_switch"); });
        Say(d, font, "DIMMER", 482, 532, 8, new Color(220, 222, 218));

        if (genPulls >= 0 || Timing.TotalTime - genStarted < 1.5) { GeneratorGauge(d, font); }
    }

    // ---- The generator's pull starter (design/49): the needle sweeps; a pull with it in the green counts. Three start it. ----
    const float GreenHalf = 0.09f;

    float GenNeedle => 1 - Math.Abs((float)((Timing.TotalTime - genSince) * 0.9 % 2) - 1);

    void PullGenerator()
    {
        if (GeneratorRunning) { Act(Do.Generator); Click("ui_lever"); genPulls = -1; return; }
        if (genPulls < 0) { genPulls = 0; genSince = Timing.TotalTime; }
        genLastPull = Timing.TotalTime;
        bool good = Math.Abs(GenNeedle - 0.5f) < GreenHalf;
        ShipAlarms.Play("gen_crank", good ? 0.9f : 0.4f);
        if (!good) { return; }
        if (++genPulls < 3) { return; }
        genPulls = -1;
        genStarted = Timing.TotalTime;
        Act(Do.Generator);
    }

    void GeneratorGauge(Ink d, ScalableFont font)
    {
        float x0 = 170, y0 = 158, x1 = 520, y1 = 196, ty = (y0 + y1) / 2, tx0 = x0 + 12, tx1 = x1 - 92;
        d.Box(x0 + 3, y0 + 5, x1 + 3, y1 + 5, Color.Black * 0.5f);
        d.Box(x0, y0, x1, y1, new Color(14, 16, 16), new Color(120, 126, 126), 1.5f);
        d.Box(tx0, ty - 6, tx1, ty + 6, new Color(40, 20, 18));
        float gc = (tx0 + tx1) / 2, gw = (tx1 - tx0) * GreenHalf;
        d.Box(gc - gw, ty - 6, gc + gw, ty + 6, new Color(40, 200, 90));
        bool running = genPulls < 0;
        float nx = tx0 + (tx1 - tx0) * (running ? 0.5f : GenNeedle);
        d.Line(nx, ty - 12, nx, ty + 9, new Color(245, 245, 240), 2);
        d.Line(nx - 5, ty - 13, nx + 5, ty - 13, new Color(245, 245, 240), 3);
        for (int k = 0; k < 3; k++)
        {
            float cx = x1 - 72 + k * 22;
            bool on = running || k < genPulls;
            d.Circle(cx, ty, 7, on ? new Color(60, 220, 100) : new Color(30, 36, 34), filled: true);
            d.Circle(cx, ty, 7, new Color(90, 96, 96), 1);
        }
        Say(d, font, running ? "RUNNING" : "PULL IN THE GREEN", (x0 + x1) / 2, y0 - 9, 10, running ? new Color(60, 230, 110) : new Color(240, 240, 232));
    }

    void UpdateBoard(float deltaTime, GUICustomComponent c)
    {
        boardTip = null;
        lampTest = false;
        if (genPulls >= 0 && (Timing.TotalTime - genLastPull > 15 || GeneratorRunning || !GeneratorTanks.Any())) { genPulls = -1; }  // gave up
        if (!PlayerInput.PrimaryMouseButtonHeld() && pressing != "") { Click(pressSound == "ui_latch" ? "ui_unlatch" : "ui_pop"); pressing = ""; pressed = default; }
        if (GUI.MouseOn != c) { floodHold = 0; return; }
        Vector2 mouse = PlayerInput.MousePosition;
        var hit = boardHits.LastOrDefault(h => h.box.Contains(mouse));
        string tip = hit.tip ?? "";
        // A click anywhere else lets a lifted cover fall shut.
        if (PlayerInput.PrimaryMouseButtonClicked())
        {
            bool open = floodCoverOpen || battleCoverOpen || releaseCoverOpen;
            if (!tip.StartsWith("SEA FLOOD")) { floodCoverOpen = false; }
            if (!tip.StartsWith("BATTLE SHORT")) { battleCoverOpen = false; }
            if (!tip.StartsWith("RELEASE")) { releaseCoverOpen = false; }
            if (open && !(floodCoverOpen || battleCoverOpen || releaseCoverOpen)) { Click("ui_guard_drop"); }
        }
        if (hit.tip == null) { floodHold = 0; return; }
        // No tip while you pull the starter: it would cover the handle, the needle and the diesel slots.
        boardTip = genPulls >= 0 && tip.StartsWith("EMERGENCY GENERATOR") ? null : (hit.tip, mouse);
        if (hit.click != null || tip.StartsWith("SEA FLOOD")) { GUI.MouseCursor = CursorState.Hand; }
        if (PlayerInput.PrimaryMouseButtonDown() && hit.push != "" && hit.ok && hit.click != null) { pressing = hit.tip; pressed = hit.box; pressSound = hit.push; Click(hit.push); }
        bool held = PlayerInput.PrimaryMouseButtonHeld();
        lampTest = held && pressing.StartsWith("LAMP TEST") && !blackout;
        // The sea flood key turns only while held, with the guard up.
        if (Plant is Plant p && tip.StartsWith("SEA FLOOD") && floodCoverOpen && !p.Flooded && held)
        {
            floodHold += deltaTime;
            if (floodHold >= 3)
            {
                Act(Do.Flood);
                Click("ui_valve");
                floodCoverOpen = false;
                floodHold = 0;
            }
            return;
        }
        floodHold = 0;
        if (!PlayerInput.PrimaryMouseButtonClicked() || hit.click == null) { return; }
        if (!hit.ok) { return; }
        hit.click();
    }
}
