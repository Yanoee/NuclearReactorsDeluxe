using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace NuclearReactorsDeluxe;

// The fitting mini-games (design/42), 15 s at most. Bolts: tighten across, each bolt then the one opposite. Bearing: turn the
// shaft until the marks line up (it clicks there), then seat it. Sealant: hold the pressure in band while it sets. Descaling:
// pump the compound and stop when the flow peaks; too long eats the pipe. Sensor head: turn the knob until the reading matches
// the test signal, then calibrate. The right trade with skill 50 gets a faint hint; nobody else does.
public partial class NucPart
{
    enum Kind { Bolts, Bearing, Sealant, Descale, Knob }
    const float W = 520, H = 360, Limit = 15f;

    static GUICustomComponent? frame;
    NucReactor? reactor;
    string code = "";
    bool hint, pumping, clicked, released;
    Kind kind;
    float time, value, goal, held;
    int bolts, misses;
    readonly List<int> done = [];

    partial void Progress(Character who, float done)
    {
        if (who != Character.Controlled || playing == this) { return; }
        if (done < 0f)
        {
            if (PlayerInput.PrimaryMouseButtonClicked()) { GUI.AddMessage("NO WORK ORDER FOR THIS PART HERE", GUIStyle.Orange); }
            return;
        }
        who.UpdateHUDProgressBar(this, item.WorldPosition, done, GUIStyle.Red, GUIStyle.Green);
    }

    partial void StartGame(NucReactor reactor, string code, bool hint)
    {
        (this.reactor, this.code, this.hint, playing) = (reactor, code, hint, this);
        kind = Part switch { "bearing" => Kind.Bearing, "sealant" => Kind.Sealant, "descaler" => Kind.Descale, "sensorhead" => Kind.Knob, _ => Kind.Bolts };
        bolts = Part == "servo" ? 6 : 8;
        time = held = 0f;
        misses = 0;
        pumping = clicked = released = false;
        done.Clear();
        value = kind == Kind.Sealant ? 0.3f : kind == Kind.Knob ? Rand.Range(0f, 100f) : 0f;
        goal = kind switch { Kind.Bearing => Rand.Range(0f, 360f), Kind.Descale => Rand.Range(4f, 8f), Kind.Knob => Rand.Range(15f, 85f), _ => 0f };
        frame ??= new GUICustomComponent(new RectTransform(Vector2.One, GUI.Canvas), (sb, _) => playing?.Draw(sb)) { CanBeFocused = true };
        ShipAlarms.Play("ui_tab", 0.6f);
    }

    static Rectangle Area
    {
        get
        {
            int w = (int)Math.Min(GameMain.GraphicsWidth * 0.42f, GameMain.GraphicsHeight * 0.6f * W / H);
            int h = (int)(w * H / W);
            return new Rectangle((GameMain.GraphicsWidth - w) / 2, (GameMain.GraphicsHeight - h) / 2, w, h);
        }
    }

    static Vector2 BoltAt(int k, int n) => new Vector2(260, 200) + new Vector2(MathF.Cos(k * MathHelper.TwoPi / n - MathHelper.PiOver2), MathF.Sin(k * MathHelper.TwoPi / n - MathHelper.PiOver2)) * 105;

    float Reading => value + 1.2f * MathF.Sin(time * 2.3f);

    float Turn(float deltaTime, float perNotch, float perSecond)
    {
        float t = PlayerInput.ScrollWheelSpeed / 120f * perNotch;
        if (PlayerInput.KeyDown(Keys.D) || PlayerInput.KeyDown(Keys.Right)) { t += perSecond * deltaTime; }
        if (PlayerInput.KeyDown(Keys.A) || PlayerInput.KeyDown(Keys.Left)) { t -= perSecond * deltaTime; }
        return t;
    }

