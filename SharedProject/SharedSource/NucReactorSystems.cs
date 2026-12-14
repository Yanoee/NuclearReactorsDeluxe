using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;
using ReactorSim;

namespace NuclearReactorsDeluxe;

// Everything around the core (design/13): the cabinet kit, power for the plant's own pumps, the emergency generator,
// the sea flood valve and the wrecked/limp states, faults, the breeder blanket, fire suppression and Circle William.
public partial class NucReactor
{
    // The reactor's slots: 4 fuel, then the generator's diesel cans, the suppression agent cylinders, the breeder blanket.
    public const int FuelSlots = 4, GeneratorSlot = 4, AgentSlot = 7, BlanketSlot = 9, HeavyWaterSlot = 11;

    [Serialize(false, IsPropertySaveable.Yes)]
    public bool KitGiven { get; set; }

    // The reactor cabinet laid out once per layout (design/59): also for saves whose kit came before it. 2: only the kit stays.
    [Serialize(0, IsPropertySaveable.Yes)]
    public int CabinetLayout { get; set; }
    const int Layout = 2;

    // Melted or flooded: no power until engineers rebuild it (limp mode, 20 %) or an outpost repairs it.
    [Serialize(false, IsPropertySaveable.Yes)]
    public bool Wrecked { get; set; }

    [Serialize(false, IsPropertySaveable.Yes)]
    public bool LimpMode { get; set; }

    [Serialize(false, IsPropertySaveable.Yes)]
    public bool GeneratorRunning { get; set; }

    // The breaker from the sub's grid to the plant's own machines. Shut, a cold plant borrows the sub's batteries; open, it
    // runs its pumps on the emergency generator. A new boat starts with it open (design/49: dark until the generator runs).
    // It opens by itself once the turbine carries the plant and shuts again by itself when the turbine drops out, if the
    // batteries have charge.
    [Serialize(true, IsPropertySaveable.Yes)]
    public bool ShipPower { get; set; }
    bool turbineCarrying;

    // Every vent in the boat shut: nothing spreads through the ducts, and no fresh air either.
    [Serialize(false, IsPropertySaveable.Yes)]
    public bool CircleWilliam { get; set; }

    [Serialize(true, IsPropertySaveable.Yes)]
    public bool SuppressionArmed { get; set; }

    [Serialize("", IsPropertySaveable.Yes)]
    public string Faults { get; set; } = "";

    // For the light conditionals: 0 no fuel, 1 fuel in (faint glow), 2 at power.
    [Serialize(0, IsPropertySaveable.No)]
    public int GlowLevel { get; set; }

    public int Regulator { get; private set; }
    public int Breeder { get; private set; }
    [Serialize(0, IsPropertySaveable.No)]  // read by the second generator overlay's conditional
    public int GeneratorLevel { get; set; }
    public int AutoStart { get; private set; }  // design/49: the automatic generator start module
    public string PowerSource { get; private set; } = "TURBINE";
    public float SuppressionCountdown { get; private set; } = -1f;
    public bool HasRegulator => Regulator > 0;
    // What the crew gets in here: chest height, a metre off the reactor's side.
    public float RoomRate
    {
        get
        {
            float floor = item.CurrentHull is Hull h ? h.WorldRect.Y - h.WorldRect.Height : item.WorldRect.Y - item.WorldRect.Height;
            return Radiation.AmbientAt(new Vector2(item.WorldRect.Right + 100f, floor + 90f), item.CurrentHull);
        }
    }

    float fireTime, faultRoll, inertLeft;
    List<Vent>? vents;

    public IEnumerable<Item> Slots(int first, int count)
    {
        for (int i = first; i < first + count && item.OwnInventory != null && i < item.OwnInventory.Capacity; i++)
        {
            if (item.OwnInventory.GetItemAt(i) is Item contained) { yield return contained; }
        }
    }

    void UpdateSystems(Plant p, float deltaTime)
    {
        GiveKit(deltaTime);
        ClassDOnTheWall();
        PowerPlantMachines(p, deltaTime);
        UpdateDamage(p, deltaTime);
        UpdateFaults(p, deltaTime);
        UpdateBlanket(p, deltaTime);
        UpdateWater(p, deltaTime);
        UpdateHeavyWater(p, deltaTime);
        UpdateCleanup(p, deltaTime);
        UpdateSuppression(deltaTime);
        Scald(p, deltaTime);
        if (CircleWilliam)
        {
            vents ??= Item.ItemList.Where(i => i.Submarine == item.Submarine).Select(i => i.GetComponent<Vent>()).OfType<Vent>().ToList();
            foreach (Vent vent in vents) { vent.OxygenFlowBlockedTime = 1f; }
        }
        GlowLevel = Rods().Count == 0 ? 0 : p.Power > 0.3 ? 2 : 1;
        foreach (Item rod in Rods()) { rod.GetComponent<NucFuel>()?.Irradiate((float)p.Power, (float)p.DecayHeat.Sum(), deltaTime); }
    }

    // A steam leak's jet scalds whatever stands in it: the nearer the leak, the worse (design/33).
    float scaldTimer;

    void Scald(Plant p, float deltaTime)
    {
        if (Net.IsClient || !p.SteamLeaking || (scaldTimer -= deltaTime) > 0f) { return; }
        scaldTimer = 0.25f;
        Vector2 from = Spot(LeakPoints, p.SteamLeak - 1, out Vector2 dir);
        float reach = 260f * item.Scale * (float)Math.Clamp(p.SteamPressure / 6.5, 0.3, 1.2);
        foreach (Character c in Character.CharacterList)
        {
            if (c.IsDead || c.Submarine != item.Submarine || Vector2.Distance(c.WorldPosition, from) > reach + 150f) { continue; }
            foreach (Limb limb in c.AnimController.Limbs)
            {
                Vector2 d = limb.WorldPosition - from;
                float along = Vector2.Dot(d, dir);
                if (along < 0f || along > reach || (d - dir * along).Length() > 20f + along * 0.3f) { continue; }
                c.CharacterHealth.ApplyAffliction(limb, AfflictionPrefab.Burn.Instantiate(3f * 0.25f * (1f - 0.6f * along / reach)));
            }
        }
    }

    // What each cabinet ends up holding. No mechanic's cabinet: the parts go in the reactor cabinet. "nobracket": the Class D
    // goes in the reactor cabinet only when the reactor room has no extinguisher bracket to hang it on.
    public static readonly (string id, int amount, string cabinet)[] Kit =
    [
        ("nuc_pda", 1, "reactorcab"), ("nuc_geiger", 1, "reactorcab"), ("nuc_fuel_leu", 2, "reactorcab"), ("nuc_tongs", 1, "reactorcab"),
        ("nuc_dustmask", 4, "reactorcab"), ("nuc_wastebag", 2, "reactorcab"), ("nuc_classd", 1, "nobracket"),
        ("nuc_part_bearing", 1, "engcab"), ("nuc_part_impeller", 1, "engcab"), ("nuc_part_servo", 1, "engcab"), ("nuc_part_sealant", 1, "engcab"),
        ("nuc_part_descaler", 1, "engcab"), ("nuc_part_sensorhead", 1, "engcab"),
        ("antirad", 3, "medcab"), ("nuc_ki", 3, "medcab"), ("nuc_pblue", 3, "medcab"), ("nuc_zndtpa", 3, "medcab"), ("nuc_wipes", 2, "medcab"),
    ];

