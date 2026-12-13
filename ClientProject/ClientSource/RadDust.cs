using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace NuclearReactorsDeluxe;

// Contamination you can see (design/33): faint blue-green specks glowing in a dirty room, thick round whatever is leaking it
// (a loose canister, a reactor with broken fuel) and thinning out with distance, settled low on the floor and, above
// 1 mSv/h, hanging in the air too. Dirty people shed them and have a faint blue-green cast. Only seen through a working
// Geiger counter in your hand or a hazmat suit with a charged battery. Drawn after the lighting, so the specks glow.
static class RadDust
{
    struct Mote
    {
        public Vector2 At, Velocity;
        public float Age, Life, Size, Phase;
    }

    static readonly Color Glow = new(70, 255, 205);
    const int MaxMotes = 1500;  // a dirty boat must not drag the frame rate down
    static readonly List<Mote> motes = [];
    static readonly Dictionary<Hull, List<Vector2>> leaks = [];
    static readonly Dictionary<Hull, float> owed = [];
    static Texture2D? dot;
    static double lastDraw;
    static bool drawnThisFrame;
    static float seen, scan;
    static Submarine? moteSub;
    static Vector2 lastSubPos;

    public static void DisposeResources()
    {
        dot?.Dispose();
        dot = null;
        motes.Clear();
        owed.Clear();
        leaks.Clear();
        moteSub = null;
    }

    public static void WashCone(Vector2 nozzle, Vector2 dir, float reach, float deltaTime)
    {
        for (int i = motes.Count - 1; i >= 0; i--)
        {
            Mote m = motes[i];
            Vector2 to = m.At - nozzle;
            float along = Vector2.Dot(to, dir);
            if (along > -20f && along < reach && Math.Abs(dir.X * to.Y - dir.Y * to.X) < 90f)
            {
                m.Age += deltaTime * 14f;
                m.At += dir * (80f * deltaTime);
                if (m.Age >= m.Life) { motes.RemoveAt(i); }
                else { motes[i] = m; }
            }
        }
    }

    [HarmonyPatch(typeof(GameScreen), nameof(GameScreen.DrawMap))]
    static class ResetDrawFlag
    {
        static void Prefix() => drawnThisFrame = false;
    }

    [HarmonyPatch(typeof(Character), nameof(Character.DrawFront))]
    static class AfterTheLights
    {
        static void Postfix(Character __instance, SpriteBatch spriteBatch, Camera cam)
        {
            if (drawnThisFrame) { return; }
            drawnThisFrame = true;
            Draw(spriteBatch, cam);
            NucReactor.DrawHover(spriteBatch);
        }
    }

    static bool CanSee(Character me) =>
        me.HeldItems.Any(i => i.GetComponent<NucGeiger>()?.Battery != null) ||
        (Radiation.Suit(me) is Item suit && suit.OwnInventory?.AllItems.Any(i => i.HasTag("mobilebattery".ToIdentifier()) && i.Condition > 0f) == true);

