using System.IO;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Sounds;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ReactorSim;

namespace NuclearReactorsDeluxe;

public partial class NucReactor : IDrawableComponent
{
    static partial void Tell(Character who, string text)
    {
        if (who == Character.Controlled) { GUI.AddMessage(text, GUIStyle.Orange); }
    }

    static Texture2D? look;
    static readonly string LookFile = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(NucReactor).Assembly.Location)!, "..", "..", "Content", "Items", "Reactor", "reactor.png"));
    double bladeTurn, lastDraw, steamDue;
    SoundChannel? hiss;
    public static (string Text, Vector2 At)? Hover;

    public Vector2 DrawSize => new Vector2(640, 336) * item.Scale;

    // The turbine's blade rows, a frame at a time at the shaft's speed (the wreck's are in its picture), and steam
    // puffing from the leaky gland and flanges while the steam line is under pressure.
    public void Draw(SpriteBatch spriteBatch, bool editing, float itemDepth = -1, Color? overrideColor = null)
    {
        float[] r = Numbers(RotorFrames) is { Length: > 0 } rows ? rows[0] : [];
        if (r.Length < 5 || r[2] < 1 || item.Condition <= 0f) { return; }
        look ??= File.Exists(LookFile) ? Sprite.LoadTexture(LookFile, compress: false) : null;
        if (look == null) { return; }
        double now = Timing.TotalTime, dt = Math.Clamp(now - lastDraw, 0, 0.1);
        lastDraw = now;
        double speed = FullMode ? Plant?.Omega ?? 0 : TurbineOutput > 5 ? 1 : 0;
        bladeTurn += dt * speed * 24;
        int frame = (int)bladeTurn % (int)r[2];
        float flip = item.FlippedX ? -1f : 1f;
        var at = new Vector2(item.DrawPosition.X + r[3] * flip * item.Scale, -(item.DrawPosition.Y + r[4] * item.Scale));
        var src = new Rectangle(frame * ((int)r[0] + 2), 2016, (int)r[0], (int)r[1]);
        spriteBatch.Draw(look, at, src, overrideColor ?? item.GetSpriteColor(), 0f, new Vector2(r[0], r[1]) / 2, item.Scale,
            item.FlippedX ? SpriteEffects.FlipHorizontally : SpriteEffects.None, item.GetDrawDepth() - 0.004f);
        DrawBeacon(spriteBatch, flip);

        if (editing || GameMain.ParticleManager == null || Plant is not Plant p || p.SteamPressure < 2 || now < steamDue) { return; }
        steamDue = now + 0.5 / Math.Clamp(p.SteamPressure / 6.5, 0.3, 1.2);
        float[][] leaks = Numbers(SteamLeaks);
        if (leaks.Length == 0 || leaks.Any(l => l.Length < 2) || item.CurrentHull is { WaterPercentage: > 80f }) { return; }
        float[] xy = leaks[Rand.Int(leaks.Length)];
        var leak = new Vector2(xy[0] * flip, xy[1]);
        GameMain.ParticleManager.CreateParticle("steam", item.WorldPosition + leak * item.Scale,
            new Vector2(Rand.Range(-15f, 15f), Rand.Range(25f, 60f)), 0f, item.CurrentHull);
    }

    // A steam leak (design/33): a jet of steam roaring out of a flange. Its valve is shut on the switchboard (design/49),
    // then the flange is bolted up with a wrench.
    public static void DisposeClientResources()
    {
        look?.Dispose();
        look = null;
        flangeOn = null;
    }

    public static bool CloseFlangeOnEscape()
    {
        if (flangeOn == null) { return false; }
        flangeOn = null;
        return true;
    }

    protected override void RemoveComponentSpecific()
    {
        base.RemoveComponentSpecific();
        hiss?.FadeOutAndDispose();
        hiss = null;
        if (flangeOn == this) { flangeOn = null; }
    }

    partial void Hands(float deltaTime)
    {
        Plant? p = FullMode && Net.InRound && !item.Removed ? Plant : null;
        bool jet = p is { SteamLeaking: true } && item.Condition > 0f;
        Vector2 leak = p is { SteamLeak: > 0 } ? Spot(LeakPoints, p.SteamLeak - 1, out Vector2 dir) : (dir = Vector2.Zero);
        if (jet && hiss is not { IsPlaying: true })
        {
            hiss = ShipAlarms.Play("mach_steam", 0.7f, leak, 1500f);
            if (hiss != null) { hiss.Looping = true; hiss.FrequencyMultiplier = 1.35f; }
        }
        else if (!jet && hiss != null)
        {
            hiss.FadeOutAndDispose();
            hiss = null;
        }
        if (jet && GameMain.ParticleManager != null)
        {
            float push = (float)Math.Clamp(p!.SteamPressure / 6.5, 0.3, 1.2);
            for (int i = 0; i < 2; i++)
            {
                Vector2 v = (dir + new Vector2(Rand.Range(-0.15f, 0.15f), Rand.Range(-0.15f, 0.15f))) * Rand.Range(300f, 480f) * push;
                GameMain.ParticleManager.CreateParticle("steamspray", leak, v, 0f, item.CurrentHull);
            }
        }

        if (Hover?.At is Vector2 old && Vector2.Distance(old, item.WorldPosition) < 1000f) { Hover = null; }
        if (p == null || Character.Controlled is not Character me || me.IsIncapacitated || Vector2.Distance(me.WorldPosition, item.WorldPosition) > 600f)
        {
            flangeOn = flangeOn == this ? null : flangeOn;
            return;
        }
        bool wrench = me.HeldItems.Any(i => i.Prefab.Identifier == "wrench" || i.HasTag("wrench".ToIdentifier()));
        if (flangeOn == this) { UpdateFlange(deltaTime, p, wrench); return; }
        if (GUI.MouseOn != null || p.SteamLeak == 0 || Vector2.Distance(me.CursorWorldPosition, leak) > 40f * item.Scale + 10f) { return; }
        if (!wrench || p.SteamLeaking)
        {
            Hover = (p.SteamLeaking ? "STEAM LEAK: shut its valve on the switchboard first" : "STEAM LEAK: fix it with a wrench", leak);
            return;
        }
        Hover = ("STEAM LEAK: [click] with the wrench to bolt the flange", leak);
        if (PlayerInput.PrimaryMouseButtonClicked())
        {
            flangeOn = this;
            flangeDone.Clear();
            flangeTime = 0f;
            flangeMisses = 0;
            flangeFrame ??= new GUICustomComponent(new RectTransform(Vector2.One, GUI.Canvas), (sb, _) => flangeOn?.DrawFlange(sb)) { CanBeFocused = true };
            ShipAlarms.Play("ui_tab", 0.6f);
        }
    }

    // The leak's flange (design/49): six bolts, torqued across like any flange, each one then the one opposite.
    // Two wrong ones or 15 s and it has to be started again.
    static GUICustomComponent? flangeFrame;
    static NucReactor? flangeOn;
    readonly List<int> flangeDone = [];
    float flangeTime;
    int flangeMisses;
    const int FlangeBolts = 6;

    static Rectangle FlangeArea
    {
        get
        {
            int h = (int)(GameMain.GraphicsHeight * 0.46f);
            return new Rectangle((GameMain.GraphicsWidth - h) / 2, (GameMain.GraphicsHeight - h) / 2, h, h);
        }
    }

    static Vector2 FlangeBolt(int k) =>
        new Vector2(180, 196) + new Vector2(MathF.Cos(k * MathHelper.TwoPi / FlangeBolts - MathHelper.PiOver2), MathF.Sin(k * MathHelper.TwoPi / FlangeBolts - MathHelper.PiOver2)) * 100;

    void UpdateFlange(float deltaTime, Plant p, bool wrench)
    {
        flangeFrame?.AddToGUIUpdateList(order: 1);
        flangeTime += deltaTime;
        string? stop = !wrench || p.SteamLeak == 0 ? "" :
            p.SteamLeaking ? "STEAM ON THE FLANGE: SHUT ITS VALVE FIRST" : flangeTime > 15f ? "TOO SLOW: START AGAIN" : null;
        if (stop != null)
        {
            if (stop != "") { GUI.AddMessage(stop, GUIStyle.Red); }
            flangeOn = null;
            return;
        }
        if (!PlayerInput.PrimaryMouseButtonClicked()) { return; }
        var ink = new Ink(null!, FlangeArea, 360, 360);
        for (int k = 0; k < FlangeBolts; k++)
        {
            if (flangeDone.Contains(k) || Vector2.Distance(ink.Mouse, FlangeBolt(k)) > 24) { continue; }
            if (flangeDone.Count % 2 == 1 && k != (flangeDone[^1] + FlangeBolts / 2) % FlangeBolts)
            {
                if (++flangeMisses >= 2) { GUI.AddMessage("GASKET PINCHED: TIGHTEN ACROSS. START AGAIN", GUIStyle.Red); flangeOn = null; }
                return;
            }
            flangeDone.Add(k);
            if (flangeDone.Count == FlangeBolts)
            {
                Net.Act(item, (byte)Do.PatchLeak, p.SteamLeak);
                ShipAlarms.Play("ui_ack", 0.7f);
                flangeOn = null;
            }
            return;
        }
    }

    void DrawFlange(SpriteBatch sb)
    {
        var ink = new Ink(sb, FlangeArea, 360, 360);
        ink.Box(0, 0, 360, 360, new Color(38, 42, 40), new Color(14, 16, 14), 3);
        ink.Write("STEAM LEAK  BOLT THE FLANGE", 14, 18, Ink.Text, GUIStyle.SubHeadingFont);
        ink.Box(14, 36, 346, 42, Color.Black);
        ink.Box(14, 36, 14 + 332 * Math.Clamp(1f - flangeTime / 15f, 0f, 1f), 42, flangeTime > 11f ? Ink.Red : Ink.Amber);
        Color steel = new(120, 124, 118);
        ink.Circle(180, 196, 130, steel, 6);
        ink.Circle(180, 196, 66, new Color(60, 62, 58), 4);
        for (int k = 0; k < FlangeBolts; k++)
        {
            Vector2 b = FlangeBolt(k);
            ink.Circle(b.X, b.Y, 16, flangeDone.Contains(k) ? Ink.Green : steel, 0, filled: true);
            ink.Circle(b.X, b.Y, 16, Color.Black, 2);
            if (flangeDone.Contains(k)) { ink.Write($"{flangeDone.IndexOf(k) + 1}", b.X, b.Y, Color.Black, align: 0); }
        }
        ink.Write("TIGHTEN ACROSS   ESC: LEAVE IT", 14, 346, Ink.Dim);
    }

    // The red beacon on top of the vessel (design/49): it turns with the console's SCRAM lamp, slow near a trip, fast in a
    // pre-trip, steady after a scram. Where it sits is in sprite pixels from the item's centre (y up), off the render.
    static readonly Vector2 BeaconAt = new(-120, 66);

    void DrawBeacon(SpriteBatch sb, float flip)
    {
        if (ConsoleArt.Texture("console.png") is not Texture2D tex) { return; }
        var state = FullMode && Plant is Plant p ? Alarms.ScramLamp(p) : Alarms.Lamp.Off;
        float s = item.Scale, depth = item.GetDrawDepth() - 0.005f;
        var at = new Vector2(item.DrawPosition.X + BeaconAt.X * flip * s, -(item.DrawPosition.Y + BeaconAt.Y * s));
        Rectangle dome = state == Alarms.Lamp.Off ? ConsoleArt.LampOff.Rect : ConsoleArt.LampOn.Rect;
        Color red = new(255, 50, 36);
        sb.Draw(tex, at, dome, state == Alarms.Lamp.Off ? new Color(150, 70, 60) : red, 0, new Vector2(dome.Width, dome.Height) / 2, 18 * s / dome.Width, SpriteEffects.None, depth);
        if (state == Alarms.Lamp.Off) { return; }
        float turn = (float)(Timing.TotalTime * (state == Alarms.Lamp.PreTrip ? 2.2 : state == Alarms.Lamp.Near ? 0.7 : 1.2) * MathHelper.TwoPi);
        float facing = (MathF.Cos(turn) + 1) / 2;
        Rectangle glow = ConsoleArt.Glow.Rect;
        sb.Draw(tex, at + new Vector2(MathF.Sin(turn) * 8 * s, 0), glow, red * (0.2f + 0.6f * facing), 0, new Vector2(glow.Width, glow.Height) / 2,
            new Vector2((50 + 170 * facing) * s / glow.Width, 46 * s / glow.Height), SpriteEffects.None, depth - 0.0001f);
    }

    public static void DrawHover(SpriteBatch sb)
    {
        if (Hover is not var (text, at)) { return; }
        Vector2 size = GUIStyle.SmallFont.MeasureString(text);
        var pos = new Vector2(at.X - size.X / 2f, -at.Y - size.Y - 24f);
        GUI.DrawRectangle(sb, pos - new Vector2(6f, 4f), size + new Vector2(12f, 8f), Color.Black * 0.6f, isFilled: true);
        GUIStyle.SmallFont.DrawString(sb, text, pos, Color.White);
    }

    // Sounds and pictures from the server (or from this game in singleplayer).
    partial void PlayFx(Show kind)
    {
        switch (kind)
        {
            case Show.Discharge: DischargeEffects(); break;
            case Show.CircleWilliam: ShipAlarms.Announce("circle_william"); break;
            case Show.Flooded:
                ShipAlarms.Play("flood_rush", 0.8f, item.WorldPosition);
                ShipAlarms.Announce("core_flooded");
                break;
            case Show.GenStart: ShipAlarms.Play("gen_start", 1f, item.WorldPosition, 2500f); break;
            case Show.GenStop: ShipAlarms.Play("gen_stop", 1f, item.WorldPosition, 2500f); break;
            case Show.GenCrank: ShipAlarms.Play("gen_crank", 0.9f, item.WorldPosition, 2500f); break;
            case Show.Silenced: ShipAlarms.Silence(); break;
        }
    }

    // The agent fills the room: a white cloud from the ceiling and the hiss of the cylinders.
    void DischargeEffects()
    {
        ShipAlarms.Play("suppression_discharge", 0.9f, item.WorldPosition);
        if (GameMain.ParticleManager == null || item.CurrentHull is not Hull hull) { return; }
        Rectangle r = hull.WorldRect;
        for (int i = 0; i < 80; i++)
        {
            var at = new Vector2(Rand.Range(r.X, r.Right), r.Y - Rand.Range(0f, 30f));
            GameMain.ParticleManager.CreateParticle("MistSmoke", at, new Vector2(Rand.Range(-60f, 60f), -Rand.Range(40f, 160f)), hullGuess: hull);
        }
    }
}