    // ---- Cabinet kit: once per sub, the first time the plant runs in a round (design/44) ----
    float kitTimer;

    void GiveKit(float deltaTime)
    {
        if (Net.IsClient || Entity.Spawner == null || item.Submarine?.Info.Type != SubmarineType.Player || KitGiven && CabinetLayout >= Layout && lockerChecked && bridgeChecked) { return; }
        if ((kitTimer -= deltaTime) > 0f) { return; }  // looking through every item is for once a second, not every frame
        kitTimer = 1f;
        Item? Cabinet(string tag) => Item.ItemList.FirstOrDefault(i => i.Submarine == item.Submarine && i.HasTag(tag.ToIdentifier()) && i.OwnInventory != null);
        Item? reactorCab = Cabinet("reactorcab"), medCab = Cabinet("medcab"), engCab = MechanicCabinet(item.Submarine, reactorCab);
        PlaceSuitLocker(reactorCab);
        RemoveBridgePanel();
        if (KitGiven)
        {
            // A second after the kit: what was spawned is in by now.
            if (CabinetLayout < Layout && reactorCab != null) { SortCabinet(reactorCab, engCab, HasBracket(item)); }
            CabinetLayout = Layout;
            return;
        }
        // Wait until the sub's vanilla rods have all become ours: a rod being swapped still spawns its canister, so trimming
        // before that would count the canisters and then get them all anyway.
        if (swapping.Count > 0 || Item.ItemList.Any(i => i.Submarine == item.Submarine && VanillaRods.ContainsKey(i.Prefab.Identifier.Value))) { return; }
        KitGiven = true;
        // The reactor cabinet gets the tools, the medical cabinet the medicine. Engineers bring their own handbook and a canister.
        // The amounts are what the cabinet ends up holding: a sub that already stocks fuel or a PDA there gets topped up, and spare
        // canisters (the sub's old vanilla rods, now LEU) and PDAs over the amount go. The mechanic's cabinet gets one of each
        // spare part. (The engineer talent's vanilla reactor PDA isn't ours and stays.)
        foreach (var (id, kitAmount, tag) in Kit)
        {
            Item? cabinet = tag switch { "medcab" => medCab, "engcab" => engCab ?? reactorCab, "nobracket" => HasBracket(item) ? null : reactorCab, _ => reactorCab };
            int amount = kitAmount;
            if (ItemPrefab.FindByIdentifier(id.ToIdentifier()) is not ItemPrefab prefab) { continue; }
            // Fuel counts whatever fuel is there (a bigger boat's HALEU from its old rods); spare LEU goes first.
            bool fuel = id == "nuc_fuel_leu";
            var have = cabinet?.OwnInventory.AllItems.Distinct().Where(i => fuel ? i.HasTag("nuc_fuel".ToIdentifier()) : i.Prefab.Identifier == id)
                .OrderBy(i => i.Prefab.Identifier == "nuc_fuel_leu" ? 0 : 1).ToList() ?? [];
            if (fuel && have.Count > 0) { prefab = have[^1].Prefab; }  // topped up with the same fuel, so it stacks in one slot
            if (id is "nuc_fuel_leu" or "nuc_pda")
            {
                foreach (Item extra in have.Take(Math.Max(0, have.Count - amount))) { Entity.Spawner.AddItemToRemoveQueue(extra); }
            }
            for (int i = have.Count; i < amount; i++)
            {
                if (cabinet != null) { Entity.Spawner.AddItemToSpawnQueue(prefab, cabinet.OwnInventory, onSpawned: Fill); }
            }
        }
        PutInSlot("nuc_agent_co2", AgentSlot);
        PutInSlot("nuc_agent_co2", AgentSlot + 1);
        PutInSlot("nuc_diesel", GeneratorSlot);
        // The cask stands on the deck at the reactor's side, not dropped through the middle of it onto whatever is below.
        if (ItemPrefab.FindByIdentifier("nuc_cask".ToIdentifier()) is ItemPrefab cask)
        {
            Rectangle room = item.CurrentHull?.WorldRect ?? item.WorldRect;
            float x = item.WorldRect.X - 40 > room.X + 30 ? item.WorldRect.X - 40 : item.WorldRect.Right + 40;
            Entity.Spawner.AddItemToSpawnQueue(cask, new Vector2(x, item.WorldRect.Y - item.WorldRect.Height + 40) - item.Submarine.Position, item.Submarine);
        }
        // The PDAs and radiometers already on the boat get what they're missing: a battery, the PDA's link chip.
        foreach (Item gear in Item.ItemList.Where(i => i.Submarine == item.Submarine && i.Prefab.Identifier.Value is "nuc_pda" or "nuc_geiger").ToList()) { Fill(gear); }
    }

    // The reactor cabinet reads in the order you reach for things: PDA, Geiger counter, fuel, tongs, dust masks; the rest after.
    // No books in it: engineers carry their own.
    // Nothing else of ours stays in it: a spare part moves to the mechanic's cabinet if that hasn't one, the rest goes.
    // (A boat with no mechanic's cabinet keeps its parts here, one with no bracket its Class D.)
    public static void SortCabinet(Item cabinet, Item? mechanic, bool bracket)
    {
        var inv = cabinet.OwnInventory;
        var all = inv.AllItems.Distinct().ToList();
        foreach (Item stray in all.Where(i => i.Prefab.Identifier.Value.StartsWith("nuc_") && !InReactorCabinet(i, mechanic, bracket)).ToList())
        {
            all.Remove(stray);
            inv.RemoveItem(stray);
            bool part = stray.Prefab.Identifier.Value.StartsWith("nuc_part_") && !stray.Prefab.Identifier.Value.EndsWith("_broken");
            if (part && mechanic != null && !mechanic.OwnInventory.AllItems.Any(i => i.Prefab == stray.Prefab) && mechanic.OwnInventory.TryPutItem(stray, null)) { continue; }
            if (Entity.Spawner != null) { Entity.Spawner.AddItemToRemoveQueue(stray); } else { stray.Remove(); }
        }
        Func<Item, bool>[] order = [i => i.Prefab.Identifier == "nuc_pda", i => i.Prefab.Identifier == "nuc_geiger",
            i => i.HasTag("nuc_fuel".ToIdentifier()), i => i.Prefab.Identifier == "nuc_tongs", i => i.Prefab.Identifier == "nuc_dustmask"];
        foreach (Item i in all) { inv.RemoveItem(i); }
        var rest = all.ToList();
        for (int slot = 0; slot < order.Length; slot++)
        {
            foreach (Item i in all.Where(order[slot]))
            {
                if (inv.TryPutItem(i, slot, false, true, null)) { rest.Remove(i); }
            }
        }
        foreach (Item i in rest)
        {
            if (!inv.TryPutItem(i, null)) { i.Drop(null); }
        }
    }

