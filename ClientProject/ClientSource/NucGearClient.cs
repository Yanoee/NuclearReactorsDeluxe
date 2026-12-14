using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace NuclearReactorsDeluxe;

// The radiometer's face while it's in your hand: a needle in a cream window with a 0-5 and a 0-200 scale,
// the range switch on the right, the battery check and the OVER lamp. Clicks in your ears follow the reading.
public partial class NucGeiger
{
    const float W = 420, H = 300;
    float needle;

    partial void InitProjSpecific() => CreateGUI();

    public override bool RecreateGUIOnResolutionChange => true;

    protected override void CreateGUI()
    {
        if (GuiFrame == null) { return; }
        new GUICustomComponent(new RectTransform(Vector2.One, GuiFrame.RectTransform), (sb, c) => Draw(new Ink(sb, c.Rect, W, H)), (_, c) => Click(new Ink(null!, c.Rect, W, H)));
        NucPda.CloseButton(GuiFrame, 4);
    }

    float Angle(float f) => MathF.PI * (1.25f + 0.5f * Math.Clamp(f, 0f, 1.04f));

    Vector2 OnArc(float f, float radius) => new Vector2(155, 240) + new Vector2(MathF.Cos(Angle(f)), MathF.Sin(Angle(f))) * radius;

    // The case is painted (Art/geiger_ui.py, UI/geiger.png); the knob, keys and lamp are the switchboard's.
    static readonly ConsoleArt.Piece Knob = new(320, 0, 48, 48), KeyUp = new(416, 0, 48, 32, 10), KeyDown = new(416, 32, 48, 32, 10),
        Pilot = new(256, 0, 32, 32), PilotGlass = new(288, 0, 32, 32);
    static readonly string[] Keys = ["BAT", "LAMP", "BUZZ"];
    float lampHeld;

    static float KnobAngle(int range) => MathHelper.ToRadians(-120 + range * 40);

    void Draw(Ink ink)
    {
        if (ConsoleArt.Texture("geiger.png") is Texture2D face) { ink.Batch.Draw(face, ink.R(0, 0, W, H), Color.White); }
        var parts = ConsoleArt.Texture("switchboard.png");
        var red = new Color(170, 30, 24);
        for (int i = 0; i <= 10; i++)
        {
            float f = i / 10f;
            Vector2 a = OnArc(f, 150), b = OnArc(f, i % 2 == 0 ? 136 : 142);
            ink.Line(a.X, a.Y, b.X, b.Y, Color.Black, 2);
            if (i % 2 == 0)
            {
                Vector2 t = OnArc(f, 124);
                ink.Write($"{i / 2}", t.X, t.Y, Color.Black, align: 0);
                Vector2 r = OnArc(f, 104);
                ink.Write($"{i * 20}", r.X, r.Y, red, align: 0);
            }
        }
        for (float f = 0.74f; f < 0.86f; f += 0.01f)
        {
            Vector2 a = OnArc(f, 152), b = OnArc(f, 158);
            ink.Line(a.X, a.Y, b.X, b.Y, red, 3);
        }
        Vector2 bat = OnArc(0.8f, 170);
        ink.Write("BAT", bat.X, bat.Y, red, align: 0);
        ink.Write("mR/h", 155, 178, Color.Black * 0.7f, align: 0);
        float full = Ranges[Range].FullScale;
        string scale = Range == Ranges.Length - 1 ? "0-200 R/h, red scale" : full < 1f ? $"0-{full:0.0} mR/h" : full < 1000f ? $"0-{full:0} mR/h" : $"0-{full / 1000:0} R/h";
        ink.Write(Battery == null ? "NO BATTERY" : scale, 50, 64, Battery == null ? red : Color.Black * 0.75f);
        Vector2 tip = OnArc(needle, 148);
        ink.Line(155, 232, tip.X, tip.Y, Color.Black, 2);

        // Range knob on its plate, the ranges engraved round it.
        for (int i = 0; i < Ranges.Length; i++)
        {
            float a = KnobAngle(i);
            Vector2 at = new Vector2(350, 118) + new Vector2(MathF.Sin(a), -MathF.Cos(a)) * 43;
            ink.Write(Ranges[i].Name, at.X, at.Y, Range == i ? Color.Black : new Color(40, 40, 36) * 0.75f, align: 0);
        }
        if (parts != null)
        {
            Rectangle src = Knob.Rect;
            ink.Batch.Draw(parts, ink.P(350, 118), src, Color.White, KnobAngle(Range), new Vector2(src.Width, src.Height) / 2, 46 * ink.Scale / src.Width, SpriteEffects.None, 0);
        }
        ink.Write("RANGE", 350, 186, Ink.Text * 0.8f, align: 0);

        // Test keys and the OVER lamp.
        for (int k = 0; k < Keys.Length; k++)
        {
            float x0 = 34 + k * 70;
            bool down = ink.Over(x0, 246, x0 + 58, 282) && PlayerInput.PrimaryMouseButtonHeld();
            ConsoleArt.Draw(ink.Batch, ink.R(x0 + 2, 249, x0 + 56, 279), down ? KeyDown : KeyUp, null, parts);
            ink.Write(Keys[k], x0 + 29, down ? 266 : 264, Ink.Text, align: 0);
        }
        bool lit = lampHeld > 0f || (Over && Battery != null && Timing.TotalTime % 0.5 < 0.3);
        ConsoleArt.Draw(ink.Batch, ink.R(246, 248, 278, 280), Pilot, null, parts);
        ConsoleArt.Draw(ink.Batch, ink.R(246, 248, 278, 280), PilotGlass, lit ? new Color(255, 70, 50) : new Color(90, 30, 24), parts);
        ink.Write("OVER", 262, 290, Ink.Text * 0.8f, align: 0);
    }

