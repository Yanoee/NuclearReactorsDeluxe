using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using ReactorSim;

namespace NuclearReactorsDeluxe;

// design/48 B8: bots and used fuel. Used canisters are off limits to bots (NucFuel tags them) with two exceptions, both done
// with the tongs and ending in the cask:
// - the operator at the console changes a burnt-out canister by the book, without a scram: it fetches a fresh canister and
//   the tongs, sets MAINT, pulls the dead one into the tongs, loads the fresh one and carries the dead one to the cask.
//   No fresh fuel, no tongs or no cask with room: it says so and leaves the dead one in the core, where it does no harm;
// - a bot ordered to clean up, carrying tongs, casks loose used canisters once they have cooled.
public class NucBotRefuel : AIObjective
{
    public override Identifier Identifier { get; set; } = "nuc refuel".ToIdentifier();

    readonly NucReactor? reactor;  // null: a clean-up job
    Item dead;
    Item? cask, tongsUsed;
    bool done;
    AIObjectiveGetItem? getFuel, getTongs;
    AIObjectiveGoTo? goTo;

    public NucBotRefuel(Character bot, AIObjectiveManager manager, NucReactor? reactor, Item dead) : base(bot, manager, 1f)
    {
        this.reactor = reactor;
        this.dead = dead;
    }

    protected override bool CheckObjectiveState() => done;

    protected override float GetPriority() => Priority = AIObjectiveManager.LowestOrderPriority - 1;

    Item? Owned(Func<Item, bool> what) => character.Inventory.FindItem(what, recursive: true);

    bool Fresh(Item i) => i.HasTag("nuc_fuel".ToIdentifier()) && i.GetComponent<NucFuel>() is { Fissioned: false, Reactor: null } &&
        NucReactor.LicenceFor(i) <= reactor!.FuelLicence && reactor.HasMarginFor(i);

    static bool IsTongs(Item i) => i.GetComponent<NucTongs>() != null;
    static bool EmptyTongs(Item i) => i.GetComponent<NucTongs>() is { Held: null };

    void GiveUp(string why)
    {
        character.Speak(why, identifier: "nuc_refuel".ToIdentifier(), minDurationBetweenSimilar: 60f);
        if (reactor != null) { reactor.BotRefuelAt = Timing.TotalTime; }
        Abandon = true;
    }

    // Walk up to it; true once it is in reach.
    bool Reach(Item target, string fail)
    {
        if (character.CanInteractWith(target, out _, checkLinked: false)) { return true; }
        TryAddSubObjective(ref goTo, () => new AIObjectiveGoTo(target, character, objectiveManager, minimumCloseEnoughDistance: 50f),
            onAbandon: () => GiveUp(fail), onCompleted: () => RemoveSubObjective(ref goTo));
        return false;
    }

    // The empty tongs into a hand.
    Item? TongsInHand()
    {
        if (Owned(EmptyTongs) is not Item tongs) { GiveUp("My tongs are full."); return null; }
        if (!character.HeldItems.Contains(tongs)) { character.Inventory.TryPutItem(tongs, character, [InvSlotType.RightHand, InvSlotType.LeftHand]); }
        if (character.HeldItems.Contains(tongs)) { return tongs; }
        GiveUp("My hands are full.");
        return null;
    }

    protected override void Act(float deltaTime)
    {
        // NucFuel replaces a 0%-condition canister with nuc_fuel_spent as soon as it leaves the core: follow the replacement in the tongs.
        if (dead.Removed && tongsUsed is { Removed: false } && tongsUsed.GetComponent<NucTongs>()?.Held is Item replaced && !replaced.Removed)
        {
            dead = replaced;
        }
        if (dead.Removed || dead.Container is Item c && c.HasTag("nuc_cask".ToIdentifier())) { done = true; return; }
        if (dead.Container is not Item jaws || !IsTongs(jaws) || jaws.GetRootInventoryOwner() != character)
        {
            if (reactor == null) { PickUp(); } else { Swap(); }
            return;
        }

        // The used canister rides in the tongs to the cask.
        if (cask == null || cask.Removed || cask.Condition <= 10f || cask.OwnInventory?.CanBePut(dead) != true)
        {
            cask = NucReactor.CaskFor(dead, character.WorldPosition);
            RemoveSubObjective(ref goTo);
            if (cask == null) { GiveUp("The cask is full."); return; }
        }
        if (!Reach(cask, "I can't reach the cask.")) { return; }
        cask.OwnInventory.TryPutItem(dead, character);
        done = dead.Container == cask;
    }