    public static bool InReactorCabinet(Item i, Item? mechanic, bool bracket) =>
        i.Prefab.Identifier.Value is "nuc_pda" or "nuc_geiger" or "nuc_tongs" or "nuc_dustmask" or "nuc_wastebag" || i.HasTag("nuc_fuel".ToIdentifier()) ||
        mechanic == null && i.Prefab.Identifier.Value.StartsWith("nuc_part_") && !i.Prefab.Identifier.Value.EndsWith("_broken") ||
        !bracket && i.Prefab.Identifier == "nuc_classd";

    public static bool HasBracket(Item reactor) => Item.ItemList.Any(i => i.Submarine == reactor.Submarine && i.CurrentHull != null &&
        i.CurrentHull == reactor.CurrentHull && i.HasTag("extinguisherholder".ToIdentifier()) && i.OwnInventory != null);

    // The mechanic's cabinet (vanilla tags it engcab) holds the spare parts; on boats where the reactor cabinet carries that
    // tag too, another engcab, else none (then the reactor cabinet keeps them).
    public static Item? MechanicCabinet(Submarine sub, Item? reactorCab) => Item.ItemList.FirstOrDefault(i => i.Submarine == sub && i != reactorCab &&
        i.HasTag("engcab".ToIdentifier()) && !i.HasTag("reactorcab".ToIdentifier()) && i.OwnInventory != null);

    // The red extinguisher on the reactor room's wall is the wrong one for a metal fire: each round, whatever vanilla
    // extinguisher hangs in a bracket in this room becomes a Class D (it fits the bracket, so it can be hung back).
    bool wallChecked;

    IEnumerable<Item> Brackets() => Item.ItemList.Where(i => i.Submarine == item.Submarine && i.CurrentHull != null &&
        i.CurrentHull == item.CurrentHull && i.HasTag("extinguisherholder".ToIdentifier()) && i.OwnInventory != null);

    void ClassDOnTheWall()
    {
        if (wallChecked || Net.IsClient || Entity.Spawner == null || item.Submarine?.Info.Type != SubmarineType.Player) { return; }
        wallChecked = true;
        if (ItemPrefab.FindByIdentifier("nuc_classd".ToIdentifier()) is not ItemPrefab classD) { return; }
        foreach (Item red in Brackets().SelectMany(b => b.OwnInventory.AllItems).Where(i => i.Prefab.Identifier == "extinguisher").ToList())
        {
            Replace(red, classD, classD.Health);
        }
    }

    // What a PDA, Geiger counter or suit comes with, if it hasn't got it: a battery, the PDA's link chip, the suit's yellow air bottle.
    static void Fill(Item spawned)
    {
        if (spawned.OwnInventory == null) { return; }
        string[] parts = spawned.Prefab.Identifier.Value switch
        {
            "nuc_pda" => ["batterycell", "nuc_pdachip"],
            "nuc_geiger" => ["batterycell"],
            "nuc_hazmat" or "nuc_hazmat_heavy" => ["nuc_oxygentank", "batterycell"],
            _ => []
        };
        foreach (string id in parts)
        {
            if (spawned.OwnInventory.FindAllItems(i => i.Prefab.Identifier == id || id == "batterycell" && i.HasTag("mobilebattery".ToIdentifier()), recursive: true).Any()) { continue; }
            if (ItemPrefab.FindByIdentifier(id.ToIdentifier()) is ItemPrefab prefab) { Entity.Spawner?.AddItemToSpawnQueue(prefab, spawned.OwnInventory); }
        }
    }

    // The hazmat suit locker stands on its bottle shelf beside the reactor cabinet, wherever there is a gap; one per sub.
    bool lockerChecked, bridgeChecked;

    // The captain's wall panel of design/56 is gone (design/59: its controls are on the nav terminal); old saves lose theirs.
    void RemoveBridgePanel()
    {
        if (bridgeChecked) { return; }
        bridgeChecked = true;
        foreach (Item old in Item.ItemList.Where(i => i.Submarine == item.Submarine && i.Prefab.Identifier == "nuc_bridgepanel").ToList())
        {
            Entity.Spawner!.AddItemToRemoveQueue(old);
        }
    }

    void PlaceSuitLocker(Item? cabinet)
    {
        if (lockerChecked) { return; }
        lockerChecked = true;
        if (Item.ItemList.Any(i => i.Submarine == item.Submarine && i.Prefab.Identifier == "nuc_suitlocker") ||
            ItemPrefab.FindByIdentifier("nuc_suitlocker".ToIdentifier()) is not ItemPrefab locker ||
            ItemPrefab.FindByIdentifier("nuc_hazmatshelf".ToIdentifier()) is not ItemPrefab shelf) { return; }
        Item near = cabinet?.CurrentHull != null ? cabinet : item;
        if (near.CurrentHull is not Hull hull) { return; }
        Rectangle room = hull.WorldRect;
        float w = locker.Sprite.size.X * locker.Scale, low = shelf.Sprite.size.Y * shelf.Scale, h = locker.Sprite.size.Y * locker.Scale + low;
        float floor = room.Y - room.Height;
        bool Free(float x)
        {
            var spot = new Rectangle((int)(x - w / 2), (int)(floor + h), (int)w, (int)h);
            if (spot.X < room.X + 4 || spot.Right > room.Right - 4) { return false; }
            return !Item.ItemList.Any(i => i.Submarine == item.Submarine && i.body == null && i.GetComponent<Wire>() == null && i.WorldRect.Width < 400 &&
                (i.GetComponent<ItemContainer>() != null || i.GetComponent<Powered>() != null || i.GetComponent<Door>() != null || i.GetComponent<Ladder>() != null) &&
                Overlaps(spot, i.WorldRect));
        }
        float x = near.WorldRect.Right + w / 2 + 6;
        for (int step = 0; step < 80; step++)
        {
            float right = near.WorldRect.Right + w / 2 + 6 + step * 10, left = near.WorldRect.X - w / 2 - 6 - step * 10;
            if (Free(right)) { x = right; break; }
            if (Free(left)) { x = left; break; }
        }
        Vector2 at = new Vector2(x, floor) - item.Submarine.Position;
        Entity.Spawner!.AddItemToSpawnQueue(shelf, at + new Vector2(0, low / 2), item.Submarine, onSpawned: spawned =>
        {
            if (ItemPrefab.FindByIdentifier("nuc_oxygentank".ToIdentifier()) is ItemPrefab tank)
            {
                for (int i = 0; i < 3; i++) { Entity.Spawner.AddItemToSpawnQueue(tank, spawned.OwnInventory); }
            }
        });
        Entity.Spawner.AddItemToSpawnQueue(locker, at + new Vector2(0, (low + h) / 2), item.Submarine, onSpawned: spawned =>
        {
            if (ItemPrefab.FindByIdentifier("nuc_hazmat".ToIdentifier()) is ItemPrefab suit) { Entity.Spawner.AddItemToSpawnQueue(suit, spawned.OwnInventory, onSpawned: Fill); }
        });
    }

    // World rects grow downward from their top edge (Y is the top).
    static bool Overlaps(Rectangle a, Rectangle b) => a.X < b.Right && b.X < a.Right && a.Y - a.Height < b.Y && b.Y - b.Height < a.Y;