    void Click(Ink ink)
    {
        if (PlayerInput.PrimaryMouseButtonHeld() && ink.Over(104, 246, 162, 282) && Battery != null) { lampHeld = 0.1f; }
        if (!PlayerInput.PrimaryMouseButtonClicked()) { return; }
        if (Vector2.Distance(ink.Mouse, new Vector2(350, 118)) < 58)
        {
            Range = ink.Mouse.X >= 350 ? Math.Min(Range + 1, Ranges.Length - 1) : Math.Max(Range - 1, 0);
            ShipAlarms.Play("ui_switch", 0.6f);
        }
        for (int k = 0; k < Keys.Length; k++)
        {
            float x0 = 34 + k * 70;
            if (!ink.Over(x0, 246, x0 + 58, 282)) { continue; }
            ShipAlarms.Play("ui_button", 0.6f);
            if (k == 0) { CheckTimer = 2f; }
            if (k == 2 && Battery != null) { ShipAlarms.Play("geiger_roar", 0.5f); }
        }
    }

    public override void UpdateHUDComponentSpecific(Character character, float deltaTime, Camera cam)
    {
        float target = Battery is not Item battery ? 0f
            : CheckTimer > 0f ? 0.86f * battery.Condition / battery.MaxCondition
            : MilliRoentgen / Ranges[Range].FullScale;
        needle += (Math.Min(target, 1.04f) - needle) * Math.Min(1f, deltaTime * 5f);
        lampHeld -= deltaTime;
        NucPda.ReopenAfterPutAway(GuiFrame);
        if (Battery == null || character != Character.Controlled) { return; }
        ShipAlarms.Geiger(MilliRoentgen * 10f, 0.4f, deltaTime);  // 1 mR/h is about 10 uSv/h
    }
}

public partial class NucDecon
{
    const float W = 320, H = 195;

    partial void InitProjSpecific() => CreateGUI();

    public override bool RecreateGUIOnResolutionChange => true;

    protected override void CreateGUI()
    {
        if (GuiFrame == null) { return; }
        new GUICustomComponent(new RectTransform(Vector2.One, GuiFrame.RectTransform),
            (sb, c) => DrawBooth(new Ink(sb, c.Rect, W, H)),
            (_, c) => ClickBooth(new Ink(null!, c.Rect, W, H)));
        NucPda.CloseButton(GuiFrame, 4);
    }

