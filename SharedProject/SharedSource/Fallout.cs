using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace NuclearReactorsDeluxe;

// Nuclear shells, nuclear depth charges and the nuclear gun's bolts leave fallout (design/42): a flash of dose to everyone in
// reach, falling off with distance, and contamination in every room the blast reaches, drifting on through the ducts.
[HarmonyPatch(typeof(Explosion), nameof(Explosion.Explode))]
static class Fallout
{
    static void Postfix(Explosion __instance, Vector2 worldPosition, Entity damageSource)
    {
        if (Net.IsClient || damageSource is not Item item ||
            !(item.HasTag("nuclearexplosive".ToIdentifier()) || item.Prefab.Identifier.Value.Contains("nuclear"))) { return; }
        float reach = Math.Max(__instance.Attack.Range, 300f) * 2.5f;
        foreach (Hull hull in Hull.HullList)
        {
            float near = 1f - Vector2.Distance(hull.WorldPosition, worldPosition) / reach;
            if (near > 0f) { Radiation.Contaminate(hull, 300f * near); Radiation.Dust(hull, 3f * near); }
        }
        foreach (Character c in Character.CharacterList)
        {
            float near = 1f - Vector2.Distance(c.WorldPosition, worldPosition) / reach;
            if (near > 0f && !c.IsDead) { Radiation.Expose(c, 1000f * 3600f * near * near, 1f, uncapped: true); }  // 1 Sv at the centre
        }
    }
}