    void Swap()
    {
        if (dead.Container != reactor!.Item || dead.Condition > 0f) { done = true; return; }
        if (Owned(Fresh) == null)
        {
            TryAddSubObjective(ref getFuel, () => new AIObjectiveGetItem(character, "nuc_fuel".ToIdentifier(), objectiveManager, equip: false)
            {
                ItemFilter = Fresh,
                GetItemPriority = i => NucReactor.FuelOf(i) == NucReactor.FuelOf(dead) ? 1f : 0.5f,
                AllowToFindDivingGear = false,
            }, onAbandon: () => GiveUp("We're out of fuel. The dead canister stays in the core."));
            return;
        }
        if (!GetTongs() || !Reach(reactor.Item, "I can't get back to the reactor.") || reactor.Plant is not Plant p) { return; }
        cask = NucReactor.CaskFor(dead, character.WorldPosition);
        if (cask == null) { GiveUp("No cask with room. The dead canister stays in the core."); return; }
        if (p.MaintLeft <= 0 && p.MaintCooldown > 0) { return; }  // wait for MAINT to come back
        Item fresh = Owned(Fresh)!;
        if (TongsInHand() is not Item tongs) { return; }
        if (p.MaintLeft <= 0)
        {
            p.MaintLeft = 30;
            reactor.Log($"MAINT ON BY {character.Name.ToUpperInvariant()}: 30 S");
        }
        int slot = reactor.Item.OwnInventory.FindIndex(dead);
        dead.Drop(character);
        reactor.Item.OwnInventory.TryPutItem(fresh, slot, false, false, character);
        tongsUsed = tongs;
        tongs.OwnInventory?.TryPutItem(dead, character);
        reactor.BotMaintOff = 2f;
        reactor.Log($"FUEL CHANGED BY {character.Name.ToUpperInvariant()}: DEAD CANISTER TO THE CASK");
    }

    void PickUp()
    {
        if (!Loose(dead)) { Abandon = true; return; }
        if (!GetTongs() || !Reach(dead.GetRootInventoryOwner() as Item ?? dead, "I can't reach that canister.")) { return; }
        if (TongsInHand() is Item tongs)
        {
            tongsUsed = tongs;
            tongs.OwnInventory?.TryPutItem(dead, character);
        }
    }

    bool GetTongs()
    {
        if (Owned(EmptyTongs) != null) { return true; }
        TryAddSubObjective(ref getTongs, () => new AIObjectiveGetItem(character, "nuc_tongs".ToIdentifier(), objectiveManager, equip: false)
        {
            ItemFilter = EmptyTongs,
            AllowToFindDivingGear = false,
        }, onAbandon: () => GiveUp("No empty fuel tongs. I'm not touching that canister."));
        return false;
    }

    // Used fuel left where it fouls the boat, cool enough to carry.
    static bool Loose(Item i) => i.GetComponent<NucFuel>() is { Fissioned: true, Shielded: false } f && f.Heat < NucFuel.SafeHeat &&
        i.GetRootInventoryOwner() is not Character;

    // The clean-up order: used canisters only for a bot with tongs, only when there's a cask with room, and never on its own.
    [HarmonyPatch(typeof(AIObjectiveCleanupItems), "IsValidTarget", [typeof(Item)])]
    static class CleanUpUsedFuel
    {
        static void Postfix(AIObjectiveCleanupItems __instance, Item target, ref bool __result)
        {
            if (target.GetComponent<NucFuel>() is not { Fissioned: true }) { return; }
            Character bot = __instance.character;
            bool started = __instance.Objectives.ContainsKey(target) && target.Container?.HasTag("nuc_cask".ToIdentifier()) != true;
            __result = started || __instance.objectiveManager.IsOrder(__instance) && Loose(target) &&
                bot.Inventory.FindItem(EmptyTongs, recursive: true) != null && NucReactor.CaskFor(target, bot.WorldPosition) != null;
        }
    }

    [HarmonyPatch(typeof(AIObjectiveCleanupItems), "ObjectiveConstructor")]
    static class CaskIt
    {
        static bool Prefix(AIObjectiveCleanupItems __instance, Item item, ref AIObjective __result)
        {
            if (item.GetComponent<NucFuel>() is not { Fissioned: true }) { return true; }
            __result = new NucBotRefuel(__instance.character, __instance.objectiveManager, null, item);
            return false;
        }
    }
}