// The monitor's face when you select it: a big rate readout, the setpoint and a log-scale bar. Up close it clicks.
public partial class NucRadMonitor
{
    GUITextBlock? reading, status;
    GUIProgressBar? bar;

    partial void InitProjSpecific()
    {
        if (GuiFrame == null) { return; }
        var layout = new GUILayoutGroup(new RectTransform(new Vector2(0.88f, 0.8f), GuiFrame.RectTransform, Anchor.Center)) { Stretch = true, RelativeSpacing = 0.04f };
        new GUITextBlock(new RectTransform(new Vector2(1f, 0.18f), layout.RectTransform), "AREA RADIATION MONITOR", font: GUIStyle.SubHeadingFont, textAlignment: Alignment.Center);
        var screen = new GUIFrame(new RectTransform(new Vector2(1f, 0.34f), layout.RectTransform), style: "DigitalFrameDark");
        reading = new GUITextBlock(new RectTransform(new Vector2(0.95f, 0.9f), screen.RectTransform, Anchor.Center), "", font: GUIStyle.DigitalFont,
            textColor: GUIStyle.Green, textAlignment: Alignment.Center);
        bar = new GUIProgressBar(new RectTransform(new Vector2(1f, 0.14f), layout.RectTransform), barSize: 0f, style: "DeviceProgressBar");
        status = new GUITextBlock(new RectTransform(new Vector2(1f, 0.2f), layout.RectTransform), "", font: GUIStyle.SmallFont, textAlignment: Alignment.Center);
    }

