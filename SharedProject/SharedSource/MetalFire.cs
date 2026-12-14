using Barotrauma;
using Microsoft.Xna.Framework;

namespace NuclearReactorsDeluxe;

// Metal fires (design/15): fuel cladding (zirconium) burning in air, or a molten core. A normal extinguisher or the fixed
// suppression knocks the flames down, but the metal underneath keeps burning and flares back up after a few seconds.
// Water in the room makes it worse. Only Class D powder (salt) smothers it: it crusts over the metal and starves it.
public static partial class MetalFire
{
    public class Blaze(Hull hull, Vector2 offset, float fuel)
    {
        public Hull Hull = hull;
        public Vector2 Offset = offset;  // from the room's centre
        public float Fuel = fuel;        // 1 = burns about 8 minutes on its own
        public Item? Source;             // a burning canister: the fire goes where it goes
        public float Relight;

        public Vector2 WorldPosition => Centre(Hull) + Offset;
    }

    public static readonly List<Blaze> Blazes = [];
    const float BurnTime = 480f;

    public static void Clear()
    {
        Blazes.Clear();
        noClassD.Clear();
    }

    static Vector2 Centre(Hull hull) => new(hull.WorldRect.Center.X, hull.WorldRect.Y - hull.WorldRect.Height / 2f);

    public static void Start(Hull hull, Vector2 worldPosition, float fuel, Item? source = null)
    {
        if (Net.IsClient) { return; }
        var near = Blazes.FirstOrDefault(b => source != null ? b.Source == source : b.Hull == hull && Vector2.Distance(b.WorldPosition, worldPosition) < 150f);
        if (near != null) { near.Fuel = Math.Max(near.Fuel, fuel); return; }
        Blazes.Add(new Blaze(hull, worldPosition - Centre(hull), fuel) { Source = source });
    }

    public static bool Feeds(FireSource fire) => Blazes.Any(b => b.Hull == fire.Hull && fire.IsInDamageRange(b.WorldPosition, 150f));

    public static void Update(float deltaTime)
    {
        if (!Net.InRound) { return; }
        Sparks(deltaTime);
        Step(deltaTime);
    }

    // The fires themselves, round or not: the self-test runs it at the menu.
    public static void Step(float deltaTime)
    {
        if (Net.IsClient || Blazes.Count == 0) { return; }
        foreach (Blaze b in Blazes.ToList())
        {
            if (b.Source is Item canister)
            {
                if (canister.Removed) { b.Source = null; }
                else if (canister.GetComponent<NucFuel>() is { Shielded: true })
                {
                    // Dunked into the water-filled cask, cooling chamber, or sealed reactor: extinguishes the cladding blaze.
                    Blazes.Remove(b);
                    continue;
                }
                else if (Hull.FindHull((canister.GetRootInventoryOwner() ?? canister).WorldPosition, canister.CurrentHull) is Hull now)
                {
                    b.Hull = now;
                    b.Offset = (canister.GetRootInventoryOwner() ?? canister).WorldPosition - Centre(now);
                }
            }
            b.Fuel -= deltaTime / BurnTime;
            if (b.Hull.WaterPercentage > 10f && b.Hull.WaterPercentage < 90f) { b.Fuel = Math.Min(1.5f, b.Fuel + deltaTime * 0.01f); }
            if (b.Fuel <= 0f || b.Hull.Removed)
            {
                Blazes.Remove(b);
                continue;
            }

            Vector2 at = b.WorldPosition;
            FireSource? fire = b.Hull.FireSources.FirstOrDefault(f => !f.Removed && f.IsInDamageRange(at, 150f));
            float width = 60f + 240f * Math.Min(1f, b.Fuel);
            if (fire == null)
            {
                if ((b.Relight -= deltaTime) > 0f) { continue; }
                b.Relight = 4f;
                fire = new FireSource(at, b.Hull);
                if (fire.Removed || fire.Hull == null) { continue; }
            }
            if (fire.Size.X < width) { fire.Size = new Vector2(Math.Min(width, fire.Size.X + 80f * deltaTime), fire.Size.Y); }
        }
    }

    static partial void Sparks(float deltaTime);

    // design/48 B8: a bot sent at a fire with burning metal in it fetches the Class D first. With none to be had it falls back
    // to what it has, and doesn't look again for half a minute.
    static readonly Dictionary<Hull, double> noClassD = [];

    [HarmonyLib.HarmonyPatch(typeof(AIObjectiveExtinguishFire), "Act")]
    static class ClassDFirst
    {
        static bool Prefix(AIObjectiveExtinguishFire __instance, Hull ___targetHull)
        {
            if (!Blazes.Any(b => b.Hull == ___targetHull) || Timing.TotalTime - noClassD.GetValueOrDefault(___targetHull, -999) < 30) { return true; }
            Character bot = __instance.character;
            if (bot.HeldItems.Any(i => i.HasTag("nuc_classd".ToIdentifier()) && i.Condition > 0f)) { return true; }
            var get = new AIObjectiveGetItem(bot, "nuc_classd".ToIdentifier(), __instance.objectiveManager, equip: true) { AllowStealing = true };
            get.Abandoned += () => noClassD[___targetHull] = Timing.TotalTime;
            __instance.AddSubObjective(get);
            return false;
        }
    }
}