// Cold-start / low-fuel / empty-diesel loader for an operator bot.
// Loads fresh licensed canisters (within rod margin) into a shut-down core until it covers the boat's output,
// or fetches a fresh diesel can for the emergency generator.
public class NucBotLoad : AIObjective
{
    public enum Job { Fuel, Diesel }

    public override Identifier Identifier { get; set; } = "nuc load".ToIdentifier();

    readonly NucReactor reactor;
    readonly Job job;
    bool done;
    AIObjectiveGetItem? getItem;
    AIObjectiveGoTo? goTo;

    public NucBotLoad(Character bot, AIObjectiveManager manager, NucReactor reactor, Job job) : base(bot, manager, 1f)
    {
        this.reactor = reactor;
        this.job = job;
    }

    protected override bool CheckObjectiveState() => done;

    protected override float GetPriority() => Priority = AIObjectiveManager.LowestOrderPriority - 1;

    Item? Owned(Func<Item, bool> what) => character.Inventory.FindItem(what, recursive: true);

    bool FreshFuel(Item i) => i.HasTag("nuc_fuel".ToIdentifier()) && i.Condition > 0f &&
        i.GetComponent<NucFuel>() is { Fissioned: false, Reactor: null } &&
        NucReactor.LicenceFor(i) <= reactor.FuelLicence && reactor.HasMarginFor(i);

    public static bool GoodDiesel(Item i, NucReactor reactor) =>
        i.Prefab.Identifier == "nuc_diesel" && i.Condition > 0f && i.Container != reactor.Item;

    void GiveUp(string why)
    {
        character.Speak(why, identifier: "nuc_load".ToIdentifier(), minDurationBetweenSimilar: 60f);
        reactor.BotLoadAt = Timing.TotalTime;
        Abandon = true;
    }

    bool Reach(Item target, string fail)
    {
        if (character.CanInteractWith(target, out _, checkLinked: false)) { return true; }
        TryAddSubObjective(ref goTo, () => new AIObjectiveGoTo(target, character, objectiveManager, minimumCloseEnoughDistance: 50f),
            onAbandon: () => GiveUp(fail), onCompleted: () => RemoveSubObjective(ref goTo));
        return false;
    }

    protected override void Act(float deltaTime)
    {
        if (reactor.Item.Removed) { done = true; return; }
        if (job == Job.Fuel)
        {
            if (!reactor.ShutDown || !reactor.WantsFuel) { done = true; return; }
            if (Owned(FreshFuel) is not Item fuel)
            {
                TryAddSubObjective(ref getItem, () => new AIObjectiveGetItem(character, "nuc_fuel".ToIdentifier(), objectiveManager, equip: false)
                {
                    ItemFilter = FreshFuel,
                    GetItemPriority = i => NucReactor.Specs[NucReactor.FuelOf(i)].KW / 5500f,
                    AllowToFindDivingGear = false,
                }, onAbandon: () => GiveUp(reactor.Rods().Any(r => r.Condition > 0f)
                    ? "No more compatible fuel canisters aboard."
                    : "No fresh fuel canisters aboard to start the reactor."));
                return;
            }
            if (!Reach(reactor.Item, "I can't get back to the reactor.")) { return; }
            int slot = reactor.FreeCoreSlot();
            if (slot < 0) { done = true; return; }
            if (reactor.Item.OwnInventory.TryPutItem(fuel, slot, false, false, character))
            {
                reactor.Log($"FUEL LOADED BY {character.Name.ToUpperInvariant()}: {fuel.Name.ToUpperInvariant()}");
                RemoveSubObjective(ref getItem);
            }
            else { GiveUp("Can't fit the fuel canister in the core."); }
            if (!reactor.WantsFuel) { done = true; }
            return;
        }

        // Job.Diesel
        if (reactor.GeneratorTanks.Any() || reactor.GeneratorSlotFree() < 0) { done = true; return; }
        if (Owned(i => GoodDiesel(i, reactor)) is not Item can)
        {
            TryAddSubObjective(ref getItem, () => new AIObjectiveGetItem(character, "nuc_diesel".ToIdentifier(), objectiveManager, equip: false)
            {
                ItemFilter = i => GoodDiesel(i, reactor),
                AllowToFindDivingGear = false,
            }, onAbandon: () => GiveUp("No full diesel cans aboard for the emergency generator."));
            return;
        }
        if (!Reach(reactor.Item, "I can't get back to the reactor.")) { return; }
        int gslot = reactor.GeneratorSlotFree();
        if (gslot < 0) { done = true; return; }
        if (reactor.Item.OwnInventory.GetItemAt(gslot) is Item empty && empty.Condition <= 0f)
        {
            empty.Drop(character);
        }
        if (reactor.Item.OwnInventory.TryPutItem(can, gslot, false, false, character))
        {
            reactor.Log($"DIESEL LOADED BY {character.Name.ToUpperInvariant()}");
            done = true;
        }
        else { GiveUp("Can't load the diesel can."); }
    }
}

