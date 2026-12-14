using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NuclearReactorsDeluxe;

// Handheld survey radiometer (design/14): a needle meter in roentgen per hour with six ranges. 1 R/h counts as 10 mSv/h.
// It reads what the holder stands in: gamma, the room's contamination and what they carry on themselves.
public partial class NucGeiger : ItemComponent
{
    public static readonly (string Name, float FullScale)[] Ranges =
        [("x0.1", 0.5f), ("x1", 5f), ("x10", 50f), ("x100", 500f), ("x1000", 5000f), ("200 R", 200000f)];  // full scale in mR/h

    [Serialize(1, IsPropertySaveable.Yes)]
    public int Range { get; set; }

    public float MilliRoentgen { get; private set; }
    public float CheckTimer;
    float timer;

    public NucGeiger(Item item, ContentXElement element) : base(item, element)
    {
        IsActive = true;
        InitProjSpecific();
    }

    partial void InitProjSpecific();

    public Item? Battery => item.OwnInventory?.AllItems.FirstOrDefault(i => i.HasTag("mobilebattery".ToIdentifier()) && i.Condition > 0f);

    public bool Over => MilliRoentgen > Ranges[Range].FullScale;

    public override void Update(float deltaTime, Camera cam)
    {
        CheckTimer -= deltaTime;
        if ((timer -= deltaTime) > 0f) { return; }
        timer = 0.25f;
        Range = Math.Clamp(Range, 0, Ranges.Length - 1);
        Character? holder = item.ParentInventory?.Owner as Character;
        Vector2 at = holder?.WorldPosition ?? item.WorldPosition;
        // Aimed, it reads at the probe's end, held out towards the cursor.
        if (holder != null && holder.IsKeyDown(InputType.Aim) && holder.HeldItems.Contains(item))
        {
            Vector2 to = holder.CursorWorldPosition - at;
            if (to.LengthSquared() > 1f) { at += Vector2.Normalize(to) * Math.Min(to.Length(), 90f); }
        }
        float mSv = Radiation.AmbientAt(at, holder?.CurrentHull ?? item.CurrentHull) + (holder == null ? 0f : Radiation.Carried(holder) + Radiation.OnSuit(holder));
        MilliRoentgen = Battery == null ? 0f : mSv * 100f;
    }
}

// Fuel tongs (design/43): a used canister only leaves the core, the cask or the cooling chamber in their jaws. Loaded, the inner
// rod slides out to full reach in half a second and the arm holds them out in front; empty, they're carried short. The canister
// hangs drawn in the jaws (its glow stays on); the plugin draws the rod and the jaws (NucGearClient).
public partial class NucTongs : ItemComponent, INucActor
{
    public const float Mouth = 76f, Reach = 110f;  // sprite px: where the outer tube ends, and how far the rod slides out
    public float Extend { get; private set; }

    static readonly HashSet<Character> warned = [];

    public NucTongs(Item item, ContentXElement element) : base(item, element) { IsActive = true; }

    public Item? Held => item.OwnInventory?.AllItems.FirstOrDefault();

    public override void Update(float deltaTime, Camera cam)
    {
        Extend = Math.Clamp(Extend + (Held != null ? 2f : -2f) * deltaTime, 0f, 1f);
        float ease = Extend * Extend * (3f - 2f * Extend);
        if (item.GetComponent<ItemContainer>() is ItemContainer jaws) { jaws.ItemPos = new Vector2(Mouth + 18f + Reach * ease, 0f); }
        if (item.GetComponent<Holdable>() is Holdable hold) { hold.HoldPos = Vector2.Lerp(new Vector2(25f, -20f), new Vector2(55f, 0f), ease); }

        // With used fuel in the jaws bots leave them be, and they only ride in a hand: picked up or pocketed, they go to a
        // free hand, and fall out only when both hands are full.
        bool used = Held?.GetComponent<NucFuel>() is { Fissioned: true };
        item.DontCleanUp = used;
        if (used && !Net.IsClient && item.ParentInventory is CharacterInventory { Owner: Character c } && !c.HeldItems.Contains(item) &&
            !c.Inventory.TryPutItem(item, c, [InvSlotType.RightHand, InvSlotType.LeftHand]))
        {
            item.Drop(c);
        }
    }