    static void Draw(SpriteBatch sb, Camera cam)
    {
        float dt = (float)Math.Clamp(Timing.TotalTime - lastDraw, 0, 0.1);
        lastDraw = Timing.TotalTime;
        Character? me = Character.Controlled;
        seen = Math.Clamp(seen + (me != null && !me.IsDead && CanSee(me) ? dt : -dt) * 1.5f, 0f, 1f);
        if (seen <= 0f || me?.Submarine == null)
        {
            motes.Clear();
            owed.Clear();
            leaks.Clear();
            moteSub = null;
            return;
        }
        Vector2 subDelta = Vector2.Zero;
        if (moteSub != me.Submarine)
        {
            motes.Clear();
            owed.Clear();
            moteSub = me.Submarine;
            lastSubPos = me.Submarine.Position;
        }
        else
        {
            subDelta = me.Submarine.Position - lastSubPos;
            lastSubPos = me.Submarine.Position;
        }
        if (dot == null)
        {
            dot = new Texture2D(GameMain.Instance.GraphicsDevice, 32, 32);
            var pixels = new Color[32 * 32];
            for (int i = 0; i < pixels.Length; i++)
            {
                float d = Vector2.Distance(new Vector2(i % 32, i / 32), new Vector2(15.5f)) / 16f;
                pixels[i] = Color.White * MathF.Pow(Math.Clamp(1f - d, 0f, 1f), 2.2f);
            }
            dot.SetData(pixels);
        }
        if ((scan -= dt) <= 0f)
        {
            scan = 1f;
            FindLeaks(me.Submarine);
        }

        Vector2 view = cam.WorldViewCenter;
        foreach (Hull hull in Hull.HullList)
        {
            if (hull.Submarine != me.Submarine || Vector2.Distance(hull.WorldPosition, view) > 2200f) { continue; }
            float level = Radiation.Contamination.GetValueOrDefault(hull);
            if (level < 0.05f) { continue; }
            Rectangle r = hull.WorldRect;
            float wanted = Math.Min(150f, r.Width * r.Height / 40000f * 4f * MathF.Sqrt(level));
            float due = owed.GetValueOrDefault(hull) + wanted / 6f * dt;
            for (; due >= 1f; due -= 1f)
            {
                if (motes.Count < MaxMotes) { motes.Add(Spawn(hull, r, level)); }
            }
            owed[hull] = due;
        }
        foreach (Character c in Character.CharacterList)
        {
            if (c.Submarine != me.Submarine || Vector2.Distance(c.WorldPosition, view) > 2200f) { continue; }
            float dirt = Radiation.Carried(c) + Radiation.OnSuit(c);
            if (dirt < 0.02f) { continue; }
            float tint = Math.Min(0.16f, 0.05f + 0.04f * MathF.Log10(1f + dirt * 10f)) * seen;
            foreach (Limb limb in c.AnimController.Limbs)
            {
                if (limb.IsSevered || limb.Hidden) { continue; }
                sb.Draw(dot, Flip(limb.WorldPosition), null, Glow * tint, 0f, new Vector2(16f), 1.4f, SpriteEffects.None, 0f);
                if (motes.Count < MaxMotes && Rand.Range(0f, 1f) < Math.Min(2f, dirt) * 0.6f * dt)
                {
                    motes.Add(new Mote { At = limb.WorldPosition + Rand.Vector(10f), Velocity = Rand.Vector(10f) + new Vector2(0f, -6f), Life = Rand.Range(2f, 4f), Size = Rand.Range(0.12f, 0.2f), Phase = Rand.Range(0f, 6f) });
                }
            }
        }

        for (int i = motes.Count - 1; i >= 0; i--)
        {
            Mote m = motes[i];
            m.Age += dt;
            if (m.Age >= m.Life) { motes.RemoveAt(i); continue; }
            m.At += subDelta + (m.Velocity + new Vector2(MathF.Sin(m.Phase + m.Age * 1.3f) * 6f, 0f)) * dt;
            motes[i] = m;
            float fade = Math.Min(1f, Math.Min(m.Age, m.Life - m.Age) * 2f);
            float twinkle = 0.65f + 0.35f * MathF.Sin(m.Phase + m.Age * 5f);
            sb.Draw(dot, Flip(m.At), null, Glow * (0.55f * fade * twinkle * seen), 0f, new Vector2(16f), m.Size, SpriteEffects.None, 0f);
        }
    }

    static Vector2 Flip(Vector2 world) => new(world.X, -world.Y);

    // Most of it gathers round what's leaking it; the rest lies on the floor, and in a really dirty room hangs in the air.
    static Mote Spawn(Hull hull, Rectangle r, float level)
    {
        float bottom = r.Y - r.Height;
        Vector2 at;
        if (leaks.TryGetValue(hull, out var near) && Rand.Range(0f, 1f) < 0.6f)
        {
            at = near[Rand.Int(near.Count)] + new Vector2(Rand.Range(-1f, 1f) * Rand.Range(0f, 160f), Rand.Range(-1f, 1f) * Rand.Range(0f, 90f));
        }
        else if (level > 1f && Rand.Range(0f, 1f) < 0.4f)
        {
            at = new Vector2(Rand.Range(r.X, r.Right), Rand.Range(bottom + 20f, r.Y - 20f));
        }
        else
        {
            at = new Vector2(Rand.Range(r.X, r.Right), bottom + 8f + MathF.Pow(Rand.Range(0f, 1f), 2f) * r.Height * 0.35f);
        }
        at.X = Math.Clamp(at.X, r.X + 4f, r.Right - 4f);
        at.Y = Math.Clamp(at.Y, bottom + 4f, r.Y - 4f);
        return new Mote { At = at, Velocity = Rand.Vector(5f) + new Vector2(0f, 2f), Life = Rand.Range(4f, 8f), Size = Rand.Range(0.1f, 0.22f), Phase = Rand.Range(0f, 6f) };
    }

    static void FindLeaks(Submarine sub)
    {
        leaks.Clear();
        foreach (Hull gone in owed.Keys.Where(h => h.Removed).ToList()) { owed.Remove(gone); }
        foreach (Item item in Item.ItemList)
        {
            Entity holder = item.GetRootInventoryOwner() ?? item;
            if (item.Submarine != sub || Hull.FindHull(holder.WorldPosition, item.CurrentHull) is not Hull hull) { continue; }
            bool leaking = item.GetComponent<NucFuel>() is NucFuel fuel ? !fuel.Shielded && (fuel.Spent > 0.01f || fuel.Heat > 0.2f) && fuel.Reactor == null
                : item.GetComponent<NucReactor>() is { Plant.FailedFuel: true };
            if (!leaking) { continue; }
            if (!leaks.TryGetValue(hull, out var list)) { leaks[hull] = list = []; }
            list.Add(holder.WorldPosition);
        }
    }
}
