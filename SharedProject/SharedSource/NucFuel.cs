using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace NuclearReactorsDeluxe;

// One fuel canister. In a running core it gets hot and radioactive; taken out it cools and decays, but a spent canister
// stays radioactive for good. Only the reactor, an intact cask and the cooling chamber shield it. Fresh fuel is safe to hold.
// Heat needs water to go: a shut-down core cools a canister in minutes, the cooling chamber faster, air takes half an hour,
// and a canister left hot in air fails and leaks into the room (design/14). Used fuel kept anywhere but the core, the cask or
// the cooling chamber sheds dust that contaminates the boat; a burnt-out canister becomes a spent fuel canister, which only
// research outposts buy. A partly used one can't be sold at all (design/33). Once it has been in a running core it can only be
// moved with the fuel tongs (design/43): on a person anywhere else it drops at their feet and burns the hand.
public partial class NucFuel : ItemComponent, INucFx
{
    const float CoreHalfLife = 90f, ChamberHalfLife = 45f, AirHalfLife = 600f, ActivityHalfLife = 300f;
    const float StrengthAtFull = 1e7f;  // radiation strength of a canister pulled from a core at full power: ~100 Sv/h at 1 m
    public const float SafeHeat = 0.2f;

    [Serialize(0f, IsPropertySaveable.Yes)]
    public float Heat { get; set; }

    [Serialize(0f, IsPropertySaveable.Yes)]
    public float Activity { get; set; }

    // Xenon and the iodine that turns into it (design/42): each canister carries its own. In the core they follow the plant;
    // out of it they decay, so a poisoned canister is usable again after a while in the cask.
    [Serialize(0f, IsPropertySaveable.Yes)]
    public float Iodine { get; set; }

    [Serialize(0f, IsPropertySaveable.Yes)]
    public float Xenon { get; set; }

    // The weapons-grade canister: always a little radioactive, and it loses this much condition a minute anywhere.
    [Serialize(0f, IsPropertySaveable.No)]
    public float BaseActivity { get; set; }

    [Serialize(0f, IsPropertySaveable.No)]
    public float DecayPerMinute { get; set; }

    public NucFuel(Item item, ContentXElement element) : base(item, element) { IsActive = true; }

    public float Spent => item.Prefab.Identifier == SpentCanister ? 1f : 1f - item.Condition / item.MaxCondition;

    // The core and the blanket keep it shielded and hot; the reactor sets its heat and activity while it's in there.
    public NucReactor? Reactor => item.Container?.GetComponent<NucReactor>();

    public bool InCask => item.Container is Item cask && cask.HasTag("nuc_cask".ToIdentifier()) && cask.Condition > 10f;

    // Used fuel has 5 s out of the core to reach the cask (design/48 D5); after that, or dropped on the deck, it fouls the room
    // and goes on fouling it until it's shielded again or has cooled. A dead canister left in the core cools there, shielded.
    public float OutTime { get; private set; }
    bool fouled;
    float caskHalfLife;

    bool Mox => item.Prefab.Identifier.Value.Contains("mox");

    public bool InChamber => item.Container?.HasTag("nuc_coolchamber".ToIdentifier()) == true;

    public bool Shielded => Reactor != null || InCask || InChamber;

    public bool Leaking => Heat > 0.6f && !Shielded;

    public string HeatState => Heat > 0.5f ? "HOT" : Heat >= SafeHeat ? "WARM" : "SAFE TO PULL";

    public float RadiationStrength => Shielded ? 0f : StrengthAtFull * Activity * (item.Container?.HasTag("nuc_cask".ToIdentifier()) == true ? 0.1f : 1f);

    // In the tongs' jaws (in a hand or on the deck) it is where the jaws are.
    public Vector2 RadiationPosition => InTongs && item.Container!.body is { Enabled: true } ? item.WorldPosition : (item.GetRootInventoryOwner() ?? item).WorldPosition;

    bool InTongs => item.Container?.GetComponent<NucTongs>() != null;

    // Lying loose, or in tongs lying on the deck (dropped, or let go by someone who died holding them).
    bool OnDeck => item.ParentInventory == null || InTongs && item.Container!.ParentInventory == null;

    // Any activity above the canister's own natural level counts: from about 0.1 mSv/h at a metre it needs the tongs.
    public bool Fissioned => Spent > 0.001f || Activity > BaseActivity + 1e-5f;