    void DrawBooth(Ink ink)
    {
        ink.Box(0, 0, W, H, new Color(13, 21, 20, 245), new Color(68, 108, 96), 2);
        ink.Box(0, 0, W, 30, new Color(18, 32, 30, 255));
        ink.Write("DECON SHOWER BOOTH", 14, 15, Ink.Teal);

        // Frisk status badge
        Color friskCol = Frisk == 2 ? Ink.Red : Frisk == 1 ? Ink.Green : Ink.Dim;
        string friskTxt = Frisk == 2 ? "CONTAMINATED" : Frisk == 1 ? "CLEAN" : "STANDBY";
        ink.Box(W - 122, 6, W - 28, 24, friskCol * 0.2f, friskCol, 1);
        ink.Write(friskTxt, W - 75, 15, friskCol, align: 0);

        // Soap level & segmented 10-wash bar
        int washes = WashesLeft;
        float pct = SoapPercent;
        ink.Write($"SOAP SOLUTION  {pct * 100f:0} %", 16, 46, Soap == null ? Ink.Red : Ink.Text);
        ink.Write($"{washes} / 10 WASHES", W - 16, 46, washes > 0 ? Ink.Teal : Ink.Red, align: 1);

        float bx = 16, by = 60, bw = W - 32, bh = 18;
        ink.Box(bx, by, bx + bw, by + bh, new Color(8, 12, 12), new Color(55, 80, 74), 1);
        if (pct > 0f)
        {
            Color barCol = pct > 0.35f ? new Color(75, 205, 175) : pct > 0.15f ? Ink.Amber : Ink.Red;
            ink.Box(bx + 2, by + 2, bx + 2 + (bw - 4) * pct, by + bh - 2, barCol);
        }
        // 10 wash segment dividers
        for (int i = 1; i < 10; i++)
        {
            float sx = bx + bw * i / 10f;
            ink.Line(sx, by + 1, sx, by + bh - 1, new Color(10, 16, 15), 1.5f);
        }

        // Wash status / active progress bar
        if (Washing)
        {
            float wp = WashProgress;
            ink.Write($"WASHING...  {WashSecondsLeft:0.0} S", 16, 98, new Color(110, 210, 255));
            ink.Box(16, 110, W - 16, 124, new Color(8, 12, 14), new Color(65, 125, 155), 1);
            ink.Box(18, 112, 18 + (W - 36) * wp, 122, new Color(95, 200, 255));
        }
        else
        {
            string hint = Soap == null ? "LOAD SOAP WATER CANISTER BELOW" : "STEP IN WITH SUIT (AUTO) OR PRESS WASH";
            ink.Write(hint, W / 2f, 108, Soap == null ? Ink.Red : Ink.Dim, align: 0);
        }

        // WASH button
        bool canWash = !Washing && Soap != null;
        bool over = canWash && ink.Over(16, 138, W - 16, 178);
        Color btnBg = !canWash ? new Color(26, 30, 30) : over ? new Color(36, 115, 98) : new Color(24, 82, 70);
        Color btnBd = !canWash ? new Color(60, 66, 66) : new Color(95, 220, 185);
        ink.Box(16, 138, W - 16, 178, btnBg, btnBd, 2);
        string btnTxt = Washing ? "SHOWER ACTIVE" : Soap == null ? "NO SOAP LOADED" : "START DECON WASH (8 S)";
        ink.Write(btnTxt, W / 2f, 158, canWash ? Color.White : Ink.Dim, align: 0);
    }

    void ClickBooth(Ink ink)
    {
        if (!PlayerInput.PrimaryMouseButtonClicked()) { return; }
        if (ink.Over(16, 138, W - 16, 178) && !Washing)
        {
            TriggerWash(Character.Controlled);
        }
    }

    partial void Say(Character character, string text)
    {
        if (character == Character.Controlled) { GUI.AddMessage(TextManager.Get(text), GUIStyle.Red); }
    }

    int shownWashes = -1;

    // The prompt says how much soap is left.
    partial void Hint()
    {
        int washes = WashesLeft;
        if (washes == shownWashes) { return; }
        shownWashes = washes;
        DisplayMsg = TextManager.ParseInputTypes(washes > 0 ? TextManager.GetWithVariable("nuc.itemmsg.wash", "[washes]", washes.ToString()) : TextManager.Get("nuc.itemmsg.nosoap"));
    }

    partial void WashStarted() => ShipAlarms.Play("decon_shower", 0.8f, item.WorldPosition);

    // Two roses in the booth's roof.
    partial void Water(float deltaTime)
    {
        if (GameMain.ParticleManager == null) { return; }
        foreach (float x in new[] { -18f, 18f })
        {
            Vector2 rose = item.WorldPosition + new Vector2(x, item.Rect.Height * 0.5f - 20f);
            for (int i = 0; i < 2; i++)
            {
                GameMain.ParticleManager.CreateParticle("waterdrop", rose + new Vector2(Rand.Range(-10f, 10f), 0f),
                    new Vector2(Rand.Range(-20f, 20f), -Rand.Range(180f, 300f)), hullGuess: item.CurrentHull);
            }
        }
    }
}