// Bot reactor fault repair: fetches the right spare part, fits it (swapping out the broken part),
// puts the broken part away in the mechanic/reactor cabinet, and runs TEST to clear the fault.
// Also handles steam-leak faults (T7/T8) by shutting the valve, patching with a wrench, testing, and reopening.
public class NucBotRepair : AIObjective
{
    public override Identifier Identifier { get; set; } = "nuc repair".ToIdentifier();

    readonly NucReactor reactor;
    readonly string code;
    readonly string part;
    readonly bool isLeak;
    float workTimer, brokenWait;
    bool fitted, done;
    Item? brokenPart, cabinet;
    AIObjectiveGetItem? getItem;
    AIObjectiveGoTo? goTo;

    public NucBotRepair(Character bot, AIObjectiveManager manager, NucReactor reactor, string code) : base(bot, manager, 1f)
    {
        this.reactor = reactor;
        this.code = code;
        isLeak = NucReactor.AtPipe(code);
        part = NucReactor.Orders.TryGetValue(code, out var o) ? o.Part : "";
    }

    protected override bool CheckObjectiveState() => done;

    protected override float GetPriority() => Priority = AIObjectiveManager.LowestOrderPriority - 1;

    Item? Owned(Func<Item, bool> what) => character.Inventory.FindItem(what, recursive: true);

    bool IsSpare(Item i) => i.GetComponent<NucPart>()?.Part == part && i.Condition > 0f;
    bool IsBroken(Item i) => i.Prefab.Identifier == $"nuc_part_{part}_broken";
    static bool IsWrench(Item i) => i.Prefab.Identifier == "wrench" || i.HasTag("wrench".ToIdentifier());

    void GiveUp(string why)
    {
        character.Speak(why, identifier: "nuc_repair".ToIdentifier(), minDurationBetweenSimilar: 60f);
        reactor.BotRepairAt = Timing.TotalTime;
        Abandon = true;
    }

    bool Reach(Item target, string fail)
    {
        if (character.CanInteractWith(target, out _, checkLinked: false)) { return true; }
        TryAddSubObjective(ref goTo, () => new AIObjectiveGoTo(target, character, objectiveManager, minimumCloseEnoughDistance: 60f),
            onAbandon: () => GiveUp(fail), onCompleted: () => RemoveSubObjective(ref goTo));
        return false;
    }