    // A canister that has been in a running core never stacks, with fresh ones or with others like it.
    [HarmonyPatch(typeof(Inventory.ItemSlot), nameof(Inventory.ItemSlot.CanBePut), typeof(Item), typeof(bool))]
    static class NoHotStacks
    {
        static void Postfix(Inventory.ItemSlot __instance, Item item, ref bool __result)
        {
            if (__result && __instance.Items.Any(i => i != item) && item?.GetComponent<NucFuel>() != null &&
                (item.GetComponent<NucFuel>()!.Fissioned || __instance.Items.Any(i => i.GetComponent<NucFuel>() is { Fissioned: true }))) { __result = false; }
        }
    }

    float ignite, steam;

    static readonly Identifier SpentCanister = "nuc_fuel_spent".ToIdentifier();

    // One cask takes any fuel, but not too much at once (design/42): past 6 (LEU 1, HALEU and MOX 2, HEU and weapons-grade 4)
    // the canisters see each other. A criticality flash doses everyone near and makes the lot hot again.
    public const float CaskLimit = 6f;
    static readonly Dictionary<Item, double> flashed = [];
    static readonly HashSet<Item> warnedCasks = [];

    public static float Fissile(Item cask) => cask.OwnInventory?.AllItems.Sum(FissileOf) ?? 0f;

    public static float FissileOf(Item i) => i.Prefab.Identifier.Value switch
    {
        "nuc_fuel_leu" => 1f, "nuc_fuel_haleu" => 2f, "nuc_fuel_heu" or "nuc_wgu" => 4f, string id when id.Contains("mox") => 2f, _ => 0f,
    };

    static void Flash(Item cask)
    {
        foreach (Item gone in flashed.Keys.Where(c => c.Removed).ToList()) { flashed.Remove(gone); }
        flashed[cask] = Timing.TotalTime;
        foreach (var fuel in cask.OwnInventory!.AllItems.Select(i => i.GetComponent<NucFuel>()).OfType<NucFuel>())
        {
            fuel.Heat = 1f;
            fuel.Activity = Math.Max(fuel.Activity, 0.3f);
        }
        foreach (Character c in Character.CharacterList.Where(c => !c.IsDead))
        {
            float near = 1f - Vector2.Distance(c.WorldPosition, cask.WorldPosition) / 800f;
            if (near > 0f)
            {
                Radiation.Expose(c, 3000f * 3600f * near * near, 1f, uncapped: true);  // 3 Sv beside it
                Note.Show(c, "CRITICALITY FLASH! Spent Fuel Cask overloaded past fissile limit (6)!", true);
            }
        }
        if (cask.CurrentHull is Hull room) { Radiation.Contaminate(room, 50f); }
        if (cask.Submarine != null && Item.ItemList.Select(i => i.GetComponent<NucReactor>()).FirstOrDefault(r => r is { FullMode: true } && r.Item.Submarine == cask.Submarine) is NucReactor reactor)
        {
            reactor.Log("CRITICALITY FLASH IN SPENT FUEL CASK (OVERLOADED)");
        }
        if (cask.OwnInventory?.AllItems.FirstOrDefault(i => i.GetComponent<NucFuel>() != null) is Item emitter)
        {
            Net.Fx(emitter, 1);
        }
    }

    public void Fx(byte kind)
    {
        if (kind == 1) { FlashFx(); }
    }

    partial void FlashFx();