    public static void Warn(Character who)
    {
        warned.RemoveWhere(c => c.Removed);
        if (warned.Add(who)) { Note.Show(who, "Too hot to hold. Use the fuel tongs.", true); }
    }

    public void Act(Character who, byte action, float value)
    {
        if (action != 0 || Net.IsClient || Held is not Item canister) { return; }
        if (Entity.FindEntityByID((ushort)value) is not Item target ||
            !(target.HasTag("nuc_cask".ToIdentifier()) || target.HasTag("nuc_coolchamber".ToIdentifier())) ||
            target.OwnInventory == null || Vector2.Distance(who.WorldPosition, target.WorldPosition) > 350f) { return; }
        target.OwnInventory.TryPutItem(canister, who);
    }

    // Clicking a cask or cooling chamber while holding tongs with a used/hot canister puts it straight in without dropping the tongs.
    [HarmonyLib.HarmonyPatch(typeof(Item), nameof(Item.TryInteract))]
    static class TongsIntoCask
    {
        static bool Prefix(Item __instance, Character user, ref bool __result)
        {
            if (user == null || !(__instance.HasTag("nuc_cask".ToIdentifier()) || __instance.HasTag("nuc_coolchamber".ToIdentifier())) || __instance.OwnInventory == null) { return true; }
            NucTongs? tongs = user.HeldItems.Select(i => i.GetComponent<NucTongs>()).FirstOrDefault(t => t?.Held != null);
            if (tongs?.Held is not Item canister || !__instance.OwnInventory.CanBePut(canister)) { return true; }
            if (Net.IsClient)
            {
                if (__instance.OwnInventory.CanBePut(canister))
                {
                    Net.Act(tongs.Item, 0, __instance.ID);
                    Note.Show(user, $"Placed {canister.Name} into {__instance.Name}.");
                    __result = true;
                }
                else
                {
                    Note.Show(user, $"{__instance.Name} is full.", true);
                    __result = false;
                }
                return false;
            }
            if (__instance.OwnInventory.TryPutItem(canister, user))
            {
                __result = true;
                Note.Show(user, $"Placed {canister.Name} into {__instance.Name}.");
                return false;
            }
            Note.Show(user, $"{__instance.Name} is full.", true);
            __result = false;
            return false;
        }
    }
}

// Decon booth (design/14, 15, 25): a walk-in shower you hang anywhere. Step in wearing a hazmat suit and it washes you on its
// own; without a suit, Use it. An 8 second wash takes 95 % of the dust off skin and suit, cools off the heavy suit's heat and
// washes the floor under it. The dirty water goes into the soap canister, which then leaks a little where it stands.
// Each wash takes a tenth of the canister. The monitor on its post lights green or red for whoever stands inside.
public partial class NucDecon : ItemComponent, INucActor, INucFx
{
    const float WashTime = 8f, Clean = 0.05f;

    // Read by the light's and the lamps' conditionals.
    [Serialize(false, IsPropertySaveable.No)]
    public bool Washing { get; set; }

    // 0 nobody inside, 1 clean, 2 still contaminated.
    [Serialize(0, IsPropertySaveable.No)]
    public int Frisk { get; set; }

    float washLeft;

    public float WashProgress => washLeft > 0f ? Math.Clamp(1f - washLeft / WashTime, 0f, 1f) : 0f;
    public float WashSecondsLeft => Math.Max(0f, washLeft);

    public NucDecon(Item item, ContentXElement element) : base(item, element)
    {
        IsActive = true;
        InitProjSpecific();
    }

    partial void InitProjSpecific();

    public Item? Soap => item.OwnInventory?.AllItems.FirstOrDefault(i => i.Condition > 0f);