    void PutInSlot(string id, int slot)
    {
        if (item.OwnInventory?.GetItemAt(slot) != null || ItemPrefab.FindByIdentifier(id.ToIdentifier()) is not ItemPrefab prefab) { return; }
        Entity.Spawner!.AddItemToSpawnQueue(prefab, item.Position, item.Submarine, onSpawned: spawned => item.OwnInventory?.TryPutItem(spawned, slot, false, false, null));
    }

    // ---- The plant's own machines: turbine, else the running generator, else the sub's batteries (if the ship power breaker
    // is shut), else the reactor's battery ----
    void PowerPlantMachines(Plant p, float deltaTime)
    {
        p.ExternalPower = false;
        // A running diesel burns fuel whether or not anything needs it: stop it when the turbine is back.
        bool generator = GeneratorRunning && BurnGeneratorFuel(deltaTime);
        if (item.AiTarget is AITarget target && generator) { target.SoundRange = target.MaxSoundRange; }
        bool carrying = !p.TurbineTripped && p.Omega > 0.9;
        if (Net.Authority && carrying != turbineCarrying)
        {
            turbineCarrying = carrying;
            if (carrying && ShipPower) { ShipPower = false; Log("SHIP POWER BREAKER OPENED: TURBINE CARRIES THE PLANT"); }
            else if (!carrying && !ShipPower && SubBatteries().Any(b => b.Charge > 1f)) { ShipPower = true; Log("SHIP POWER BREAKER SHUT: PUMPS ON THE SUB BATTERIES"); }
            // The auto start module: the turbine drops out, the diesel starts by itself; the turbine back, it stops.
            if (AutoStart > 0 && !carrying && !GeneratorRunning && GeneratorTanks.Any()) { CrankGenerator(); Log("AUTO START: EMERGENCY GENERATOR"); }
            else if (AutoStart > 0 && carrying && GeneratorRunning) { GeneratorRunning = false; Log("AUTO STOP: EMERGENCY GENERATOR"); }
        }
        if (carrying)
        {
            p.BatteryIsolated = false;
            PowerSource = p.OnAccumulator ? "ACCUMULATOR" : "TURBINE";
            return;
        }
        if (generator)
        {
            p.BatteryIsolated = false;  // the first run puts the reactor battery on the bus; it charges from here on
            p.ExternalPower = true;
            PowerSource = "GENERATOR";
            return;
        }

        float kW = (float)p.HouseLoad * Scale;
        var batteries = ShipPower ? SubBatteries().Where(b => b.Charge > 1f).ToList() : [];
        if (batteries.Count > 0)
        {
            p.BatteryIsolated = false;
            if (Net.Authority) { foreach (PowerContainer battery in batteries) { battery.Charge -= kW * deltaTime / 60f / batteries.Count; } }
            p.ExternalPower = true;
            PowerSource = "SUB BATTERIES";
            return;
        }
        PowerSource = p.Battery > 0 && !p.BatteryIsolated ? "REACTOR BATTERY" : "NONE";
    }

    // The batteries on our grid. The grid is walked twice a second at most: the plant and both screens ask every frame.
    double batteriesAt = -9;
    List<PowerContainer> batteriesOnGrid = [];

    public IEnumerable<PowerContainer> SubBatteries()
    {
        if (Timing.TotalTime - batteriesAt > 0.5)
        {
            batteriesAt = Timing.TotalTime;
            batteriesOnGrid = (item.Connections?.FirstOrDefault(c => c.Name == "power_out")?.Grid?.Connections
                .Select(c => c.Item.GetComponent<PowerContainer>()).OfType<PowerContainer>().Distinct() ?? []).ToList();
        }
        return batteriesOnGrid.Where(b => !b.Item.Removed);
    }

    public IEnumerable<Item> GeneratorTanks => Slots(GeneratorSlot, 1 + GeneratorLevel).Where(t => t.Condition > 0f);

    // Slots that need an upgrade: the 4th fuel channel (hafnium rods), the generator's extra cans, the blankets, the heavy water.
    public bool SlotLocked(int i) => i == FuelSlots - 1 && Hafnium == 0 || i >= GeneratorSlot && i < AgentSlot && i - GeneratorSlot > GeneratorLevel ||
        i >= BlanketSlot && i < HeavyWaterSlot && Breeder == 0 || i >= HeavyWaterSlot && HeavyWaterSlots == 0;

    // A locked slot takes nothing, however it's put there: drag, shift-click or a bot.
    [HarmonyPatch(typeof(ItemInventory), nameof(ItemInventory.CanBePutInSlot), typeof(Item), typeof(int), typeof(bool), typeof(bool))]
    static class LockedSlots
    {
        static void Postfix(ItemInventory __instance, int i, ref bool __result)
        {
            if (__result && __instance.Owner is Item owner && owner.GetComponent<NucReactor>() is NucReactor reactor && reactor.SlotLocked(i)) { __result = false; }
        }
    }

    bool BurnGeneratorFuel(float deltaTime)
    {
        if (Net.IsClient) { return GeneratorTanks.Any(); }
        if (GeneratorTanks.FirstOrDefault() is not Item tank)
        {
            GeneratorRunning = false;
            Log($"EMERGENCY GENERATOR: OUT OF FUEL");
            return false;
        }
        tank.Condition -= tank.MaxCondition * deltaTime / 360f;  // a can of diesel runs it for 6 minutes; the empty can stays in its slot
        return true;
    }

    // Start or stop the diesel. A player starts it with three good pulls on the switchboard (design/49); a bot or the auto
    // start module just starts it. It needs diesel.
    public bool CrankGenerator()
    {
        if (GeneratorRunning) { GeneratorRunning = false; return true; }
        if (!GeneratorTanks.Any()) { return false; }
        GeneratorRunning = true;
        Log($"EMERGENCY GENERATOR STARTED");
        return true;
    }

    // ---- The sea flood valve, the wreck, limp mode, wear ----
    public void FloodCore()
    {
        if (Plant is not Plant p || p.Flooded) { return; }
        p.Flooded = true;
        item.Condition = Math.Min(item.Condition, item.MaxCondition * 0.08f);
        Log($"SEA FLOOD VALVE OPENED: CORE FLOODED");
    }

    void UpdateDamage(Plant p, float deltaTime)
    {
        p.PowerCap = LimpMode ? 0.2 : 9;
        if (Net.IsClient) { return; }
        if ((p.Melted || p.Flooded) && !Wrecked)
        {
            Wrecked = true;
            LimpMode = false;
            Log($"REACTOR WRECKED: REPAIR FOR LIMP MODE, FULL FIX AT AN OUTPOST");
        }
        // Rebuilt by the crew: the core runs again, but only at 20 %.
        if (Wrecked && item.Condition >= item.MaxCondition * 0.9f)
        {
            Wrecked = false;
            LimpMode = true;
            p.Flooded = p.SafetyInjection = false;
            p.FuelDamage = 0;
            p.Boron = 0;
            meltdownDone = false;
            Log($"FIELD REPAIR DONE: LIMP MODE, 20 % MAX");
        }
        // Running above the rating, or with hot fuel, wears the vessel. So does more fuel than the rods are made for.
        // Vanilla "Upgraded Cooling Rods" increases MeltdownDelay (+20 %/lvl), slowing high-temperature wear.
        float heatMargin = 120f / Math.Clamp(MeltdownDelay, 60f, 360f);
        if (p.Power > 1.02 || p.HotCladTemp > 500) { item.Condition -= (float)Math.Max(p.Power - 1, (p.HotCladTemp - 500) / 300) * 0.5f * heatMargin * deltaTime; }
        if (p.MarginUsed > 1.01 && p.Power > 0.1) { item.Condition -= (float)(p.MarginUsed - 1) * 0.15f * deltaTime; }
    }