    public override void Update(float deltaTime, Camera cam)
    {
        item.DisallowSelling = item.Condition < item.MaxCondition && item.Prefab.Identifier != SpentCanister;
        if (item.Condition <= 0f && Reactor == null && item.Prefab.Identifier != SpentCanister && item.Prefab.Identifier.Value.StartsWith("nuc_fuel_") &&
            !Net.IsClient && ItemPrefab.FindByIdentifier(SpentCanister) is ItemPrefab spent)
        {
            float heat = Heat, activity = Activity, outT = OutTime;
            bool wasFouled = fouled;
            Item oldItem = item;
            NucReactor.Replace(item, spent, spent.Health, fresh =>
            {
                if (fresh.GetComponent<NucFuel>() is NucFuel f) { f.Heat = heat; f.Activity = activity; f.OutTime = outT; f.fouled = wasFouled; }
                foreach (var b in MetalFire.Blazes.Where(b => b.Source == oldItem)) { b.Source = fresh; }
            });
        }
        if (DecayPerMinute > 0f && !Net.IsClient) { item.Condition -= item.MaxCondition * DecayPerMinute / 100f * deltaTime / 60f; }
        if (Reactor is { FullMode: true }) { OutTime = 0f; fouled = false; return; }

        // Out of the core: xenon decays like the plant's (6.6 h and 9.1 h, ~90x faster).
        float iodineGone = Iodine * (1f - MathF.Pow(0.5f, deltaTime / 264f));
        Iodine -= iodineGone;
        Xenon = Xenon * MathF.Pow(0.5f, deltaTime / 360f) + iodineGone;

        // The cask is full of water: a hot canister is safe in 2-3 minutes, an HEU one later.
        if (InCask && caskHalfLife <= 0f) { caskHalfLife = Rand.Range(52f, 78f) * (item.Prefab.Identifier == "nuc_fuel_heu" ? 1.5f : 1f); }
        Heat *= MathF.Pow(0.5f, deltaTime / (InChamber ? ChamberHalfLife : InCask ? caskHalfLife : AirHalfLife));
        float floor = Math.Max(0.01f * Spent, BaseActivity);
        Activity = floor + (Activity - floor) * MathF.Pow(0.5f, deltaTime / ActivityHalfLife);
        if (Activity < floor) { Activity = floor; }
        if (Net.IsClient) { return; }
        Handle();
        if (InCask && item.Container is Item full && Fissile(full) > CaskLimit && Timing.TotalTime - flashed.GetValueOrDefault(full, -999) > 30) { Flash(full); }

        if (!Shielded && item.Container?.HasTag("nuc_wastebag".ToIdentifier()) != true && Spent > 0.01f && Hull.FindHull(RadiationPosition, item.CurrentHull) is Hull room)
        {
            Radiation.Contaminate(room, 0.0015f * Spent * deltaTime);
        }
        OutTime = Fissioned && Heat >= SafeHeat && !Shielded ? OutTime + deltaTime : 0f;
        if (OutTime == 0f) { fouled = false; }
        if (OutTime > 0f && (OutTime > 5f || OnDeck) && Hull.FindHull(RadiationPosition, item.CurrentHull) is Hull hotRoom)
        {
            if (!fouled)
            {
                fouled = true;
                Radiation.Contaminate(hotRoom, 150f * Heat);
                if (Mox) { Radiation.Dust(hotRoom, 5f * Heat); }
            }
            Radiation.Contaminate(hotRoom, 2f * Heat * deltaTime);
        }

        // Too hot for air for too long: the zirconium cladding catches fire. Only Class D powder puts that out. Held, a very
        // hot one lasts 15 s; a hot one lying loose on the deck gets 7 s.
        bool loose = OnDeck;
        ignite = !Shielded && Heat > (loose ? 0.5f : 0.9f) ? ignite + deltaTime : Math.Min(ignite, 0f);
        if (ignite > (loose ? 7f : 15f) && Hull.FindHull(RadiationPosition, item.CurrentHull) is Hull fireHull)
        {
            ignite = -60f;
            MetalFire.Start(fireHull, RadiationPosition, Heat, item);
        }

        // Hot fuel under water boils it at once: a few seconds of hissing, then a steam explosion that throws the fuel
        // through the room and the next ones and leaves the metal burning (design/45).
        steam = UnderWater ? steam + deltaTime : 0f;
        if (steam > 3f && Hull.FindHull(RadiationPosition, item.CurrentHull) is Hull wet)
        {
            steam = 0f;
            SteamBlast(wet);
        }

        // A hot canister in the cask cooks the cask.
        if (Heat > 0.4f && item.Container is Item cask && cask.HasTag("nuc_cask".ToIdentifier()))
        {
            float before = cask.Condition;
            cask.Condition -= (Heat - 0.4f) * 2f * deltaTime;
            if (before > 10f && cask.Condition <= 10f && warnedCasks.Add(cask))
            {
                foreach (Character c in Character.CharacterList.Where(c => !c.IsDead && c.Submarine == cask.Submarine && Vector2.Distance(c.WorldPosition, cask.WorldPosition) < 800f))
                {
                    Note.Show(c, "Spent Fuel Cask shielding failed! Repair with a wrench!", true);
                }
            }
            else if (cask.Condition > 20f) { warnedCasks.Remove(cask); }
        }
        // Too hot for air: the cladding fails and the canister leaks into the room.
        if (Leaking && GameMain.NetworkMember is not { IsClient: true } && Hull.FindHull(RadiationPosition, item.CurrentHull) is Hull hull)
        {
            Radiation.Contaminate(hull, (Heat - 0.5f) * 60f * deltaTime / 60f);
            if (Mox) { Radiation.Dust(hull, (Heat - 0.5f) * 2f * deltaTime / 60f); }
        }
    }