    public override void UpdateHUDComponentSpecific(Character character, float deltaTime, Camera cam)
    {
        if (reading == null || bar == null || status == null) { return; }
        float uSv = Rate * 1000f;
        reading.Text = uSv < 1000f ? $"{uSv:0.0} uSv/h" : $"{Rate:0.00} mSv/h";
        reading.TextColor = Alarm ? GUIStyle.Red : uSv > 100f ? GUIStyle.Orange : GUIStyle.Green;
        bar.BarSize = MathHelper.Clamp(MathF.Log10(Math.Max(uSv, 0.1f) * 10f) / 7f, 0f, 1f);  // 0.1 uSv/h .. 1 Sv/h
        status.Text = $"ALARM AT {AlarmLevel:0.0} mSv/h   ·   {(Alarm ? "ALARM" : "NORMAL")}\nreads gamma plus contamination in this room";
    }

    // The horn when the alarm comes on, and Geiger clicks for whoever stands near it.
    partial void AlarmStarted() => ShipAlarms.Play("radmonitor_alarm", 0.7f, item.WorldPosition);

    partial void Tick(float deltaTime)
    {
        if (Character.Controlled is not Character me || Vector2.Distance(me.WorldPosition, item.WorldPosition) > 500f) { return; }
        ShipAlarms.Geiger(Rate * 1000f, 0.25f, deltaTime, item.WorldPosition);
    }
}