    public static void RepairWreck(NucReactor reactor)
    {
        reactor.Wrecked = reactor.LimpMode = false;
        reactor.Faults = "";
        if (reactor.Plant is Plant p)
        {
            p.Flooded = p.FailedFuel = p.SafetyInjection = false;
            p.FuelDamage = 0;
            p.Boron = 0;
        }
        reactor.meltdownDone = false;
        reactor.Log($"OUTPOST REPAIR: REACTOR AS NEW");
    }

    // The outpost's "repair all items" service also rebuilds a wrecked core.
    [HarmonyPatch(typeof(CampaignMode), nameof(CampaignMode.Start))]
    static class OutpostRepair
    {
        static void Prefix(CampaignMode __instance, out bool __state) => __state = __instance.PurchasedItemRepairsInLatestSave;

        static void Postfix(bool __state)
        {
            if (!__state) { return; }
            foreach (Item i in Item.ItemList)
            {
                if (i.Submarine?.Info.Type == SubmarineType.Player && i.GetComponent<NucReactor>() is NucReactor r) { RepairWreck(r); }
            }
        }
    }

    // ---- Faults (design/30). Each one goes DETECTED (a symptom on the board) -> IDENTIFIED (ID <code> at SKALA or the PDA
    // opens the casing: condition to 45 %) -> REPAIRED (screwdriver to 90 %) -> TEST of its system passes -> gone.
    // About one per half hour at power, twice as often when worn. Saved as "R1:D,S2:I". ----
    public static readonly (string Code, string Name, string Symptom, string Test)[] FaultInfo =
    [
        ("R1", "ROD DRIVE SLOW", "SYSTEM R: ROD MOTION ABNORMAL", "BANK MOVES AT HALF SPEED, EVERY ROD FOLLOWS"),
        ("R2", "ONE ROD STUCK", "SYSTEM R: ROD MOTION ABNORMAL", "SPEED NORMAL, ROD 4 DOES NOT MOVE"),
        ("S1", "T-AVG CHANNEL DRIFT", "SYSTEM S: CHANNELS DISAGREE", "T-AVG A READS 14 °C ABOVE B, POWER CHANNELS AGREE"),
        ("S2", "POWER CHANNEL FAILED LOW", "SYSTEM S: CHANNELS DISAGREE", "POWER N1 READS 40 % BELOW N2, T-AVG CHANNELS AGREE"),
        ("S3", "SENSOR HEAD FAILED", "SYSTEM S: CORE TEMP READS NOTHING", "CORE TEMP CHANNEL OPEN CIRCUIT, NO SIGNAL FROM THE HEAD"),
        ("P1", "PUMP B BEARING", "SYSTEM P: PUMP B VIBRATION", "PUMP B 9 MM/S VIBRATION (LIMIT 4), 70 % FLOW AT FAST"),
        ("P2", "PUMP B IMPELLER WORN", "SYSTEM P: PUMP B FLOW LOW", "PUMP B QUIET, 70 % FLOW AT FAST, DISCHARGE PRESSURE LOW"),
        ("G1", "STEAM GENERATOR FOULED", "SYSTEM G: SG HEAT TRANSFER LOW", "HEAT TRANSFER 60 % OF CLEAN, SILT ON THE TUBES"),
        ("T1", "GOVERNOR HUNTING", "SYSTEM T: TURBINE ABNORMAL", "SPEED SWINGS ±3 %, THE VALVE CHASES ITSELF"),
        ("T2", "TURBINE BEARING", "SYSTEM T: TURBINE VIBRATION", "TURBINE 11 MM/S AT THE AFT BEARING (LIMIT 5), OUTPUT -15 %"),
        ("T4", "CONDENSER VACUUM LOW", "SYSTEM T: TURBINE ABNORMAL", "VACUUM 0.62 BAR (NORMAL 0.92), OUTPUT -25 %"),
        ("T7", "STEAM LEAK, MAIN STEAM LINE", "SYSTEM T: STEAM LOSS", "STEAM LOST AFTER THE STOP VALVE: LEAK AT THE STEAM CHEST FLANGE"),
        ("T8", "STEAM LEAK, CROSSOVER", "SYSTEM T: STEAM LOSS", "STEAM LOST BETWEEN THE CASINGS: LEAK ON THE CROSSOVER PIPE"),
    ];

    // Work orders (design/42): who does the job and the part it takes. No part: a screwdriver job on the reactor.
    public static readonly Dictionary<string, (string Trade, string Part)> Orders = new()
    {
        ["R1"] = ("ENGINEER", ""), ["R2"] = ("ENGINEER", ""), ["S1"] = ("ENGINEER", ""), ["S2"] = ("ENGINEER", ""), ["S3"] = ("ENGINEER", "sensorhead"),
        ["P1"] = ("MECHANIC", "bearing"), ["P2"] = ("MECHANIC", "impeller"), ["G1"] = ("MECHANIC", "descaler"), ["T1"] = ("MECHANIC", "servo"),
        ["T2"] = ("MECHANIC", "bearing"), ["T4"] = ("MECHANIC", "sealant"), ["T7"] = ("MECHANIC", ""), ["T8"] = ("MECHANIC", ""),
    };

    public static readonly Dictionary<string, string> PartNames = new()
    {
        ["bearing"] = "BALL BEARING", ["impeller"] = "PUMP IMPELLER", ["sealant"] = "STEAM PIPE SEALANT", ["descaler"] = "DESCALING COMPOUND",
        ["servo"] = "GOVERNOR SERVO VALVE", ["sensorhead"] = "SENSOR HEAD",
    };

    public static string WorkOrder(string code) =>
        $"{FaultInfo.First(i => i.Code == code).Name}. {Orders[code].Trade}. " + (Orders[code].Part is { Length: > 0 } part ? $"PART: {PartNames[part]}" : AtPipe(code) ? "WRENCH AT THE PIPE" : "SCREWDRIVER");

    public static bool NeedsPart(string code) => Orders[code].Part.Length > 0;

    public static readonly Dictionary<char, string> Systems = new() { ['R'] = "RODS", ['S'] = "SENSORS", ['P'] = "PUMPS", ['G'] = "STEAM GENERATOR", ['T'] = "TURBINE" };

    // Parsed once per change of the string. A code this version doesn't know (an old save) is dropped, never looked up.
    string parsedFrom = "";
    (string Code, char State)[] parsed = [];