    protected override void Act(float deltaTime)
    {
        if (reactor.Item.Removed || reactor.Plant is not Plant p) { done = true; return; }

        // Phase 2: after fitting a spare part, carry the removed broken part into the mechanic or reactor cabinet.
        if (fitted)
        {
            brokenPart ??= Owned(IsBroken);
            if (brokenPart == null)
            {
                if ((brokenWait += deltaTime) < 1.5f) { return; }  // wait for Entity.Spawner to deliver the broken part
                done = true;
                return;
            }
            if (brokenPart.Removed || brokenPart.GetRootInventoryOwner() != character)
            {
                done = true;
                return;
            }
            if (cabinet == null || cabinet.Removed || cabinet.OwnInventory?.CanBePut(brokenPart) != true)
            {
                Item? rCab = Item.ItemList.FirstOrDefault(i => i.Submarine == reactor.Item.Submarine && i.HasTag("reactorcab".ToIdentifier()) && i.OwnInventory != null);
                Item? mCab = NucReactor.MechanicCabinet(reactor.Item.Submarine!, rCab);
                cabinet = (mCab?.OwnInventory?.CanBePut(brokenPart) == true ? mCab : null)
                    ?? (rCab?.OwnInventory?.CanBePut(brokenPart) == true ? rCab : null);
                RemoveSubObjective(ref goTo);
                if (cabinet == null)
                {
                    brokenPart.Drop(character);
                    done = true;
                    return;
                }
            }
            if (!Reach(cabinet, "I can't reach the cabinet for the broken part.")) { return; }
            cabinet.OwnInventory.TryPutItem(brokenPart, character);
            done = true;
            return;
        }

        // Fault already cleared by someone else.
        var entry = reactor.FaultList.FirstOrDefault(f => f.Code == code);
        if (entry.Code == null || entry.State != 'I') { done = true; return; }

        if (isLeak)
        {
            if (Owned(IsWrench) is not Item wrench)
            {
                TryAddSubObjective(ref getItem, () => new AIObjectiveGetItem(character, "wrench".ToIdentifier(), objectiveManager, equip: true)
                {
                    ItemFilter = IsWrench,
                    AllowToFindDivingGear = false,
                }, onAbandon: () => GiveUp($"Need a wrench to patch steam leak {code}."));
                return;
            }
            if (!Reach(reactor.Item, "I can't reach the turbine.")) { return; }
            if (!character.HeldItems.Contains(wrench)) { character.Inventory.TryPutItem(wrench, character, [InvSlotType.RightHand, InvSlotType.LeftHand]); }
            int section = code == "T7" ? 1 : 2;
            if (section == 1 && !p.InletShut) { p.InletShut = true; reactor.Log($"MAIN STEAM STOP VALVE SHUT BY {character.Name.ToUpperInvariant()}"); }
            else if (section == 2 && !p.CrossoverShut) { p.CrossoverShut = true; reactor.Log($"CROSSOVER VALVE SHUT BY {character.Name.ToUpperInvariant()}"); }
            if ((workTimer += deltaTime) < 3f) { return; }
            reactor.PatchLeak(character, section);
            reactor.TestSystem('T');
            if (section == 1) { p.InletShut = false; } else { p.CrossoverShut = false; }
            reactor.Log($"{NucReactor.ValveNames[section - 1]} OPENED BY {character.Name.ToUpperInvariant()}");
            character.Speak($"Steam leak {code} patched and valve back open.", identifier: "nuc_repair_done".ToIdentifier(), minDurationBetweenSimilar: 20f);
            done = true;
            return;
        }

        // Spare-part fault: fetch the spare part, fit it at the reactor, test, then stow the broken part.
        if (part.Length == 0) { done = true; return; }
        if (Owned(IsSpare) == null)
        {
            string partName = NucReactor.PartNames.GetValueOrDefault(part, part);
            TryAddSubObjective(ref getItem, () => new AIObjectiveGetItem(character, $"nuc_part_{part}".ToIdentifier(), objectiveManager, equip: false)
            {
                ItemFilter = IsSpare,
                AllowToFindDivingGear = false,
            }, onAbandon: () => GiveUp($"No {partName} aboard for reactor fault {code}."));
            return;
        }
        if (!Reach(reactor.Item, "I can't reach the reactor to fit the part.")) { return; }
        if ((workTimer += deltaTime) < 4f) { return; }
        reactor.FitPart(character, code, ok: true);
        reactor.TestSystem(code[0]);
        character.Speak($"Reactor fault {code} fixed and back in service. Putting the broken part in the cabinet.", identifier: "nuc_repair_done".ToIdentifier(), minDurationBetweenSimilar: 20f);
        fitted = true;
    }

    // Intercept vanilla repair bots targeting our reactor when an identified part or steam-leak fault is open.
    [HarmonyPatch(typeof(AIObjectiveRepairItem), "Act")]
    static class BotRepairReactorFault
    {
        static bool Prefix(AIObjectiveRepairItem __instance, Item ___item)
        {
            if (Net.IsClient || ___item?.GetComponent<NucReactor>() is not { FullMode: true, Wrecked: false } reactor) { return true; }
            if (__instance.SubObjectives.Any(o => o is NucBotRepair)) { return false; }
            if (Timing.TotalTime - reactor.BotRepairAt <= 60) { return true; }
            var job = reactor.FaultList.FirstOrDefault(f => f.State == 'I' && (NucReactor.NeedsPart(f.Code) || NucReactor.AtPipe(f.Code)));
            if (job.Code == null) { return true; }
            __instance.AddSubObjective(new NucBotRepair(__instance.character, __instance.objectiveManager, reactor, job.Code));
            return false;
        }
    }
}