// The sprayer: the pack's gauges under your character while you hold the lance, the hiss, the mist, and the hose to the pack.
public partial class NucSprayer : IDrawableComponent
{
    public Vector2 DrawSize => new Vector2(400, 400);

    public void Draw(SpriteBatch spriteBatch, bool editing, float itemDepth = -1, Color? overrideColor = null)
    {
        if (item.ParentInventory?.Owner is not Character holder || !holder.HeldItems.Contains(item) || item.body is not { Enabled: true } body) { return; }
        if (Pack(holder) == null || holder.AnimController.GetLimb(LimbType.Torso) is not Limb torso) { return; }

        float s = item.Scale;
        float dir = holder.AnimController.Dir;
        float depth = Math.Min(0.99f, item.GetDrawDepth() + 0.015f);

        // Start at the lower manifold of the sprayer pack on the character's back.
        Vector2 packOffset = Vector2.Transform(new Vector2(-16f * dir, -12f), Matrix.CreateRotationZ(torso.body.DrawRotation));
        Vector2 from = torso.DrawPosition + packOffset;

        // End at the rear hose barb of the decon lance.
        Vector2 lanceOffset = Vector2.Transform(new Vector2(-66f * body.Dir * s, -3f * s), Matrix.CreateRotationZ(body.DrawRotation));
        Vector2 to = item.DrawPosition + lanceOffset;

        float dist = Vector2.Distance(from, to);
        if (dist < 2f || dist > 350f) { return; }

        // Smooth catenary curve with natural downward slack.
        float sag = Math.Clamp(26f + dist * 0.26f, 18f, 72f);
        Vector2 ctrl = (from + to) * 0.5f - new Vector2(0f, sag);
        bool active = Timing.TotalTime - lastSprayed < 0.15;

        Color outerCol = new Color(18, 22, 22);
        Color innerCol = active ? new Color(76, 138, 128) : new Color(54, 64, 62);
        Color collarCol = new Color(138, 132, 110);

        const int steps = 18;
        Vector2 prev = from;
        for (int i = 1; i <= steps; i++)
        {
            float t = i / (float)steps;
            float u = 1f - t;
            Vector2 p = u * u * from + 2f * u * t * ctrl + t * t * to;
            Vector2 a = new(prev.X, -prev.Y), b = new(p.X, -p.Y);
            GUI.DrawLine(spriteBatch, a, b, outerCol, depth + 0.002f, 5);
            GUI.DrawLine(spriteBatch, a, b, innerCol, depth + 0.001f, 2);
            if (i == 1 || i == steps)
            {
                GUI.DrawLine(spriteBatch, a, b, collarCol, depth, 6);
            }
            prev = p;
        }
    }
    Barotrauma.Sounds.SoundChannel? sprayChannel;
    double lastSprayed;

    partial void Sprayed(Vector2 nozzle, Vector2 dir, bool flowing, float deltaTime)
    {
        lastSprayed = Timing.TotalTime;
        float targetGain = flowing ? 0.65f : 0.18f;
        if (sprayChannel is not { IsPlaying: true })
        {
            sprayChannel = ShipAlarms.Play("sprayer_spray", targetGain, nozzle, 1000f, track: false);
            if (sprayChannel != null) { sprayChannel.Looping = true; }
        }
        if (sprayChannel != null)
        {
            sprayChannel.Position = new Vector3(nozzle, 0f);
            sprayChannel.Gain = targetGain;
        }
        if (flowing) { RadDust.WashCone(nozzle, dir, 340f, deltaTime); }
        if (GameMain.ParticleManager == null) { return; }
        for (int i = 0; i < (flowing ? 3 : 1); i++)
        {
            Vector2 spread = new Vector2(-dir.Y, dir.X) * Rand.Range(-0.15f, 0.15f);
            GameMain.ParticleManager.CreateParticle(flowing ? "extinguisher" : "waterdrop", nozzle,
                (dir + spread) * (flowing ? 1000f : 60f), hullGuess: item.CurrentHull);
        }
    }