    public override void UpdateHUDComponentSpecific(Character character, float deltaTime, Camera cam)
    {
        if (playing != this || character != Character.Controlled) { return; }
        if (reactor == null || !character.HeldItems.Contains(item) || Vector2.Distance(character.WorldPosition, reactor.Item.WorldPosition) > 450f)
        {
            playing = null;
            return;
        }
        frame?.AddToGUIUpdateList(order: 1);
        time += deltaTime;
        var ink = new Ink(null!, Area, W, H);
        bool click = PlayerInput.PrimaryMouseButtonClicked();
        switch (kind)
        {
            case Kind.Bolts when click:
                for (int k = 0; k < bolts; k++)
                {
                    if (done.Contains(k) || Vector2.Distance(ink.Mouse, BoltAt(k, bolts)) > 24) { continue; }
                    if (done.Count % 2 == 1 && k != (done[^1] + bolts / 2) % bolts)
                    {
                        if (++misses >= 2) { Finish(false, "WARPED THE FLANGE: TIGHTEN ACROSS"); }
                        break;
                    }
                    done.Add(k);
                    if (done.Count == bolts) { Finish(true, "ALL BOLTS TORQUED"); }
                    break;
                }
                break;
            case Kind.Bearing:
                value = (value + Turn(deltaTime, 4f, 70f) + 360f) % 360f;
                bool lined = MathF.Abs(MathHelper.WrapAngle(MathHelper.ToRadians(value - goal))) < MathHelper.ToRadians(6f);
                if (lined && !clicked) { ShipAlarms.Play("ui_switch", 0.7f); }
                clicked = lined;
                if (click && ink.Over(380, 290, 500, 340)) { Finish(lined, lined ? "BEARING SEATED" : "SEATED OFF THE MARK: RACE CRACKED"); }
                break;
            case Kind.Sealant:
                bool push = PlayerInput.PrimaryMouseButtonHeld();
                value = Math.Clamp(value + ((push ? 0.32f : -0.26f) + 0.12f * MathF.Sin(time * 3.1f)) * deltaTime, 0f, 1f);
                if (value is > 0.45f and < 0.65f) { held += deltaTime; }
                if (held >= 6f) { Finish(true, "SEALANT SET"); }
                else if (value >= 1f) { Finish(false, "TOO MUCH PRESSURE: SEALANT BLOWN OUT"); }
                break;
            case Kind.Descale:
                if (!released)
                {
                    if (!PlayerInput.PrimaryMouseButtonHeld()) { released = true; }
                }
                else if (PlayerInput.PrimaryMouseButtonHeld()) { pumping = true; held += deltaTime; }
                else if (pumping) { Finish(MathF.Abs(held - goal) < 1.2f, MathF.Abs(held - goal) < 1.2f ? "TUBES CLEAN" : held < goal ? "STOPPED EARLY: SCALE STILL IN" : "PUMPED TOO LONG: ATE THE PIPE"); }
                if (playing == this && held > goal + 2.5f) { Finish(false, "PUMPED TOO LONG: ATE THE PIPE"); }
                break;
            case Kind.Knob:
                value = Math.Clamp(value + Turn(deltaTime, 1.5f, 25f), 0f, 100f);
                if (click && ink.Over(380, 290, 500, 340)) { bool ok = MathF.Abs(Reading - goal) < 2f; Finish(ok, ok ? "SENSOR CALIBRATED" : "CALIBRATED WRONG: HEAD RUINED"); }
                break;
        }
        if (playing == this && time > Limit) { Finish(false, "TOO SLOW: PART RUINED"); }
    }

    public static void ResetGame() => playing = null;

    protected override void RemoveComponentSpecific()
    {
        base.RemoveComponentSpecific();
        if (playing == this) { playing = null; }
    }

    void Finish(bool ok, string text)
    {
        playing = null;
        if (reactor == null) { return; }
        int index = Array.FindIndex(NucReactor.FaultInfo, f => f.Code == code);
        Net.Act(reactor.Item, (byte)NucReactor.Do.FitPart, index * 2 + (ok ? 1 : 0));
        if (ok) { ShipAlarms.Play("ui_ack", 0.7f); }
        GUI.AddMessage(text, ok ? GUIStyle.Green : GUIStyle.Red);
    }

