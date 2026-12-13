using System.IO;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ReactorSim;

namespace NuclearReactorsDeluxe;

// The plant picture on the REACTOR page (design/25, 28, 41): the painted cutaway from Art/plant_cutaway.py with the moving parts drawn over it.
// plant.txt says where everything is: the sprites on plant_parts.png, the canister and rod places, the water shapes, the
// pipe paths the flow runs along, and each part's outline, which is also where it can be clicked. There is a 1x and a 2x
// set of pictures; the one nearest the panel's real size is used, so nothing shimmers when it is scaled down.
public partial class NucReactor
{
    const float W = 1000, H = 400;
    string? hoverTip;
    double rotorTurn;

    static class PlantArt
    {
        static readonly string Dir = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(PlantArt).Assembly.Location)!, "..", "..", "Content", "UI"));
        static Texture2D? picture, picture1, parts, parts1;
        public static Texture2D? Picture(bool big) => big ? picture ??= Load("plant.png") : picture1 ??= Load("plant_1x.png");
        public static Texture2D? Parts(bool big) => big ? parts ??= Load("plant_parts.png") : parts1 ??= Load("plant_parts_1x.png");
        public static readonly Dictionary<string, (Rectangle src, Vector2 at)> Piece = new();
        public static readonly Dictionary<string, Vector4> Spot = new(), Water = new();
        public static readonly List<float> Canisters = new(), Rods = new();
        public static readonly List<(string kind, Vector2[] path)> Flows = new();
        public static float RodIn, RodOut, RodTop;
        public static int RotorFrames = 1;

        static Texture2D? Load(string file) => File.Exists(Path.Combine(Dir, file)) ? Barotrauma.Sprite.LoadTexture(Path.Combine(Dir, file), compress: false) : null;

        static PlantArt()
        {
            string file = Path.Combine(Dir, "plant.txt");
            if (!File.Exists(file)) { return; }
            foreach (string line in File.ReadAllLines(file))
            {
                string[] w = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (w.Length == 0 || w[0] == "#") { continue; }
                float F(int i) => float.Parse(w[i], System.Globalization.CultureInfo.InvariantCulture);
                switch (w[0])
                {
                    case "part": Piece[w[1]] = (new Rectangle((int)F(2), (int)F(3), (int)F(4), (int)F(5)), new Vector2(F(6), F(7))); break;
                    case "spot": Spot[w[1]] = new Vector4(F(2), F(3), F(4), F(5)); break;
                    case "water": Water[w[1]] = new Vector4(F(2), F(3), F(4), F(5)); break;
                    case "canister": Canisters.Add(F(2)); break;
                    case "rodx": Rods.Add(F(2)); break;
                    case "rody": RodIn = F(1); RodOut = F(2); RodTop = F(3); break;
                    case "rotor": RotorFrames = (int)F(1); break;
                    case "flow": Flows.Add((w[1], Enumerable.Range(0, (w.Length - 2) / 2).Select(i => new Vector2(F(2 + i * 2), F(3 + i * 2))).ToArray())); break;
                }
            }
        }
    }

    // Over 1.3 screen px per canvas unit the 2x set, else the 1x set (sheet px per unit).
    static float SheetScale(Ink ink) => ink.Scale > 1.3f ? 2 : 1;

    // A sprite from the parts sheet at its own size, moved by (dx, dy), cut off above clipTop and below clipBottom. Drawn
    // at its exact (fractional) place, so it sits still on the picture and slides smoothly.
    static void DrawPart(Ink ink, string name, float dx, float dy, Color tint, float clipTop = float.MinValue, float clipBottom = float.MaxValue)
    {
        float k = SheetScale(ink);
        if (PlantArt.Parts(k > 1) is not Texture2D tex || !PlantArt.Piece.TryGetValue(name, out var s)) { return; }
        float x = s.at.X + dx, y = s.at.Y + dy, h = s.src.Height / 2f;
        float top = Math.Max(y, clipTop), bottom = Math.Min(y + h, clipBottom);
        if (bottom - top < 0.5f / k) { return; }
        var src = new Rectangle((int)(s.src.X * k / 2), (int)(s.src.Y * k / 2 + (top - y) * k), (int)(s.src.Width * k / 2), (int)Math.Round((bottom - top) * k));
        ink.Batch.Draw(tex, ink.P(x, top), src, tint, 0, Vector2.Zero, ink.Scale / k, SpriteEffects.None, 0);
    }

    // Soft dots running along a pipe's path at speed (canvas units a second), size across.
    static void Dots(Ink ink, Vector2[] path, float speed, Color color, float size)
    {
        if (Math.Abs(speed) <= 0.5f || !PlantArt.Piece.TryGetValue("dot", out var s)) { return; }  // negative: runs backwards
        float k = SheetScale(ink), gap = size * 2.6f;
        if (PlantArt.Parts(k > 1) is not Texture2D tex) { return; }
        var src = new Rectangle((int)(s.src.X * k / 2), (int)(s.src.Y * k / 2), (int)(s.src.Width * k / 2), (int)(s.src.Height * k / 2));
        float offset = (float)((Timing.TotalTime * speed % gap + gap) % gap);
        for (int i = 1; i < path.Length; i++)
        {
            Vector2 a = path[i - 1], b = path[i];
            float length = Vector2.Distance(a, b);
            for (float d = offset; d < length; d += gap)
            {
                Vector2 at = a + (b - a) * (d / length);
                ink.Batch.Draw(tex, ink.P(at.X - size / 2, at.Y - size / 2), src, color, 0, Vector2.Zero, ink.Scale * size / src.Width, SpriteEffects.None, 0);
            }
            offset = ((offset - length) % gap + gap) % gap;
        }
    }

    static bool Over(Ink ink, string spot) => PlantArt.Spot.TryGetValue(spot, out var r) && ink.Over(r.X, r.Y, r.Z, r.W);

    // Fill a tank's inside (its shape from the parts sheet) from the bottom up to the given level (0..1), with a lit surface.
    static void Water(Ink ink, string name, double level, Color color)
    {
        if (!PlantArt.Water.TryGetValue(name, out var r)) { return; }
        float top = r.W - (r.W - r.Y) * MathHelper.Clamp((float)level, 0, 1);
        DrawPart(ink, "water_" + name, 0, 0, color, top);
        DrawPart(ink, "water_" + name, 0, 0, Color.White * 0.3f, top, top + 1.5f);
    }

    void DrawPlant(SpriteBatch sb, GUICustomComponent c)
    {
        if (Plant is not Plant p) { return; }
        var ink = new Ink(sb, c.Rect, W, H).Scaled(0.85f, 1.3f);
        if (PlantArt.Picture(SheetScale(ink) > 1) is Texture2D picture)
        {
            sb.Draw(picture, c.Rect, new Color(150, 150, 150));  // stretched behind, so the frame has no empty bands
            sb.Draw(picture, ink.P(0, 0), null, blackout ? new Color(34, 34, 34) : Color.White, 0, Vector2.Zero, ink.Scale * W / picture.Width, SpriteEffects.None, 0);
        }
        if (blackout) { return; }  // the mimic's lights are out

        // Water: vessel, pressurizer (its level follows T-avg, as a real level program does), steam generator, hotwell.
        bool melted = p.Melted;
        Water(ink, "vessel", melted ? 0.25 : 0.3 + 0.7 * p.CoreWater, p.Flooded ? new Color(40, 110, 90) * 0.45f : new Color(70, 150, 220) * 0.2f);
        Water(ink, "pzr", 0.35 + 0.3 * MathHelper.Clamp((float)(p.TAvg - 100) / 210, 0, 1), new Color(70, 150, 220) * 0.35f);
        if (p.AutoPressure && p.HeaterDemand > 0.01) { DrawPart(ink, "heaters_hot", 0, 0, Color.White * (0.35f + 0.65f * (float)p.HeaterDemand)); }
        Water(ink, "sg", p.SteamGeneratorLevel / 100, new Color(70, 150, 220) * 0.25f);
        if (p.SteamPressure > 1 && PlantArt.Water.TryGetValue("sg", out var sg))
        {
            // Steam over the water, and bubbles rising through it while it boils.
            float level = sg.W - (sg.W - sg.Y) * MathHelper.Clamp((float)p.SteamGeneratorLevel / 100, 0, 1);
            DrawPart(ink, "water_sg", 0, 0, Color.White * MathHelper.Clamp((float)p.SteamPressure / 60, 0, 0.12f), clipBottom: level);
            float boil = MathHelper.Clamp((float)p.Power * 1.5f, 0, 1);
            for (int k = 0; k < 12 && boil > 0.05f; k++)
            {
                float t = (float)((Timing.TotalTime * (0.3 + 0.07 * (k % 4)) + k * 0.37) % 1);
                float bx = (sg.X + sg.Z) / 2 + (k * 23 % 56 - 28) + MathF.Sin((float)Timing.TotalTime * 3 + k) * 1.5f;
                ink.Circle(bx, MathHelper.Lerp(sg.W - 4, level + 2, t), 0.8f + 1.2f * t, Color.White * (0.35f * boil), filled: true);
            }
        }
        Water(ink, "hotwell", p.TurbineTripped ? 0.3 : 0.8, new Color(70, 150, 220) * 0.3f);

        // Canisters (lit by the power, or by the heat left in them), then the rods in front.
        float lit = Wrecked ? 0 : MathHelper.Clamp((float)(p.Power + p.DecayHeat.Sum() * 3), 0, 1);
        for (int i = 0; i < FuelSlots && i < PlantArt.Canisters.Count; i++)
        {
            if (item.OwnInventory?.GetItemAt(i) is not Item rod || !Rods().Contains(rod)) { continue; }
            DrawPart(ink, "fuel", PlantArt.Canisters[i], 0, Color.White);
            if (lit > 0.01f) { DrawPart(ink, "glow", PlantArt.Canisters[i], 0, Color.Lerp(FuelColour(rod), Color.White, 0.6f) * lit); }
        }
        if (lit > 0.05f && p.Canisters > 0) { ink.Art(ConsoleArt.Glow, 92, 150, 208, 300, new Color(60, 140, 255) * (0.3f * lit)); }  // Cherenkov blue in the water
        for (int i = 0; i < PlantArt.Rods.Count; i++)
        {
            float outFraction = (float)(i == 1 ? p.ShutdownBank : p.ControlBank);
            DrawPart(ink, i == 1 ? "rod_central" : "rod", PlantArt.Rods[i], -(PlantArt.RodIn - PlantArt.RodOut) * outFraction, Color.White, PlantArt.RodTop);
        }
        if (melted)
        {
            float pulse = 0.75f + 0.25f * MathF.Sin((float)Timing.TotalTime * 3);
            ink.Art(ConsoleArt.Glow, 60, 120, 240, 330, new Color(255, 90, 30) * (0.8f * pulse));
            for (int k = 0; k < 5; k++)
            {
                float t = (float)((Timing.TotalTime * 0.15 + k * 0.2) % 1);
                ink.Circle(130 + 18 * MathF.Sin(k * 2.1f + t * 4), 90 - t * 80, 10 + t * 22, new Color(60, 60, 60) * (0.5f * (1 - t)), filled: true);
            }
        }
        else if (Wrecked)
        {
            ink.Box(96, 85, 204, 331, Color.Black * 0.35f);
        }

        // The turbine rotor: one blade pitch in frames, blended, at a speed that follows the shaft and coasts down when tripped.
        int frames = Math.Max(1, PlantArt.RotorFrames), f0 = (int)rotorTurn % frames;
        DrawPart(ink, $"rotor{f0}", 0, 0, Color.White);
        DrawPart(ink, $"rotor{(f0 + 1) % frames}", 0, 0, Color.White * (float)(rotorTurn % 1));

        // Flow: soft dots along each pipe's path, coloured by what is in it; the steam plant's side a little dimmer.
        // Whatever steam leaves the generator, through the turbine or the dump, ends up in the condenser and is pumped back.
        float flow = (float)p.Flow * 60, steam = (float)p.Throttle * 70, dump = (float)p.SteamDump * 70, made = steam + dump;
        float sea = p.HasPower ? 12 + Math.Min(made, 70) * 0.55f : 0;
        double pumped = Math.Max(0.01, p.PumpFlow.Sum());
        foreach (var (kind, path) in PlantArt.Flows)
        {
            var (speed, color, size) = kind switch
            {
                "hot" or "core" => (flow, Ink.Hot, 7f),
                "tubes" => (flow, Color.Lerp(Ink.Hot, Ink.Cold, 0.5f), 5f),
                "cross" or "downcomer" => (flow, Ink.Cold, 6f),
                "coldA" => (flow * (float)(p.PumpFlow[0] / pumped) * 2, Ink.Cold, 6f),
                "coldB" => (flow * (float)(p.PumpFlow[1] / pumped) * 2, Ink.Cold * 0.8f, 6f),
                "surge" => ((float)Math.Clamp(-p.Surge * 4000, -40, 40), Ink.Cold, 4f),  // in from the hot leg as it swells, back out as it shrinks
                "spray" => ((float)p.Spray * 150, Ink.Cold, 3.5f),
                "steam" => (made, Ink.Steam * 0.85f, 7f),
                "turbine" => (steam, Ink.Steam * 0.7f, 6f),
                "dump" => (dump, Ink.Steam * 0.85f, 4.5f),
                "cond" or "feed" => (made * 0.8f, Ink.Cold * 0.8f, 4.5f),
                "seain" or "seaout" => (sea, Ink.Sea * 0.85f, 5f),
                _ => (0f, Color.White, 0f),
            };
            Dots(ink, path, speed, color, size);
        }

        // Values, each on a small bolted tag plate in a clear spot beside its part.
        void Plate(float x0, float y0, float x1, float y1)
        {
            ink.Box(x0, y0, x1, y1, new Color(10, 14, 14) * 0.8f, new Color(76, 84, 80) * 0.8f, 1);
            foreach (var (bx, by) in new[] { (x0 + 2.5f, y0 + 2.5f), (x1 - 2.5f, y0 + 2.5f), (x0 + 2.5f, y1 - 2.5f), (x1 - 2.5f, y1 - 2.5f) })
            {
                ink.Box(bx - 0.8f, by - 0.8f, bx + 0.8f, by + 0.8f, new Color(120, 126, 120));
            }
        }
        string turbineText = p.TurbineTripped ? (Alarms.TurbineTrip(p) ? $"TRIP: {p.TurbineTripCause.ToUpperInvariant()}" : p.Omega > 0.05 ? $"COASTING {p.Omega * 3600:0} rpm" : "TURBINE OFF") :
            p.OnAccumulator ? $"ON ACCUMULATOR  {Math.Max(0, p.AccumulatorSeconds):0} s" : p.TurbineRunback ? $"RUNBACK  VALVE {p.Throttle * 100:0} %" : $"TURBINE {p.Omega * 3600:0} rpm  VALVE {p.Throttle * 100:0} %";
        string pumpsText = $"PUMPS ON: {PowerSource}";
        float tw = Math.Min(200, ink.Measure(turbineText)) / 2 + 7, pw = Math.Min(300, ink.Measure(pumpsText));
        Plate(4, 20, 76, 78);
        Plate(4, 186, 76, 244);
        Plate(287, 28, 328, 93);
        Plate(489, 5, 560, 39);
        Plate(680 - tw, 6, 680 + tw, 26);
        Plate(346, 225, 414, 243);
        Plate(455, 141, 513, 159);
        Plate(880, 70, 996, 128);
        Plate(250, 196, 307, 254);
        Plate(700, 322, 780, 360);
        Plate(385, 383, 395 + pw, 399);
        Color hot = p.THot > 330 ? Ink.Red : p.THot > 315 ? Ink.Amber : Color.White;
        ink.Write("RODS OUT", 8, 30, Ink.Dim, maxWidth: 66);
        ink.Write($"{p.ControlBank * 100:0} %", 8, 48, Color.White, GUIStyle.SubHeadingFont, maxWidth: 66);
        ink.Write(p.ShutdownBank > 0.9 ? "CTR ROD OUT" : "CTR ROD IN", 8, 68, p.ShutdownBank > 0.9 ? Ink.Dim : Ink.Amber, maxWidth: 66);
        ink.Write("CORE", 8, 196, Ink.Dim, maxWidth: 66);
        ink.Write(SensorBlank ? "---- °C" : $"{p.THot + SensorDrift:0} °C", 8, 214, hot, GUIStyle.SubHeadingFont, maxWidth: 66);
        ink.Write(p.Canisters == 0 ? "0 % pwr" : PanelPower(p) < 0.1 ? $"{PanelPower(p) * 100:0.###} % pwr" : $"{PanelPower(p) * 100:0} % pwr", 8, 234, Ink.Text, maxWidth: 66);
        ink.Write("PZR", 291, 38, Ink.Dim, maxWidth: 34);
        ink.Write($"{p.PrimaryPressure:0.0}", 291, 54, p.PrimaryPressure < 13 ? Ink.Amber : Ink.Text, maxWidth: 34);
        ink.Write("MPa", 291, 68, Ink.Dim, maxWidth: 34);
        ink.Write(!p.AutoPressure ? "HTR OFF" : p.HeaterDemand > 0.01 ? "HEATING" : "HTR IDLE", 291, 84, p.HeaterDemand > 0.01 && p.AutoPressure ? Ink.Hot : Ink.Dim, maxWidth: 34);
        ink.Write("STEAM", 494, 14, Ink.Dim, maxWidth: 62);
        ink.Write($"{p.SteamPressure:0.0} MPa", 494, 30, Ink.Text, maxWidth: 62);
        ink.Write($"LEVEL {p.SteamGeneratorLevel:0} %", 380, 234, p.SteamGeneratorLevel < 20 ? Ink.Amber : Ink.Text, align: 0, maxWidth: 64);
        ink.Write(turbineText, 680, 16, Alarms.TurbineTrip(p) ? Ink.Red : p.TurbineTripped || p.TurbineRunback || p.OnAccumulator ? Ink.Amber : Color.White, align: 0, maxWidth: 200);
        ink.Write(p.SteamDump > 0.05 ? $"DUMP {p.SteamDump * 100:0} %" : "DUMP SHUT", 484, 150, Ink.Dim, align: 0, maxWidth: 56);
        ink.Write($"GEN {p.ElectricOutput * Scale:0} kW", 884, 80, Ink.Amber, maxWidth: 110);
        ink.Write("SUB GRID", 884, 100, Ink.Dim, maxWidth: 110);
        ink.Write($"LOAD {Load:0} kW", 884, 118, Ink.Text, maxWidth: 110);
        ink.Write($"FLOW {p.FlowValve * 100:0} %", 254, 206, Ink.Text, maxWidth: 52);
        string PumpWord(int i) => p.Pumps[i].ToString().ToUpperInvariant() + (i == 1 && p.WornPumpBearing ? " WORN" : "");
        ink.Write($"A {PumpWord(0)}", 254, 226, p.Pumps[0] == PumpSpeed.Off ? Ink.Amber : Ink.Text, maxWidth: 52);
        ink.Write($"B {PumpWord(1)}", 254, 244, p.Pumps[1] == PumpSpeed.Off || p.WornPumpBearing ? Ink.Amber : Ink.Text, maxWidth: 52);
        ink.Write("EMERG GEN", 704, 332, Ink.Dim, maxWidth: 74);
        ink.Write(GeneratorRunning ? "RUNNING" : GeneratorTanks.Any() ? "STOPPED" : "NO FUEL", 704, 350, GeneratorRunning ? Ink.Green : Ink.Amber, maxWidth: 74);
        ink.Write(pumpsText, 390, 391, PowerSource is "REACTOR BATTERY" or "NONE" ? Ink.Red : Ink.Dim, maxWidth: 300);

        // The part under the mouse gets teal corners, and its tip.
        if (GUI.MouseOn == c && hoverSpot != null && PlantArt.Spot.TryGetValue(hoverSpot, out var h))
        {
            foreach (var (x, y, sx, sy) in new[] { (h.X, h.Y, 1, 1), (h.Z, h.Y, -1, 1), (h.X, h.W, 1, -1), (h.Z, h.W, -1, -1) })
            {
                ink.Line(x, y, x + 12 * sx, y, Ink.Teal, 2);
                ink.Line(x, y, x, y + 12 * sy, Ink.Teal, 2);
            }
        }
        if (hoverTip != null && GUI.MouseOn == c)
        {
            string[] lines = hoverTip.Split('\n');
            float lineH = GUIStyle.SmallFont.LineHeight * ink.TextScale / ink.Scale + 2;
            float w = lines.Max(l => ink.Measure(l)) + 24, tipH = lineH * lines.Length + 16;
            Vector2 m = ink.Mouse + new Vector2(18, 14);
            m.X = Math.Min(m.X, W - w);
            m.Y = Math.Min(m.Y, H - tipH);
            ink.Box(m.X, m.Y, m.X + w, m.Y + tipH, new Color(8, 12, 13, 245), Ink.Teal, 2);
            for (int i = 0; i < lines.Length; i++) { ink.Write(lines[i], m.X + 12, m.Y + 8 + lineH * (i + 0.5f), i == 0 ? Ink.Teal : Ink.Text); }
        }
    }

    string? hoverSpot;

    // ---- Gauges either side of the picture (design/41): three round dials a side, the normal band in green ----
    void DrawGauges(SpriteBatch sb, GUICustomComponent c, bool right)
    {
        if (Plant is not Plant p) { return; }
        var ink = new Ink(sb, c.Rect, 180, 420).Scaled(0.75f, 1.2f);
        double rated = 5000 * Scale;
        var dials = right
            ? new (string name, string unit, double value, double lo, double hi, double bandLo, double bandHi, double mark)[]
            {
                ("STEAM", "MPa", p.SteamPressure, 0, 10, 5.5, 8.5, double.NaN),
                ("SG LEVEL", "%", p.SteamGeneratorLevel, 0, 100, 35, 65, double.NaN),
                ("OUTPUT", "kW", p.GridOutput * Scale, 0, rated * 1.2, 0, 0, Load),
            }
            : new (string, string, double, double, double, double, double, double)[]
            {
                ("PRIMARY", "MPa", p.PrimaryPressure, 0, 20, 15, 16, double.NaN),
                ("T-AVG", "°C", SensorBlank ? double.NaN : p.TAvg + SensorDrift, 100, 350, 295, 305, double.NaN),
                ("CORE FLOW", "%", p.Flow * 100, 0, 120, 90, 110, double.NaN),
            };
        for (int k = 0; k < dials.Length; k++) { Gauge(ink, 90, 56 + k * 138, 54, dials[k], blackout); }
    }

    internal static void Gauge(Ink ink, float cx, float cy, float r, (string name, string unit, double value, double lo, double hi, double bandLo, double bandHi, double mark) d, bool off = false)
    {
        ink.Art(ConsoleArt.Gauge, cx - r, cy - r, cx + r, cy + r);
        // 270 degrees of sweep, from the bottom left round to the bottom right.
        Vector2 At(double v, float radius)
        {
            float a = MathHelper.ToRadians(135 + 270 * (float)Math.Clamp((v - d.lo) / (d.hi - d.lo), -0.02, 1.02));
            return new Vector2(cx + MathF.Cos(a) * radius, cy + MathF.Sin(a) * radius);
        }
        Color print = new(38, 34, 30);
        if (d.bandHi > d.bandLo)
        {
            for (int k = 0; k < 10; k++)
            {
                double v0 = d.bandLo + (d.bandHi - d.bandLo) * k / 10, v1 = d.bandLo + (d.bandHi - d.bandLo) * (k + 1) / 10;
                Vector2 a = At(v0, r * 0.66f), b = At(v1, r * 0.66f);
                ink.Line(a.X, a.Y, b.X, b.Y, new Color(46, 150, 70), 5);
            }
        }
        for (int t = 0; t <= 10; t++)
        {
            double v = d.lo + (d.hi - d.lo) * t / 10;
            Vector2 a = At(v, r * (t % 5 == 0 ? 0.58f : 0.64f)), b = At(v, r * 0.74f);
            ink.Line(a.X, a.Y, b.X, b.Y, print, t % 5 == 0 ? 2 : 1);
        }
        // The ends of the scale at the bottom, the unit at the top; the name goes on the window underneath.
        float scale = ink.TextScale;
        ink.TextScale *= 0.85f;
        foreach (double v in new[] { d.lo, d.hi })
        {
            Vector2 at = At(v, r * 0.5f);
            ink.Write(v >= 1000 ? $"{v / 1000:0.#}k" : $"{v:0}", at.X, at.Y - 2, print, align: 0, maxWidth: r * 0.5f);
        }
        ink.Write(d.unit, cx, cy - r * 0.34f, print * 0.8f, align: 0, maxWidth: r * 0.8f);
        ink.TextScale = scale;
        bool blank = double.IsNaN(d.value);
        if (off || blank) { d.value = d.lo; d.mark = double.NaN; }  // no power or dead sensor: the needle rests on its stop
        if (!double.IsNaN(d.mark))
        {
            // A red pointer on the rim: where the load is.
            Vector2 m0 = At(d.mark, r * 0.62f), m1 = At(d.mark, r * 0.76f);
            ink.Line(m0.X, m0.Y, m1.X, m1.Y, new Color(200, 40, 30), 3);
        }
        Vector2 tip = At(d.value, r * 0.7f), tail = At(d.value, -r * 0.14f);
        ink.Line(tail.X + 1.5f, tail.Y + 2, tip.X + 1.5f, tip.Y + 2, Color.Black * 0.35f, 3);
        ink.Line(tail.X, tail.Y, tip.X, tip.Y, new Color(22, 20, 18), 2.5f);
        ink.Circle(cx, cy, r * 0.09f, new Color(30, 30, 28), filled: true);
        ink.Circle(cx - r * 0.02f, cy - r * 0.02f, r * 0.035f, new Color(140, 140, 130), filled: true);
        ink.Art(ConsoleArt.GaugeGlass, cx - r, cy - r, cx + r, cy + r);
        // The name and the reading under the dial, on a small dark window.
        ink.Art(ConsoleArt.Bezel, cx - 86, cy + r + 3, cx + 86, cy + r + 27);
        string shown = blank ? "----" : d.value >= 1000 ? $"{d.value:0}" : d.hi <= 20 ? $"{d.value:0.0}" : $"{d.value:0}";
        ink.Write(d.name, cx - 78, cy + r + 15, Ink.Dim, maxWidth: 92);
        if (!off) { ink.Write(shown, cx + 78, cy + r + 15, Ink.Amber, GUIStyle.MonospacedFont, 1, 60); }
    }

    // Hover tips only: the picture is to look at. A click takes you to the switchboard, where the controls are.
    void UpdatePlantClicks(float deltaTime, GUICustomComponent c)
    {
        hoverTip = hoverSpot = null;
        if (Plant is not Plant p) { return; }
        rotorTurn = (rotorTurn + deltaTime * p.Omega * 24) % 4000;
        if (GUI.MouseOn != c) { return; }
        var ink = new Ink(null!, c.Rect, W, H);
        string? spot = null;
        foreach (string name in new[] { "vessel", "pressurizer", "sg", "condenser", "turbine", "generator", "breaker", "feed_pump", "diesel", "pump_a", "pump_b" })
        {
            if (Over(ink, name)) { spot = name; }
        }
        hoverSpot = spot;
        if (spot != null && PlayerInput.PrimaryMouseButtonClicked()) { ShowPage(SwitchboardPage); Click("ui_tab"); }
        switch (spot)
        {
            case "pump_a" or "pump_b":
                int i = spot == "pump_a" ? 0 : 1;
                hoverTip = $"COOLANT PUMP {(i == 0 ? 'A' : 'B')}: {p.Pumps[i].ToString().ToUpperInvariant()}";
                break;
            case "turbine":
                hoverTip = $"TURBINE: {(p.TurbineTripped ? "STOPPED" : "RUNNING")}";
                break;
            case "vessel":
                hoverTip = $"REACTOR VESSEL: {(p.Canisters == 0 ? "no fuel" : $"{p.Canisters} {p.Fuel} canister{(p.Canisters == 1 ? "" : "s")}")}";
                break;
            case "pressurizer":
                hoverTip = $"PRESSURIZER: {p.PrimaryPressure:0.0} MPa, bubble {p.PressurizerTemp:0} °C\n{p.SubcoolingMargin:0} °C below boiling";
                break;
            case "sg":
                hoverTip = $"STEAM GENERATOR: level {p.SteamGeneratorLevel:0} %{(p.SteamGeneratorFouling > 0 ? ", FOULED" : "")}";
                break;
            case "condenser":
                hoverTip = $"CONDENSER: steam dump {(p.SteamDump > 0.05 ? $"{p.SteamDump * 100:0} %" : "shut")}";
                break;
            case "feed_pump":
                hoverTip = "FEED PUMP: automatic";
                break;
            case "generator" or "breaker":
                hoverTip = $"GENERATOR: {p.ElectricOutput * Scale:0} kW\nLoad {Load:0} kW";
                break;
            case "diesel":
                hoverTip = $"EMERGENCY GENERATOR: {(GeneratorRunning ? "RUNNING" : "STOPPED")}";
                break;
        }
    }
}