    public override void Update(float deltaTime, Camera cam)
    {
        base.Update(deltaTime, cam);
        if (sprayChannel != null && (!Net.InRound || item.Removed || Timing.TotalTime - lastSprayed > 0.15))
        {
            sprayChannel.FadeOutAndDispose();
            sprayChannel = null;
        }
    }

    protected override void RemoveComponentSpecific()
    {
        base.RemoveComponentSpecific();
        sprayChannel?.FadeOutAndDispose();
        sprayChannel = null;
    }

    static Sprite? o2Icon;

    public static void DisposeIcon()
    {
        o2Icon?.Remove();
        o2Icon = null;
    }

    public override void DrawHUD(SpriteBatch spriteBatch, Character character)
    {
        if (character != Character.Controlled || GameMain.GameScreen?.Cam is not Camera cam) { return; }
        Item? pack = Pack(character);
        Vector2 at = cam.WorldToScreen(character.WorldPosition + new Vector2(0f, -112f));
        if (pack == null)
        {
            string nopack = TextManager.Get("nuc.sprayer.nopack").Value;
            Vector2 ns = GUIStyle.SmallFont.MeasureString(nopack);
            GUI.DrawRectangle(spriteBatch, new Rectangle((int)(at.X - ns.X / 2 - 8), (int)at.Y - 4, (int)ns.X + 16, (int)ns.Y + 8), new Color(12, 16, 16, 220), isFilled: true);
            GUI.DrawRectangle(spriteBatch, new Rectangle((int)(at.X - ns.X / 2 - 8), (int)at.Y - 4, (int)ns.X + 16, (int)ns.Y + 8), Ink.Red * 0.8f, isFilled: false);
            GUIStyle.SmallFont.DrawString(spriteBatch, nopack, new Vector2((int)(at.X - ns.X / 2), (int)at.Y), Ink.Red);
            return;
        }

        var soaps = pack.OwnInventory?.AllItems.Where(i => i.HasTag("nuc_soap".ToIdentifier())).ToList() ?? [];
        Item? air = pack.OwnInventory?.AllItems.FirstOrDefault(i => i.HasTag("oxygensource".ToIdentifier()));
        float s1 = soaps.ElementAtOrDefault(0) is Item i1 ? Math.Clamp(i1.Condition / i1.MaxCondition, 0f, 1f) : 0f;
        float s2 = soaps.ElementAtOrDefault(1) is Item i2 ? Math.Clamp(i2.Condition / i2.MaxCondition, 0f, 1f) : 0f;
        float o2 = air != null ? Math.Clamp(air.Condition / air.MaxCondition, 0f, 1f) : 0f;
        bool hasSoap = Soap(pack) != null;
        bool hasAir = Air(pack) != null;

        int w = 236, h = 54;
        int x0 = (int)(at.X - w / 2f), y0 = (int)at.Y - 6;
        GUI.DrawRectangle(spriteBatch, new Rectangle(x0, y0, w, h), new Color(10, 16, 16, 225), isFilled: true);
        GUI.DrawRectangle(spriteBatch, new Rectangle(x0, y0, w, h), (hasSoap && hasAir ? Ink.Teal : Ink.Red) * 0.85f, isFilled: false);

        void DrawMiniBar(int bx, int by, int bw, float frac, string label, Color fill)
        {
            GUIStyle.SmallFont.DrawString(spriteBatch, label, new Vector2(bx, by), frac > 0f ? Ink.Text : Ink.Red);
            int barY = by + 15;
            GUI.DrawRectangle(spriteBatch, new Rectangle(bx, barY, bw, 7), new Color(22, 28, 28), isFilled: true);
            if (frac > 0f) { GUI.DrawRectangle(spriteBatch, new Rectangle(bx + 1, barY + 1, (int)((bw - 2) * frac), 5), fill, isFilled: true); }
        }

        DrawMiniBar(x0 + 8, y0 + 5, 58, s1, $"S1 {s1 * 100f:0}%", new Color(75, 205, 175));
        DrawMiniBar(x0 + 74, y0 + 5, 58, s2, $"S2 {s2 * 100f:0}%", new Color(75, 205, 175));

        // Small oxygen tank icon (red when missing or empty, cyan when loaded) + O2 bar
        o2Icon ??= new Sprite("Content/UI/StatusMonitorUI.png", new Rectangle(64, 448, 64, 64), new Vector2(0.5f, 0.5f));
        Color o2Col = !hasAir ? Ink.Red : o2 > 0.25f ? new Color(100, 210, 255) : Ink.Amber;
        o2Icon.Draw(spriteBatch, new Vector2(x0 + 152, y0 + 17), o2Col, scale: 0.34f);
        DrawMiniBar(x0 + 166, y0 + 5, 62, o2, hasAir ? $"O2 {o2 * 100f:0}%" : "NO O2!", o2Col);

        string hint = !hasAir ? "LOAD OXYGEN TANK IN PACK" : !hasSoap ? "LOAD SOAP WATER IN PACK" : TextManager.Get("nuc.sprayer.hint").Value;
        Vector2 hs = GUIStyle.SmallFont.MeasureString(hint);
        GUIStyle.SmallFont.DrawString(spriteBatch, hint, new Vector2((int)(x0 + (w - hs.X) / 2f), y0 + 34), hasAir && hasSoap ? GUIStyle.TextColorDim : Ink.Red);
    }
}