    public int WashesLeft => Soap is Item soap ? (int)MathF.Ceiling(soap.Condition / soap.MaxCondition * 10f - 0.01f) : 0;

    public float SoapPercent => Soap is Item soap ? Math.Clamp(soap.Condition / soap.MaxCondition, 0f, 1f) : 0f;

    public override bool Select(Character character) => true;

    public void TriggerWash(Character? character)
    {
        if (washLeft <= 0f && Soap == null)
        {
            if (character != null) { Say(character, "nuc.decon.nosoap"); }
        }
        else if (Net.IsClient) { Net.Act(item, 0); }
        else { StartWash(); }
    }

    public void Act(Character who, byte action, float value)
    {
        if (action == 0) { StartWash(); }
    }

    void StartWash()
    {
        if (washLeft > 0f || Net.IsClient || Soap is not Item soap) { return; }  // the server runs the wash and tells everyone
        soap.Condition -= soap.MaxCondition * 0.1f;
        Net.Fx(item, 0);
    }

    public void Fx(byte kind)
    {
        washLeft = WashTime;
        WashStarted();
    }

    // Inside the booth: between its posts, from its top down to the floor of the room.
    public IEnumerable<Character> Under()
    {
        Rectangle r = item.WorldRect;
        float floor = item.CurrentHull is Hull hull ? hull.WorldRect.Y - hull.WorldRect.Height : r.Y - r.Height;
        return Character.CharacterList.Where(c => !c.Removed && !c.IsDead &&
            Math.Abs(c.WorldPosition.X - item.WorldPosition.X) < r.Width * 0.45f && c.WorldPosition.Y < r.Y && c.WorldPosition.Y > floor - 10f);
    }

    public override void Update(float deltaTime, Camera cam)
    {
        var inside = item.ParentInventory == null ? Under().ToList() : [];
        Frisk = inside.Count == 0 ? 0 : inside.Any(c => Radiation.Carried(c) + Radiation.OnSuit(c) > Clean) ? 2 : 1;
        Washing = washLeft > 0f;
        Hint();
        // Someone in a hazmat suit and still dirty walks in: the water comes on by itself.
        if (!Washing && Frisk == 2 && inside.Any(c => Radiation.Suit(c) != null)) { StartWash(); }
        if (!Washing) { return; }
        washLeft -= deltaTime;
        Water(deltaTime);
        if (Net.IsClient) { return; }
        float keep = MathF.Pow(0.05f, deltaTime / WashTime), washed = 0f;
        foreach (Character c in inside)
        {
            washed += Radiation.Carried(c) * (1f - keep) + Radiation.OnSuit(c) * (1f - keep);
            Radiation.Wash(c, Radiation.Carried(c) * (1f - keep));
            Radiation.WashSuit(c, keep);
            c.CharacterHealth.ReduceAfflictionOnAllLimbs("nuc_heatstress".ToIdentifier(), 4f * deltaTime);
        }
        if (item.CurrentHull is Hull room && Radiation.Contamination.TryGetValue(room, out float dirt))
        {
            float off = dirt * (1f - MathF.Pow(0.5f, deltaTime / WashTime)) * 0.5f;  // about a third of the room's dust per wash
            Radiation.Contamination[room] = dirt - off;
            washed += off;
        }
        if (Soap is Item soap && washed > 0f) { Radiation.SuitDirt[soap] = Radiation.SuitDirt.GetValueOrDefault(soap) + washed * 0.2f; }
    }

    partial void Say(Character character, string text);
    partial void Hint();
    partial void WashStarted();
    partial void Water(float deltaTime);
}

// Decon sprayer (design/15): a lance on a hose from a backpack, laid out like the M2's tank group: two soap tanks and,
// between them, an air bottle whose regulator keeps the pressure steady until the bottle is empty. No pumping.
// Wear the pack (bag slot), hold the lance, aim and use. It washes the room at the nozzle and anyone standing in the spray.
public partial class NucSprayer : ItemComponent
{
    const float Reach = 320f;