    (string Code, char State)[] ParsedFaults()
    {
        if (parsedFrom != Faults)
        {
            parsedFrom = Faults;
            parsed = Faults.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(f => (f[..Math.Min(2, f.Length)], f.Length > 3 ? f[3] : 'D'))
                .Where(f => FaultInfo.Any(i => i.Code == f.Item1)).ToArray();
        }
        return parsed;
    }

    public List<(string Code, char State)> FaultList => ParsedFaults().ToList();

    public bool HasFault(string code) => ParsedFaults().Any(f => f.Code == code && f.State != 'R');
    public bool PowerChannelLow => HasFault("S2");
    public float SensorDrift => HasFault("S1") ? 14f : 0f;
    public bool SensorBlank => HasFault("S3");
    public static string StateName(char state) => state switch { 'I' => "IDENTIFIED", 'R' => "REPAIRED, TEST IT" , _ => "DETECTED" };

    void SetFaults(IEnumerable<(string Code, char State)> list)
    {
        Faults = string.Join(",", list.Select(f => $"{f.Code}:{f.State}"));
        Changed();
    }

    // Tests and IDs of a system lock for 20 s after a wrong ID.
    readonly Dictionary<char, float> testLock = [];
    string lastFault = "";

    public string TestLocksString => string.Join(",", testLock.Where(kv => kv.Value > 0f)
        .Select(kv => FormattableString.Invariant($"{kv.Key}:{kv.Value:0.0}")));