// Burning metal throws white sparks, much more than a normal fire.
public static partial class MetalFire
{
    static partial void Sparks(float deltaTime)
    {
        if (GameMain.ParticleManager == null) { return; }
        foreach (Blaze b in Blazes)
        {
            if (Rand.Range(0f, 1f) > (0.3f + b.Fuel) * 25f * deltaTime) { continue; }
            Vector2 at = b.WorldPosition + new Vector2(Rand.Range(-40f, 40f), Rand.Range(0f, 20f));
            GameMain.ParticleManager.CreateParticle("whitespark", at, new Vector2(Rand.Range(-150f, 150f), Rand.Range(100f, 400f)), hullGuess: b.Hull);
        }
    }
}

static partial class Note
{
    static partial void ShowSide(Character? who, string text, bool bad)
    {
        if (who == Character.Controlled) { GUI.AddMessage(text, bad ? GUIStyle.Orange : GUIStyle.Green); }
    }
}

public partial class NucDosimeter
{
    // A chirp for the dose rate, a burst at each dose mark, steady beeping for a strong field or a deadly dose.
    // Your own badge is loud; everyone else's is a faint tick close by, so the bots' badges don't sound like yours.
    partial void Beep(int kind)
    {
        bool mine = item.GetRootInventoryOwner() == Character.Controlled;
        string sound = kind == 1 ? "dosimeter_chirp" : kind == 2 ? "dosimeter_mark" : "dosimeter_alarm";
        ShipAlarms.Play(sound, mine ? 0.7f : 0.15f, item.WorldPosition, mine ? 600f : 250f);
    }
}

// The tongs' inner rod slides out of the tube and the jaws ride on its end, shut round a canister, open when empty.
public partial class NucTongs : IDrawableComponent
{
    static Texture2D? kit;
    static readonly string KitFile = System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(typeof(NucTongs).Assembly.Location)!, "..", "..", "Content", "Items", "Kit", "kit.png"));

    internal static Texture2D? KitTexture() => kit ??= System.IO.File.Exists(KitFile) ? Sprite.LoadTexture(KitFile, compress: false) : null;

    public static void DisposeKit()
    {
        kit?.Dispose();
        kit = null;
    }

    public Vector2 DrawSize => new Vector2(600, 600) * item.Scale;

    public void Draw(SpriteBatch spriteBatch, bool editing, float itemDepth = -1, Color? overrideColor = null)
    {
        if (item.body is not { Enabled: true } body || item.GetComponent<ItemContainer>() is not { } jaws) { return; }
        if (KitTexture() is not Texture2D tex) { return; }
        float rot = body.DrawRotation, s = item.Scale, depth = item.GetDrawDepth();
        Vector2 Along(float x) => item.DrawPosition + Vector2.Transform(new Vector2(x * body.Dir * s, 0f), Matrix.CreateRotationZ(rot));
        var flip = body.Dir < 0 ? SpriteEffects.FlipHorizontally : SpriteEffects.None;
        Color tint = overrideColor ?? item.GetSpriteColor();
        float from = Mouth - 4f, to = jaws.ItemPos.X - 32f;
        if (to > from)
        {
            Vector2 mid = Along((from + to) / 2f);
            spriteBatch.Draw(tex, new Vector2(mid.X, -mid.Y), new Rectangle(0, 32, 64, 8), tint, -rot, new Vector2(32, 4), new Vector2((to - from) / 64f * s, s), flip, depth + 0.002f);
        }
        Vector2 at = Along(jaws.ItemPos.X);
        var src = Held != null ? new Rectangle(64, 32, 64, 44) : new Rectangle(128, 32, 64, 44);
        spriteBatch.Draw(tex, new Vector2(at.X, -at.Y), src, tint, -rot, new Vector2(32, 22), s, flip, depth - 0.002f);
    }
}