    public NucSprayer(Item item, ContentXElement element) : base(item, element) { IsActive = true; }

    public static Item? Pack(Character? c) => c?.Inventory?.AllItems.FirstOrDefault(i => i.HasTag("nuc_sprayerpack".ToIdentifier()) && c.HasEquippedItem(i));

    public static Item? Soap(Item? pack) => pack?.OwnInventory?.AllItems.FirstOrDefault(i => i.HasTag("nuc_soap".ToIdentifier()) && i.Condition > 0f);

    public static Item? Air(Item? pack) => pack?.OwnInventory?.AllItems.FirstOrDefault(i => i.HasTag("oxygensource".ToIdentifier()) && i.Condition > 0f);

    public override bool Use(float deltaTime, Character? character = null)
    {
        if (character == null) { return false; }
        Item? pack = Pack(character), soap = Soap(pack), air = Air(pack);
        Vector2 dir = character.CursorWorldPosition - item.WorldPosition;
        dir = dir.LengthSquared() > 1f ? Vector2.Normalize(dir) : Vector2.UnitX;
        Vector2 nozzle = item.WorldPosition + dir * 60f;
        bool flowing = soap != null && air != null;
        Sprayed(nozzle, dir, flowing, deltaTime);
        if (!flowing || Net.IsClient) { return flowing; }

        soap!.Condition -= soap.MaxCondition * 0.015f * deltaTime;  // a full tank sprays about a minute
        air!.Condition -= air.MaxCondition * 0.01f * deltaTime;     // a full bottle pushes 100 s
        Hull? hull = Hull.FindHull(nozzle + dir * Reach * 0.6f, character.CurrentHull) ?? character.CurrentHull;
        if (hull != null && Radiation.Contamination.TryGetValue(hull, out float c))
        {
            float next = c * MathF.Pow(0.55f, deltaTime) - 0.15f * deltaTime;
            if (next < 0.04f) { Radiation.Contamination.Remove(hull); }
            else { Radiation.Contamination[hull] = next; }
        }
        if (hull != null && Radiation.Alpha.TryGetValue(hull, out float a))
        {
            float next = a * MathF.Pow(0.55f, deltaTime) - 0.05f * deltaTime;
            if (next < 0.01f) { Radiation.Alpha.Remove(hull); }
            else { Radiation.Alpha[hull] = next; }
        }
        foreach (Character other in Character.CharacterList)
        {
            if (other == character || other.Removed) { continue; }
            Vector2 to = other.WorldPosition - nozzle;
            float along = Vector2.Dot(to, dir);
            if (along > 0f && along < Reach && Math.Abs(dir.X * to.Y - dir.Y * to.X) < 70f) 
            {
                Radiation.Wash(other, Radiation.Carried(other) * Math.Min(1f, 0.6f * deltaTime));
                Radiation.WashSuit(other, Math.Max(0f, 1f - 0.6f * deltaTime));
            }
        }
        return true;
    }

    partial void Sprayed(Vector2 nozzle, Vector2 dir, bool flowing, float deltaTime);
}

// Class D extinguisher (design/15): salt powder for burning metal. Its RepairTool knocks down ordinary flames (weaker than
// a normal extinguisher); this part crusts over burning metal along the stream, which nothing else can put out.
public partial class NucPowder : ItemComponent
{
    const float Reach = 420f;

    public NucPowder(Item item, ContentXElement element) : base(item, element) { }

    public override bool Use(float deltaTime, Character? character = null)
    {
        if (character == null || !character.IsKeyDown(InputType.Aim) || item.Condition <= 0f || Net.IsClient) { return false; }
        Vector2 dir = character.CursorWorldPosition - item.WorldPosition;
        dir = dir.LengthSquared() > 1f ? Vector2.Normalize(dir) : Vector2.UnitX;
        foreach (var blaze in MetalFire.Blazes)
        {
            Vector2 to = blaze.WorldPosition - item.WorldPosition;
            float along = Vector2.Dot(to, dir);
            if (along > -40f && along < Reach && Math.Abs(dir.X * to.Y - dir.Y * to.X) < 110f) { blaze.Fuel -= 0.15f * deltaTime; }
        }
        return true;
    }
}