    public void ReadTestLocks(string s)
    {
        testLock.Clear();
        if (string.IsNullOrEmpty(s)) { return; }
        foreach (string part in s.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.Length >= 3 && part[1] == ':' && float.TryParse(part[2..], System.Globalization.CultureInfo.InvariantCulture, out float t) && t > 0f)
            {
                testLock[part[0]] = t;
            }
        }
    }

    void UpdateFaults(Plant p, float deltaTime)
    {
        foreach (char s in testLock.Keys.ToList()) { testLock[s] -= deltaTime; }
        p.SteamGeneratorFouling = HasFault("G1") ? 0.4 : 0;
        p.StickyRods = HasFault("R1");
        p.StuckRod = HasFault("R2");
        p.WornPumpBearing = HasFault("P1") || HasFault("P2");
        p.TurbineBearing = HasFault("T2");
        p.GovernorHunting = HasFault("T1");
        p.LowVacuum = HasFault("T4");
        p.SteamLeak = HasFault("T7") ? 1 : HasFault("T8") ? 2 : 0;
        p.FaultDetected = ParsedFaults().Any(f => f.State != 'R');
        if (Net.IsClient) { return; }

        var list = FaultList;
        // Screwdriver faults (R1/R2/S1/S2) finish when the reactor condition is repaired to >= 90%.
        // Spare-part faults (S3/P1/P2/G1/T1/T2/T4) require FitPart (by player or NucBotRepair), and leaks (T7/T8) require PatchLeak.
        bool Done((string Code, char State) f) => f.State == 'I' && !AtPipe(f.Code) && !NeedsPart(f.Code);
        if (list.Any(Done) && item.Condition >= item.MaxCondition * 0.9f)
        {
            foreach (var f in list.Where(Done)) { Log($"{f.Code} REPAIRED: RUN TEST {f.Code[0]}"); }
            SetFaults(list.Select(f => Done(f) ? (f.Code, 'R') : f));
        }
        // Buzzin' engineers know the plant by ear: they find a fault as they work on it.
        if (list.Any(f => f.State == 'D') && Character.CharacterList.FirstOrDefault(c => c.SelectedItem == item && !c.IsDead && c.HasTalent("buzzing".ToIdentifier())) is Character buzz)
        {
            foreach (var f in list.Where(f => f.State == 'D')) { Log($"{f.Code} IDENTIFIED BY {buzz.Name.ToUpperInvariant()}"); }
            if (list.Any(f => f.State == 'D' && !AtPipe(f.Code))) { item.Condition = Math.Min(item.Condition, item.MaxCondition * 0.45f); }
            SetFaults(FaultList.Select(f => f.State == 'D' ? (f.Code, 'I') : f));
        }
        if (p.Power < 0.1 || Wrecked) { return; }

        faultRoll += deltaTime;
        if (faultRoll < 10f) { return; }
        faultRoll = 0f;
        // One or two a round: one open at a time, a second only when the plant is run very hard, never the same part twice running.
        bool hard = p.Power > 0.95 || p.THot > 320 || p.MarginUsed > 1.01 || item.Condition < item.MaxCondition * 0.6f;
        float chance = 10f / 1800f * (hard ? 2f : 1f);
        var options = FaultInfo.Where(f => !Faults.Contains(f.Code) && f.Code != lastFault && !(AtPipe(f.Code) && FaultList.Any(o => AtPipe(o.Code)))).ToList();
        if (options.Count == 0 || list.Count(f => f.State != 'R') >= (hard ? 2 : 1) || Rand.Range(0f, 1f) > chance) { return; }
        var fault = options[Rand.Int(options.Count)];
        lastFault = fault.Code;
        SetFaults(FaultList.Append((fault.Code, 'D')));
        Log($"FAULT: {fault.Symptom}");
    }

    // TEST <system>: what the operator reads. A repaired fault passes and leaves the list.
    public string TestSystem(char system)
    {
        if (!Systems.TryGetValue(system, out string? name)) { return $"NO SYSTEM {system}. SYSTEMS: R S P G T"; }
        if (testLock.GetValueOrDefault(system) > 0f) { return $"TEST {system}: LOCKED AFTER A WRONG ID ({testLock[system]:0} S)"; }
        var mine = FaultList.Where(f => f.Code[0] == system).ToList();
        var repaired = mine.Where(f => f.State == 'R').ToList();
        if (repaired.Count > 0)
        {
            foreach (var f in repaired) { Log($"TEST {system} PASSED: {f.Code} BACK IN SERVICE"); }
            SetFaults(FaultList.Where(f => !repaired.Contains(f)));
        }
        var open = mine.Where(f => f.State != 'R').ToList();
        if (open.Count == 0) { return repaired.Count > 0 ? $"TEST {system} ({name}): PASS, {string.Join(" ", repaired.Select(f => f.Code))} BACK IN SERVICE" : $"TEST {system} ({name}): NORMAL"; }
        return $"TEST {system} ({name}): " + string.Join("; ", open.Select(f => FaultInfo.First(i => i.Code == f.Code).Test));
    }

    // ID <code>: right, and the casing comes open for the repair. Wrong, and the system's tests lock for 20 s.
    public string Identify(string code)
    {
        code = code.ToUpperInvariant();
        char system = code.Length > 0 ? code[0] : '?';
        if (testLock.GetValueOrDefault(system) > 0f) { return $"ID {code}: SYSTEM {system} LOCKED ({testLock[system]:0} S)"; }
        var list = FaultList;
        int at = list.FindIndex(f => f.Code == code);
        if (at >= 0 && list[at].State != 'D') { return $"{code} ALREADY {StateName(list[at].State)}"; }
        if (at < 0)
        {
            testLock[system] = 20f;
            Log($"ID {code} REJECTED");
            return $"ID {code} REJECTED: NO SUCH FAULT. SYSTEM {system} TESTS LOCKED 20 S";
        }
        list[at] = (code, 'I');
        SetFaults(list);
        Log($"WORK ORDER {code}: {WorkOrder(code)}");
        item.Condition = Math.Min(item.Condition, item.MaxCondition * (AtPipe(code) ? 0.75f : 0.45f));
        if (AtPipe(code)) { return $"WORK ORDER {code}: {WorkOrder(code)}. {PipeFix(code)}"; }
        return $"WORK ORDER {code}: {WorkOrder(code)}";
    }

    public void AnnounceFault(Character bot, string code)
    {
        var info = FaultInfo.FirstOrDefault(i => i.Code == code);
        string name = info.Name ?? code;
        string msg;
        if (AtPipe(code))
        {
            msg = $"Reactor steam leak {code} ({name}). Mechanic needed at the turbine with a wrench!";
        }
        else if (NeedsPart(code) && Orders.TryGetValue(code, out var order))
        {
            string partName = PartNames.GetValueOrDefault(order.Part, order.Part);
            string trade = order.Trade == "MECHANIC" ? "Mechanic" : "Engineer";
            msg = $"Reactor fault {code} ({name}). {trade} needed to replace {partName}!";
        }
        else
        {
            msg = $"Reactor fault {code} ({name}). Engineer needed for screwdriver repair!";
        }
        bot.Speak(msg, identifier: $"nuc_fault_{code}".ToIdentifier(), minDurationBetweenSimilar: 45f);
    }

    // Advice for the first fault on the list (Alarms.Tips): <code>a once identified, <code>b once repaired,
    // and <system>9a while it is only detected, since the code is what the operator has to find.
    public (string Code, string Title, string Text)? FaultTip()
    {
        var list = FaultList;
        foreach (char state in "IRD")
        {
            if (list.FirstOrDefault(f => f.State == state) is not { Code: not null } f) { continue; }
            string code = state == 'D' ? $"{f.Code[0]}9a" : f.Code + (state == 'I' ? "a" : "b");
            return (code, Systems[f.Code[0]], FaultTipFor(code)!.Split(": ", 2)[1]);
        }
        return null;
    }

    public static string? FaultTipFor(string code)
    {
        code = code.ToUpperInvariant();
        if (code.Length != 3) { return null; }
        if (code[1] == '9' && code[2] == 'A' && Systems.TryGetValue(code[0], out string? system))
        {
            return $"{code[0]}9a {system}: SOMETHING IS WRONG IN SYSTEM {code[0]}. TEST {code[0]}, THEN ID THE CODE (SKALA OR PDA)";
        }
        if (FaultInfo.FirstOrDefault(i => i.Code == code[..2]) is not { Code: not null } info) { return null; }
        return code[2] switch
        {
            'A' => $"{info.Code}a {info.Name}: " + (AtPipe(info.Code) ? PipeFix(info.Code) : NeedsPart(info.Code)
                ? $"{Orders[info.Code].Trade} JOB. HOLD A {PartNames[Orders[info.Code].Part]} AT THE REACTOR AND FIT IT" : "ENGINEER JOB. REPAIR THE REACTOR WITH A SCREWDRIVER"),
            'B' => $"{info.Code}b {info.Name}: REPAIRED. TYPE TEST {info.Code[0]} AT SKALA TO PUT IT BACK IN SERVICE",
            _ => null,
        };
    }

    // The steam leaks (T7 on the main steam line, T8 on the crossover) are fixed at the pipe with a wrench, not by repairing
    // the reactor: shut the valve that feeds that section, ID the fault, hold a wrench on the leak, TEST T, open the valve.
    public static bool AtPipe(string code) => code is "T7" or "T8";

    public static readonly string[] ValveNames = ["MAIN STEAM STOP VALVE", "CROSSOVER VALVE"];

    static string PipeFix(string code) => "SHUT THE " + ValveNames[code == "T7" ? 0 : 1] + " ON THE SWITCHBOARD, THEN FIX THE LEAK WITH A WRENCH AT THE TURBINE";

    public string PatchLeak(Character who, int section)
    {
        if (Plant is not Plant p) { return ""; }
        string code = section == 1 ? "T7" : "T8";
        var list = FaultList;
        int at = list.FindIndex(f => f.Code == code);
        if (at < 0 || list[at].State == 'R') { return "NO LEAK HERE"; }
        if (p.SteamLeaking) { return $"LIVE STEAM: SHUT THE {ValveNames[section - 1]} FIRST"; }
        if (list[at].State == 'D' && !who.HasTalent("buzzing".ToIdentifier())) { return "WHICH LEAK? TEST T AND ID THE CODE FIRST"; }
        list[at] = (code, 'R');
        SetFaults(list);
        if (!list.Any(f => f.State == 'I' && !AtPipe(f.Code))) { item.Condition = Math.Max(item.Condition, item.MaxCondition * 0.9f); }
        Log($"{code} FIXED BY {who.Name.ToUpperInvariant()}: TEST T, THEN OPEN THE {ValveNames[section - 1]}");
        return $"LEAK FIXED. TEST T AT SKALA, THEN OPEN THE {ValveNames[section - 1]}";
    }

    // A repair opens only once a fault has been identified (Buzzin' engineers find it themselves).
    [HarmonyPatch(typeof(Repairable), nameof(Repairable.StartRepairing))]
    static class IdentifyFirst
    {
        static bool Prefix(Repairable __instance, Character character, Repairable.FixActions action)
        {
            if (action != Repairable.FixActions.Repair || __instance.Item.GetComponent<NucReactor>() is not { FullMode: true, Wrecked: false } r) { return true; }
            var list = r.FaultList;
            if (character.IsBot) { return true; }
            if (list.Any(f => f.State == 'I' && !AtPipe(f.Code) && NeedsPart(f.Code)) && !list.Any(f => f.State == 'I' && !AtPipe(f.Code) && !NeedsPart(f.Code)))
            {
                var job = list.First(f => f.State == 'I' && NeedsPart(f.Code));
                Tell(character, $"{job.Code}: HOLD A {PartNames[Orders[job.Code].Part]} AT THE REACTOR AND FIT IT");
                return false;
            }
            if (!list.Any(f => f.State == 'D') || list.Any(f => f.State == 'I') || character.HasTalent("buzzing".ToIdentifier())) { return true; }
            Tell(character, "IDENTIFY THE FAULT FIRST (SKALA OR PDA)");
            return false;
        }
    }

    static void Tell(Character who, string text) => Note.Show(who, text, bad: true);

    // ---- Breeder blanket (design/25, 42): depleted uranium (U-238) beside the core catches its spare neutrons and breeds
    // plutonium. Each one costs the core 600 pcm while it sits there. At full power one is done in 40 minutes (its condition
    // counts down what's left to breed), twice as fast beside HEU; below 10 % power it waits. It comes out a bred blanket for
    // the deconstructor, hot like anything that sat next to a running core.
    public const double BlanketCost = 600;
    public static readonly Dictionary<string, string> BredInto = new() { ["nuc_blanket_du"] = "nuc_blanket_bred" };

    public List<Item> Blanket => Slots(BlanketSlot, Breeder > 0 ? 2 : 0).ToList();

    // ---- Heavy water (design/42): canisters beside the core give a little reactivity and shorter pits. A running core
    // slowly turns some of it into tritium; a canister used up that way fails and lets its tritium into the loop and the room. ----
    public List<Item> HeavyWater => Slots(HeavyWaterSlot, HeavyWaterSlots > 0 ? 2 : 0).Where(i => i.HasTag("nuc_heavywater".ToIdentifier())).ToList();

    void UpdateHeavyWater(Plant p, float deltaTime)
    {
        var tanks = HeavyWater;
        p.HeavyWater = tanks.Count;
        if (Net.IsClient || p.Power < 0.05) { return; }
        foreach (Item tank in tanks)
        {
            tank.Condition -= tank.MaxCondition * (float)p.Power * deltaTime / (200f * 60f);  // about 3 hours at full power
            p.Tritium = Math.Min(1, p.Tritium + 0.02 * p.Power * deltaTime / 3600);
            if (tank.Condition > 0f) { continue; }
            p.Tritium = Math.Min(1, p.Tritium + 0.4);
            if (item.CurrentHull is Hull hull) { Radiation.Contaminate(hull, 40f); }
            Log("HEAVY WATER CANISTER FAILED: TRITIUM IN THE LOOP");
            Entity.Spawner?.AddItemToRemoveQueue(tank);
        }
    }

    // The coolant cleanup cartridge holds back what richer fuel puts in the water. Used up, the reactor room gets hotter.
    void UpdateCleanup(Plant p, float deltaTime)
    {
        if (Net.IsClient || p.Fuel == Fuel.LEU || p.Power < 0.05 || p.CartridgeLife <= 0) { return; }
        p.CartridgeLife = Math.Max(0, p.CartridgeLife - p.Power * deltaTime / (40 * 60));
        if (p.CartridgeLife <= 0) { Log("CLEANUP CARTRIDGE SPENT: FIT A NEW ONE"); }
    }

    public bool DirtyCore(Plant p) => p.CartridgeLife <= 0 && p.Fuel != Fuel.LEU && p.Canisters > 0;

    public void FitCartridge(Character who)
    {
        if (Plant is not Plant p) { return; }
        if (p.CartridgeLife < 1 && ItemPrefab.FindByIdentifier("nuc_cartridge_spent".ToIdentifier()) is ItemPrefab spent)
        {
            Entity.Spawner?.AddItemToSpawnQueue(spent, who.Inventory);
        }
        p.CartridgeLife = 1;
        Log($"CLEANUP CARTRIDGE FITTED BY {who.Name.ToUpperInvariant()}");
    }

    void UpdateBlanket(Plant p, float deltaTime)
    {
        var blanket = Blanket;
        p.Blanket = BlanketCost * blanket.Count(i => BredInto.ContainsKey(i.Prefab.Identifier.Value));
        foreach (Item canister in blanket)
        {
            if (canister.GetComponent<NucFuel>() is not NucFuel fuel) { continue; }
            fuel.Irradiate((float)p.Power, (float)p.DecayHeat.Sum(), deltaTime);
            if (Net.IsClient || p.Power < 0.1 || !BredInto.TryGetValue(canister.Prefab.Identifier.Value, out string? bred)) { continue; }
            canister.Condition -= canister.MaxCondition * (float)p.Power * deltaTime / 2400f * (p.Fuel == Fuel.HEU ? 2f : 1f);
            if (canister.Condition > 0f || ItemPrefab.FindByIdentifier(bred.ToIdentifier()) is not ItemPrefab prefab) { continue; }
            float heat = fuel.Heat, activity = fuel.Activity;
            Replace(canister, prefab, prefab.Health, fresh =>
            {
                if (fresh.GetComponent<NucFuel>() is NucFuel f) { f.Heat = heat; f.Activity = activity; }
            });
            Log($"BLANKET: {prefab.Name.Value.ToUpperInvariant()} BRED, LET IT COOL BEFORE YOU PULL IT");
        }
    }

    // ---- Fixed fire suppression in the reactor's room ----
    public Item? AgentCylinder => Slots(AgentSlot, 2).FirstOrDefault(c => c.Condition > 0f);

    public void StartSuppression()
    {
        if (SuppressionCountdown >= 0f || AgentCylinder == null) { return; }
        SuppressionCountdown = 30f;
        Log($"FIRE SUPPRESSION: 30 S TO DISCHARGE, EVACUATE");
    }

    public void AbortSuppression()
    {
        if (SuppressionCountdown < 0f) { return; }
        SuppressionCountdown = -1f;
        Log($"FIRE SUPPRESSION ABORTED");
    }

    void UpdateSuppression(float deltaTime)
    {
        if (Net.IsClient)
        {
            if (SuppressionCountdown > 0f) { SuppressionCountdown = Math.Max(0f, SuppressionCountdown - deltaTime); }
            return;
        }
        if (item.CurrentHull is not Hull hull) { return; }
        // After a discharge the agent hangs in the room for a while and no ordinary fire can start; burning metal still can.
        if (inertLeft > 0f)
        {
            inertLeft -= deltaTime;
            foreach (FireSource fire in hull.FireSources.Where(f => !MetalFire.Feeds(f)).ToList()) { fire.Remove(); }
        }
        fireTime = hull.FireSources.Count > 0 ? fireTime + deltaTime : 0f;
        if (SuppressionArmed && fireTime > 10f) { StartSuppression(); }
        if (SuppressionCountdown < 0f) { return; }
        SuppressionCountdown -= deltaTime;
        if (SuppressionCountdown > 0f) { return; }
        SuppressionCountdown = -1f;
        if (AgentCylinder is not Item cylinder) { return; }

        string agent = cylinder.Prefab.Identifier.Value.Replace("nuc_agent_", "");
        bool hadFire = hull.FireSources.Count > 0;
        cylinder.Condition = 0f;
        foreach (FireSource fire in hull.FireSources.ToList()) { fire.Remove(); }
        if (agent == "co2") { hull.Oxygen = 0f; }
        inertLeft = agent switch { "fm200" => 30f, "novec" => 60f, "halon" => 120f, _ => 0f };
        // Clean agents break down a little in a hot fire into a gas that stings: FM-200 more than Novec.
        float sting = !hadFire ? 0f : agent == "fm200" ? 3f : agent == "novec" ? 0.75f : 0f;
        foreach (Character c in Character.CharacterList.Where(c => sting > 0f && c.CurrentHull == hull && !c.IsDead))
        {
            c.CharacterHealth.ApplyAffliction(null, AfflictionPrefab.Burn.Instantiate(sting));
        }
        Net.Fx(item, (byte)Show.Discharge);
        Log($"FIRE SUPPRESSION DISCHARGED ({agent.ToUpperInvariant()})");
    }



    string Clock => Plant == null ? "--:--:--" : $"{TimeSpan.FromSeconds(Plant.Time):hh':'mm':'ss}";
}