public partial class NucFuel
{
    partial void FlashFx()
    {
        Vector2 at = RadiationPosition;
        ShipAlarms.Play("reactor_start", 1f, at, 2200f);
        if (GameMain.ParticleManager == null) { return; }
        for (int i = 0; i < 18; i++)
        {
            float a = Rand.Range(0f, MathF.PI * 2f);
            float spd = Rand.Range(120f, 380f);
            GameMain.ParticleManager.CreateParticle("whitespark", at, new Vector2(MathF.Cos(a), MathF.Sin(a)) * spd, hullGuess: item.CurrentHull);
        }
    }
}

public partial class NucSprayBottle
{
    partial void Squirt(Character? target)
    {
        ShipAlarms.Play("sprayer_spray", 0.35f, item.WorldPosition);
        if (GameMain.ParticleManager == null) { return; }
        Vector2 dir = target != null ? target.WorldPosition - item.WorldPosition : Vector2.UnitY;
        dir = dir.LengthSquared() > 1f ? Vector2.Normalize(dir) : Vector2.UnitY;
        for (int i = 0; i < 6; i++)
        {
            GameMain.ParticleManager.CreateParticle("waterdrop", item.WorldPosition, (dir + new Vector2(Rand.Range(-0.3f, 0.3f), Rand.Range(-0.3f, 0.3f))) * 250f, hullGuess: item.CurrentHull);
        }
    }
}

// In both hands: the case in the left, the probe in the right on its coiled cable. Right-click holds the probe out.
public partial class NucGeiger : IDrawableComponent
{
    public Vector2 DrawSize => new Vector2(300, 300);

    public void Draw(SpriteBatch spriteBatch, bool editing, float itemDepth = -1, Color? overrideColor = null)
    {
        if (item.ParentInventory?.Owner is not Character holder || !holder.HeldItems.Contains(item) || item.body is not { Enabled: true } body) { return; }
        if (holder.AnimController.GetLimb(LimbType.RightHand) is not Limb hand) { return; }
        if (NucTongs.KitTexture() is not Texture2D kit) { return; }
        float s = item.Scale, depth = item.GetDrawDepth() - 0.01f;
        Vector2 grip = hand.DrawPosition;
        Vector2 dir = holder.IsKeyDown(InputType.Aim) ? holder.CursorWorldPosition - holder.WorldPosition : new Vector2(holder.AnimController.Dir, -0.6f);
        dir = dir.LengthSquared() > 1f ? Vector2.Normalize(dir) : Vector2.UnitX;
        float angle = MathF.Atan2(dir.Y, dir.X);
        spriteBatch.Draw(kit, new Vector2(grip.X, -grip.Y), new Rectangle(0, 160, 48, 16), overrideColor ?? item.GetSpriteColor(), -angle,
            new Vector2(10, 8), s * 1.2f, SpriteEffects.None, depth);

        // The cable: from the case's bottom to the probe's back end, sagging, wound in small loops.
        Vector2 from = item.DrawPosition + Vector2.Transform(new Vector2(-14f * body.Dir * s, -14f * s), Matrix.CreateRotationZ(body.DrawRotation));
        Vector2 to = grip - dir * 8f * s;
        float sag = 18f + Vector2.Distance(from, to) * 0.25f;
        Vector2 last = from;
        for (int i = 1; i <= 40; i++)
        {
            float t = i / 40f;
            Vector2 p = Vector2.Lerp(from, to, t) - new Vector2(0, sag * 4f * t * (1f - t));
            Vector2 along = Vector2.Normalize(to - from + new Vector2(0.001f, 0f));
            p += new Vector2(-along.Y, along.X) * MathF.Sin(t * MathF.PI * 2f * 9f) * 2.2f;
            GUI.DrawLine(spriteBatch, new Vector2(last.X, -last.Y), new Vector2(p.X, -p.Y), new Color(22, 22, 20), depth + 0.001f, 2);
            last = p;
        }
    }
}