    void Draw(SpriteBatch sb)
    {
        var ink = new Ink(sb, Area, W, H);
        ink.Box(0, 0, W, H, new Color(38, 42, 40), new Color(14, 16, 14), 3);
        ink.Write($"{code}  FIT {NucReactor.PartNames[Part]}", 16, 20, Ink.Text, GUIStyle.SubHeadingFont);
        ink.Box(16, 42, W - 16, 50, Color.Black);
        ink.Box(16, 42, 16 + (W - 32) * Math.Clamp(1f - time / Limit, 0f, 1f), 50, time > Limit - 4f ? Ink.Red : Ink.Amber);
        Color steel = new(120, 124, 118), dark = new(60, 62, 58);
        switch (kind)
        {
            case Kind.Bolts:
                ink.Circle(260, 200, 135, steel, 6);
                ink.Circle(260, 200, 70, dark, 4);
                ink.Write("TIGHTEN ACROSS", 16, 340, Ink.Dim);
                for (int k = 0; k < bolts; k++)
                {
                    Vector2 b = BoltAt(k, bolts);
                    bool next = hint && done.Count % 2 == 1 && k == (done[^1] + bolts / 2) % bolts;
                    ink.Circle(b.X, b.Y, 16, done.Contains(k) ? Ink.Green : next ? Color.Lerp(steel, Ink.Green, 0.35f) : steel, 0, filled: true);
                    ink.Circle(b.X, b.Y, 16, Color.Black, 2);
                    if (done.Contains(k)) { ink.Write($"{done.IndexOf(k) + 1}", b.X, b.Y, Color.Black, align: 0); }
                }
                break;
            case Kind.Bearing:
                ink.Circle(260, 200, 120, dark, 18);
                if (hint) { Mark(ink, goal, 120, Color.Lerp(dark, Ink.Green, 0.4f)); }
                ink.Circle(260, 200, 80, steel, 0, filled: true);
                Mark(ink, value, 80, Ink.Red);
                ink.Write("TURN: WHEEL OR A/D. LISTEN FOR THE CLICK", 16, 340, Ink.Dim);
                Button(ink, "SEAT");
                break;
            case Kind.Sealant:
                Gauge(ink, value, 0.45f, 0.65f, "BAR", 10f);
                ink.Write($"HOLD 4.5-6.5 BAR: HOLD THE MOUSE TO PUMP   SET {Math.Min(held, 6f) / 6f * 100f:0} %", 16, 340, Ink.Dim);
                break;
            case Kind.Descale:
                float flow = held < goal ? held / goal : Math.Max(0f, 1f - (held - goal) * 0.5f);
                Gauge(ink, flow * (0.95f + 0.05f * MathF.Sin(time * 9f)), hint ? 0.85f : -1f, 1f, "FLOW", 100f);
                ink.Write("HOLD THE MOUSE TO PUMP. LET GO AT THE PEAK", 16, 340, Ink.Dim);
                break;
            case Kind.Knob:
                ink.Box(60, 90, 300, 160, Color.Black, dark, 3);
                ink.Write($"TEST {goal:0.0}", 76, 102, Ink.Amber, GUIStyle.SubHeadingFont);
                ink.Write($"READ {Reading:0.0}", 76, 130, Ink.Green, GUIStyle.SubHeadingFont);
                if (hint) { ink.Circle(330, 125, 10, MathF.Abs(Reading - goal) < 2f ? Ink.Green : dark, 0, filled: true); }
                ink.Circle(260, 240, 50, steel, 0, filled: true);
                Mark(ink, value * 3f, 50, Color.Black, 260, 240);
                ink.Write("TURN: WHEEL OR A/D", 16, 340, Ink.Dim);
                Button(ink, "CAL");
                break;
        }
    }

    static void Mark(Ink ink, float degrees, float radius, Color color, float cx = 260, float cy = 200)
    {
        float a = MathHelper.ToRadians(degrees - 90f);
        ink.Line(cx + MathF.Cos(a) * radius * 0.6f, cy + MathF.Sin(a) * radius * 0.6f, cx + MathF.Cos(a) * radius, cy + MathF.Sin(a) * radius, color, 6);
    }

    static void Button(Ink ink, string text)
    {
        bool over = ink.Over(380, 290, 500, 340);
        ink.Box(380, 290, 500, 340, over ? new Color(90, 40, 34) : new Color(70, 30, 26), Color.Black, 3);
        ink.Write(text, 440, 315, Ink.Text, GUIStyle.SubHeadingFont, align: 0);
    }

    // A half-dial from 0 to full; lo..hi is a faint green band (none if lo < 0).
    static void Gauge(Ink ink, float f, float lo, float hi, string unit, float full)
    {
        ink.Box(110, 80, 410, 280, new Color(226, 220, 196), Color.Black, 3);
        Vector2 c = new(260, 260);
        Vector2 On(float v, float r) => c + new Vector2(-MathF.Cos(MathHelper.Pi * v), -MathF.Sin(MathHelper.Pi * v)) * r;
        if (lo >= 0f)
        {
            for (float v = lo; v < hi; v += 0.01f) { Vector2 a = On(v, 150), b = On(v, 132); ink.Line(a.X, a.Y, b.X, b.Y, new Color(80, 170, 80) * 0.6f, 4); }
        }
        for (int i = 0; i <= 10; i++) { Vector2 a = On(i / 10f, 150), b = On(i / 10f, i % 5 == 0 ? 130 : 140); ink.Line(a.X, a.Y, b.X, b.Y, Color.Black, 2); }
        ink.Write($"0 {unit}", 115, 240, Color.Black);
        ink.Write($"{full:0}", 380, 240, Color.Black);
        Vector2 tip = On(Math.Clamp(f, 0f, 1f), 140);
        ink.Line(c.X, c.Y, tip.X, tip.Y, Ink.Red, 3);
    }
}