// Spent fuel cooling chamber (design/14): a lead-lined pool on the wall. The canisters cool themselves (NucFuel);
// this only drives the lamps: amber while anything inside is still too hot to pull, green when all of it is safe.
public partial class NucCoolChamber : ItemComponent
{
    [Serialize(false, IsPropertySaveable.No)]
    public bool Hot { get; set; }

    [Serialize(false, IsPropertySaveable.No)]
    public bool Safe { get; set; }

    public NucCoolChamber(Item item, ContentXElement element) : base(item, element) { IsActive = true; }

    public IEnumerable<NucFuel> Canisters => item.OwnInventory?.AllItems.Select(i => i.GetComponent<NucFuel>()).OfType<NucFuel>() ?? [];

    public override void Update(float deltaTime, Camera cam)
    {
        Hot = Canisters.Any(f => f.Heat >= NucFuel.SafeHeat);
        Safe = !Hot && Canisters.Any();
    }
}

// Hazmat suit locker and the bottle shelf under it (design/44): each tops up the yellow bottles in it, the locker the one in
// the suit. No wiring needed.
public partial class NucSuitLocker : ItemComponent
{
    public NucSuitLocker(Item item, ContentXElement element) : base(item, element) { IsActive = true; }

    public override void Update(float deltaTime, Camera cam)
    {
        if (Net.IsClient) { return; }
        foreach (Item tank in item.ContainedItems.Concat(item.ContainedItems.SelectMany(i => i.ContainedItems)))
        {
            if (tank.HasTag("nuc_oxygentank".ToIdentifier()) && tank.Condition < tank.MaxCondition) { tank.Condition += 2f * deltaTime; }
        }
    }
}

// Soap spray bottle (design/44): the middle step between wipes and the lance. Each squirt takes half the dust off skin and
// suit of whoever you're looking at, or yourself; five squirts to a bottle.
public partial class NucSprayBottle : ItemComponent, INucFx
{
    double next;

    public NucSprayBottle(Item item, ContentXElement element) : base(item, element) { }

    public override bool Use(float deltaTime, Character? character = null)
    {
        if (character == null || item.Condition <= 0f || Timing.TotalTime < next) { return false; }
        next = Timing.TotalTime + 1.5;
        Character target = character.FocusedCharacter ?? character;
        if (Net.IsClient) { return true; }
        Net.Fx(item, 0);
        Radiation.Wash(target, Radiation.Carried(target) * 0.5f);
        Radiation.WashSuit(target, 0.5f);
        item.Condition -= item.MaxCondition * 0.2f;
        return true;
    }

    public void Fx(byte kind) => Squirt(item.GetRootInventoryOwner() as Character);

    partial void Squirt(Character? target);
}

// A used decon wipe (design/54 G3): the dust it took off sits on it. Lying about or in a pocket it dirties the room a little;
// a waste bag or the cask keeps it. The deconstructor gets rid of it.
public partial class NucWaste : ItemComponent
{
    public NucWaste(Item item, ContentXElement element) : base(item, element) { IsActive = true; }

    public override void Update(float deltaTime, Camera cam)
    {
        if (Net.IsClient || item.FindParentInventory(i => i.Owner is Item bag && (bag.HasTag("nuc_wastebag".ToIdentifier()) || bag.HasTag("nuc_cask".ToIdentifier()))) != null) { return; }
        if (Hull.FindHull((item.GetRootInventoryOwner() ?? item).WorldPosition, item.CurrentHull) is Hull hull) { Radiation.Contaminate(hull, 0.0002f * deltaTime); }
    }
}