    // A used canister on a person goes into the empty tongs in their hand; without them it drops with a burnt hand, a scream
    // and a moment's stun. Bots leave used fuel alone. Fresh fuel is yours to carry: it never jumps into the tongs.
    void Handle()
    {
        if (Fissioned && !item.HasTag(Tags.IgnoredByAI)) { item.AddTag(Tags.IgnoredByAI); }
        if (!Fissioned || Shielded || InTongs || item.GetRootInventoryOwner() is not Character holder) { return; }
        Item? tongs = holder.HeldItems.FirstOrDefault(i => i.GetComponent<NucTongs>() is { Held: null });
        if (tongs?.OwnInventory?.TryPutItem(item, holder) == true) { return; }
        bool left = holder.Inventory.FindIndex(item) == holder.Inventory.FindLimbSlot(InvSlotType.LeftHand);
        item.Drop(holder);
        Limb? hand = holder.AnimController.GetLimb(left ? LimbType.LeftHand : LimbType.RightHand);
        holder.DamageLimb(hand?.WorldPosition ?? holder.WorldPosition, hand, [AfflictionPrefab.Burn.Instantiate(5f + 25f * Heat)], 1.5f, true, Vector2.Zero);
        NucTongs.Warn(holder);
    }

    // Called by the reactor every frame while the canister sits in its core or blanket.
    public void Irradiate(float power, float decayHeat, float deltaTime)
    {
        // Only a core that went over 1 % makes its canisters hot: a loaded core that never started leaves them clean.
        float now = Math.Min(1f, power + 10f * decayHeat);
        if (now < 0.01f) { now = 0f; }
        Heat = Math.Max(Heat * MathF.Pow(0.5f, deltaTime / CoreHalfLife), now);
        Activity = Math.Max(Activity * MathF.Pow(0.5f, deltaTime / ActivityHalfLife), now * Math.Max(0.2f, Spent));
    }

    public bool UnderWater => Heat > 0.5f && !Shielded && Hull.FindHull(RadiationPosition, item.CurrentHull) is Hull h &&
        h.WaterPercentage > 5f && RadiationPosition.Y < h.WorldSurface;

    // Any hot canister in water on this boat (checked once a second per boat): the advice and the PA warn before it goes.
    static readonly Dictionary<int, (double at, bool wet)> wetChecks = [];
    public static bool WetIn(Submarine? sub)
    {
        int key = sub?.ID ?? -1;
        if (wetChecks.TryGetValue(key, out var last) && Timing.TotalTime - last.at < 1 && Timing.TotalTime >= last.at) { return last.wet; }
        bool wet = Item.ItemList.Any(i => i.Submarine == sub && i.GetComponent<NucFuel>() is { UnderWater: true });
        wetChecks[key] = (Timing.TotalTime, wet);
        return wet;
    }

    void SteamBlast(Hull hull)
    {
        new Explosion(450f, 30f, 60f, 250f, 120f).Explode(RadiationPosition, item);
        Radiation.Contaminate(hull, 600f * Heat);
        foreach (Hull next in hull.GetConnectedHulls(false, 1)) { Radiation.Contaminate(next, 200f * Heat); }
        if (Mox) { Radiation.Dust(hull, 20f * Heat); }
        MetalFire.Start(hull, RadiationPosition, 1.5f, item);
        Heat = 0.45f;
    }

    public void Explode()
    {
        if (GameMain.NetworkMember is { IsClient: true }) { return; }
        new Explosion(250f, 10f, 80f, 120f, 80f, empStrength: 0.5f).Explode(RadiationPosition, item);
        Heat = 0f;
    }
}
