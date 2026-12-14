using System.Text.Json;
using System.Text.Json.Serialization;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;
using ReactorSim;

namespace NuclearReactorsDeluxe;

// Full mode: the plant simulator runs the reactor. Vanilla's own numbers (fission rate, turbine output, temperature)
// are kept in step so the lights, sounds, wiring and events that read them keep working.
public partial class NucReactor
{
    static readonly JsonSerializerOptions Json = new() { IncludeFields = true, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };
    static readonly AccessTools.FieldRef<Reactor, Vector2> AllowedTemperature = AccessTools.FieldRefAccess<Reactor, Vector2>("allowedTemperature");
    static readonly Action<Reactor> VanillaMeltDown = AccessTools.MethodDelegate<Action<Reactor>>(AccessTools.Method(typeof(Reactor), "MeltDown"));

    // Our rods for the vanilla ones a sub starts with (they don't fit our core).
    static readonly Dictionary<string, string> VanillaRods = new()
    {
        ["fuelrod"] = "nuc_fuel_leu", ["thoriumfuelrod"] = "nuc_fuel_leu",
        ["fulguriumfuelrod"] = "nuc_fuel_leu", ["fulguriumfuelrodvolatile"] = "nuc_fuel_leu",
    };

    // No store sells vanilla rods: you'd pay for one and get an LEU canister on board. Old saves drop them on the next visit.
    [HarmonyPatch(typeof(ItemPrefab), nameof(ItemPrefab.CanBeBoughtFrom), [typeof(Location.StoreInfo), typeof(PriceInfo)], [ArgumentType.Normal, ArgumentType.Out])]
    static class NoVanillaRodsInStores
    {
        static bool Prefix(ItemPrefab __instance, out PriceInfo? priceInfo, ref bool __result)
        {
            priceInfo = null;
            if (!VanillaRods.ContainsKey(__instance.Identifier.Value)) { return true; }
            __result = false;
            return false;
        }
    }

    // Each fuel (design/42): the power one canister can carry, how many the rods are made to hold (hafnium rods: one more),
    // and how long one lasts at its full power.
    public static readonly Dictionary<Fuel, (float KW, int Margin, float Minutes)> Specs = new()
    {
        [Fuel.LEU] = (1500, 3, 9), [Fuel.HALEU] = (2600, 2, 18), [Fuel.HEU] = (5500, 1, 40),
        [Fuel.MOX] = (2200, 3, 30), [Fuel.ThMOX] = (2400, 3, 35), [Fuel.FuMOX] = (3500, 2, 25),
    };

    public int MarginOf(Item rod) => Specs[FuelOf(rod)].Margin + (Hafnium > 0 ? 1 : 0);

    public Plant? Plant { get; private set; }
    float stepTimer, rodScanTimer, botPowerTimer;
    double burnt;  // seconds at full output not yet taken off the canisters
    int logQuiet = 6;
    bool meltdownDone;

    // The whole plant, saved with the item. Vanilla ignores the attribute, so a save still loads without the mod.
    [Serialize("", IsPropertySaveable.Yes)]
    public string PlantState
    {
        get => Plant == null ? "" : JsonSerializer.Serialize(Plant, Json);
        set
        {
            if (string.IsNullOrEmpty(value)) { return; }
            try
            {
                Plant = JsonSerializer.Deserialize<Plant>(value, Json);
                meltdownDone = Plant?.Melted ?? false;
            }
            catch (JsonException) { }
        }
    }

    // Our plant gives ~4,935 kW after its own machines. Scaled so a clean, well-run plant gives the sub 6 % over its vanilla
    // maximum (design/48): room for guns and upgrades. Dirt, wear and leaks take it back under.
    public float Scale => Math.Max(GetMaxOutput(), 1f) / 4660f;

    // What the sub gets at full power with the fuel loaded, after the plant's own pumps, cabinets and heaters (~465 kW).
    public float SubGets(Plant p) => (float)Math.Max(0, (Plant.RatedElectric * Math.Min(1.0, 1.05 * p.FuelLimit) - 465) * Scale);
    public float SubFull => (float)(Plant.RatedElectric - 465) * Scale;

    public float RadiationStrength => Plant == null ? 0f :
        (float)((Plant.Power + 3 * Plant.DecayHeat.Sum()) * (Plant.FailedFuel ? 20 : 1) * (Plant.Melted ? 50 : 1) * (1 + 4 * Plant.Dirt + 2 * Plant.Tritium) * (DirtyCore(Plant!) ? 3 : 1));

    // The annunciator board (Alarms.Tiles, then the eight main windows), worked out on every machine; acknowledging is each
    // player's own. NewAlarms counts alarms newly on the board by level (red, amber, white), for the console's beeps.
    public readonly AlarmPoint[] Board = Alarms.Tiles.Select(_ => new AlarmPoint()).ToArray();
    public readonly AlarmPoint[] MainBoard = Alarms.Main.Select(_ => new AlarmPoint()).ToArray();
    public readonly int[] NewAlarms = new int[3];

    // Events with the plant clock: the LOG tab, the terminal and the PDA. An alarm is written when it comes in; coming back
    // before it has been clear 10 s only raises the count on its line, "HIGH SUR (x3)". LogVersion changes with any edit.
    public readonly List<string> EventLog = [];
    public int LogVersion;
    readonly (int at, string line, int count)[] logged = Alarms.Tiles.Select(_ => (-1, "", 0)).ToArray();
    float logTimer;

    // STOP REACTOR (design/41): a stop without a scram. The turbine unloads and stops, then the rods drive in, then the central
    // rod. The pumps stay on: a stopped core is still hot. Runs on every machine, like the plant itself.
    public bool Stopping;

    void Stop(Plant p, float deltaTime)
    {
        if (p.ReactorTripped || p.Automation) { Stopping = false; return; }
        if (!p.TurbineTripped)
        {
            p.TurbineLimit = Math.Max(0, Math.Min(p.TurbineLimit, p.Throttle / 1.2) - 0.04 * deltaTime);
            if (p.Throttle > 0.01) { return; }
            p.TurbineTripped = true;
            p.TurbineTripCause = "normal stop";
            p.TurbineLimit = 1;  // the lever back up, ready for the next start
        }
        p.RodTarget = 0;
        if (p.ControlBank > 0.002) { return; }
        p.ShutdownBankOut = false;
        Stopping = false;
        if (Net.Authority) { Log("REACTOR STOPPED"); }
    }

    void UpdateFull(float deltaTime)
    {
        TickNet(deltaTime);
        if (Net.Authority)
        {
            Plant ??= StartPlant();  // first: a new game takes the fuel out before the rods get swapped in place
            SwapVanillaRods();
            // Vanilla rods anywhere on the sub or on anyone (the engineer spawns with one, stores sell them) become our canisters.
            if ((rodScanTimer -= deltaTime) <= 0f)
            {
                rodScanTimer = 3f;
                foreach (Item rod in Item.ItemList.Where(i => VanillaRods.ContainsKey(i.Prefab.Identifier.Value) && (i.Submarine == item.Submarine || i.GetRootInventoryOwner() is Character)).ToList())
                {
                    SwapRod(rod);
                }
            }
        }
        else if (Plant == null) { return; }  // a client waits for the server's plant
        var p = Plant;

        // AUTO needs the regulator upgrade. A bot at the console (or ordered to operate it) gets it anyway:
        // while a player opens the console without the regulator, p.Automation drops off so manual controls unlock immediately,
        // and resumes seamlessly once the player closes the console (unless they hit STOP or SCRAM).
        bool playerAtConsole = Character.CharacterList.Any(c => c.IsPlayer && c.SelectedItem == item);
        bool botAtConsole = !playerAtConsole && LastAIUser?.SelectedItem == item && !LastAIUser.IsDead;
        bool botOrderedOnSub = !playerAtConsole && Character.CharacterList.Any(c =>
            c.IsBot && !c.IsDead && c.Submarine == item.Submarine &&
            c.CurrentOrders?.Any(o => o.Identifier == "operatereactor" && o.Option != "shutdown") == true);
        p.Automation = AutoTemp && (HasRegulator || botAtConsole || botOrderedOnSub);
        // A bot with no power for the pumps cranks the diesel, or failing that shuts the ship power breaker. Not for an empty
        // core: there's nothing to cool, and it would only drain the diesel or the sub's batteries.
        if (botAtConsole && PowerSource == "NONE" && Net.Authority && Live(Rods()).Count > 0 && (botPowerTimer -= deltaTime) < 0f)
        {
            botPowerTimer = 3f;
            if (GeneratorTanks.Any() && !GeneratorRunning) { CrankGenerator(); }
            else if (!ShipPower) { ShipPower = true; Log($"SHIP POWER BREAKER SHUT BY {LastAIUser!.Name.ToUpperInvariant()}"); }
        }
        if (!p.Automation) { p.AutoRods = false; }  // manual: only the lever moves the rods (a fresh plant starts with them on)
        p.PumpBoost = 1 + 0.15 * CoolantPumps;
        p.AccumulatorSize = 60 * AccumulatorLevel;
        if (!PowerOn && !p.ReactorTripped) { p.ScramButton = true; }
        if (Stopping) { Stop(p, deltaTime); }
        tripAge = p.ReactorTripped ? tripAge + deltaTime : 0f;
        // Bots: competent. One at the console resets a trip once the rods are seated, power is up, and cooldowns have passed.
        // Hard 5 s post-trip wait + 15 s minimum between any two resets prevents 60 Hz ping-pong SCRAM loops;
        // a repeated identical cause is held for 120 s so faults don't cycle the plant.
        if (Net.Authority && botAtConsole && p.ReactorTripped && !p.Melted && p.HasPower &&
            p.ShutdownBank <= 0.01 && p.ControlBank <= 0.01 && tripAge >= 5f && Timing.TotalTime - botResetAt >= 15)
        {
            if (p.SpareReactivity <= 300)
            {
                LastAIUser?.Speak("Reactor in xenon pit, waiting for spare reactivity to restart.", identifier: "nuc_xenon_wait".ToIdentifier(), minDurationBetweenSimilar: 60f);
            }
            else if (p.TripCause == "manual scram" && !botOrderedOnSub)
            {
                // Manual SCRAM with no active power-up order stays tripped until ordered or reset by a player.
            }
            else if (p.TripCause == botResetCause && Timing.TotalTime - botResetAt < 120)
            {
                if (!botResetHeld) { botResetHeld = true; Log($"BOT RESET HELD: {p.TripCause.ToUpperInvariant()} AGAIN"); }
            }
            else
            {
                botResetCause = p.TripCause;
                botResetAt = Timing.TotalTime;
                botResetHeld = false;
                PowerOn = true;
                p.ResetTrip();
            }
        }
        // The rod lever follows the rods while AUTO drives them, and drops to the bottom on a scram.
        if (p.Automation || p.RodTarget < 0 || p.ShutdownBank < 1) { p.RodTarget = p.ControlBank; }
        if (p.ReactorTripped) { p.RodTarget = 0; }
        if (!p.Automation) { p.ControlBankMove = 0; }  // by hand the rods follow the lever (RodTarget), never the AUTO push

        p.GridLoad = Load / Scale;
        ReadFuel(p);
        if (Net.Authority) { WatchFuel(p, deltaTime); WatchLicence(p, deltaTime); }
        stepTimer = Math.Min(stepTimer + deltaTime, 0.5f);
        while (stepTimer >= Plant.Dt)
        {
            p.Step();
            stepTimer -= (float)Plant.Dt;
        }
        // Each canister carries its share of the output, by its power: at its own full power it lasts its burn time.
        // Better-quality canisters hold more energy and burn down slower. The burn is handed out in steps: a frame's worth at
        // low power is smaller than a float near 100 can hold, and would round away.
        if (Net.Authority) { burnt += Math.Max(0, p.Power) * deltaTime; }
        if (burnt > 0.05)
        {
            float talent = item.StatManager.GetAdjustedValueMultiplicative(ItemTalentStats.ReactorFuelConsumption, 1f);  // Cruisin': -20 %
            float upgradeFuel = Math.Clamp(FuelConsumptionRate / 0.2f, 0.2f, 2f);  // Vanilla "Upgraded Cooling Rods" (-20 %/lvl)
            // Prefab health, not MaxCondition: the campaign's fuel multiplier raises a canister's condition, and so its life.
            var rods = Live(Rods());
            float kW = rods.Sum(r => Specs[FuelOf(r)].KW);
            foreach (Item rod in rods)
            {
                rod.Condition -= (float)burnt * GetMaxOutput() / Math.Max(kW, 1f) / (Specs[FuelOf(rod)].Minutes * 60f) * talent * upgradeFuel * rod.Prefab.Health / (1f + 0.1f * rod.Quality);
            }
            burnt = 0;
        }
        UpdateSystems(p, deltaTime);
        RecordHistory(p, deltaTime);

        FissionRate = TargetFissionRate = (float)Math.Clamp(p.Power * 100, 0, 100);
        TurbineOutput = TargetTurbineOutput = (float)Math.Clamp(p.Throttle * 100, 0, 100);
        Temperature = (float)(p.HotCladTemp / 7.4);  // 50 % in normal running (370 °C), critical above 85 % (630 °C)
        AllowedTemperature(this) = new Vector2(10f, 85f);

        if (item.AiTarget is AITarget target) { target.SoundRange = MathHelper.Lerp(target.MinSoundRange, target.MaxSoundRange, (float)Math.Clamp(p.Power, 0, 1)); }
        ApplyStatusEffects(ActionType.OnActive, deltaTime);
        item.SendSignal(((int)(Temperature * 100f)).ToString(), "temperature_out");
        item.SendSignal(((int)(p.GridOutput * Scale)).ToString(), "power_value_out");
        item.SendSignal(((int)Load).ToString(), "load_value_out");
        item.SendSignal(((int)Rods().Sum(r => r.Condition)).ToString(), "fuel_out");
        item.SendSignal(((int)((1 - p.Burnup) * 100)).ToString(), "fuel_percentage_left");
        item.SendSignal(((int)item.ConditionPercentage).ToString(), "condition_out");
        item.SendSignal(TemperatureCritical ? "1" : "0", "meltdown_warning");

        if ((logTimer -= deltaTime) <= 0f)
        {
            logTimer = 0.5f;
            logQuiet--;
            for (int i = 0; i < MainBoard.Length; i++)
            {
                bool on = Alarms.Main[i].On(this, p);
                if (MainBoard[i].Update(on, on, 0.5) && logQuiet > 0) { MainBoard[i].Acknowledge(); }
            }
            for (int i = 0; i < Alarms.Tiles.Length; i++)
            {
                var (name, level, on, still) = Alarms.Tiles[i];
                var point = Board[i];
                bool came = point.Update(on(p), still(p), 0.5);
                if (logQuiet > 0)  // what's already lit when the round starts isn't news
                {
                    if (came) { point.Acknowledge(); logged[i] = (LogTotal, "", 1); }
                    continue;
                }
                if (came && name != "SCRAM" && point.Count == 1) { NewAlarms[(int)level]++; }
                if (level == Alarms.Level.White || name == "PLANT FAULT" || Net.IsClient) { continue; }  // status lamps don't go in the log (faults log their symptom); the server writes it
                if (came && logged[i].at >= 0)
                {
                    logged[i].count++;
                    int at = EventLog.Count - (LogTotal - logged[i].at);
                    if (at >= 0 && logged[i].line != "") { EventLog[at] = $"{logged[i].line} (x{logged[i].count})"; Changed(); }
                }
                else if (came)
                {
                    string text = name switch
                    {
                        "SCRAM" => $"SCRAM, first out: {p.TripCause.ToUpperInvariant()}",
                        "TURBINE TRIP" when p.TurbineTripCause != "" => $"TURBINE TRIP: {p.TurbineTripCause.ToUpperInvariant()}",
                        _ => name,
                    };
                    Log(text);
                    logged[i] = (LogTotal - 1, $"{Clock}  {text}", 1);
                }
                else if (logged[i].at >= 0 && !point.Active && point.ClearFor >= 10)
                {
                    if (logged[i].line != "") { Log($"{name} clear"); }
                    logged[i] = (-1, "", 0);
                }
            }
        }

        CheckMeltdown(p);
    }

    partial void RecordHistory(Plant p, float deltaTime);

    void CheckMeltdown(Plant p)
    {
        if (p.Melted && !meltdownDone && Net.Authority)
        {
            meltdownDone = true;
            VanillaMeltDown(this);
            if (p.Unlicensed > 0) { foreach (Item rod in Rods()) { rod.GetComponent<NucFuel>()?.Explode(); } }
            if (item.CurrentHull is Hull hull) { MetalFire.Start(hull, BreachPosition, 1.5f); }
        }
    }

    Plant StartPlant()
    {
        var rods = Rods();
        bool ours = item.Submarine?.Info.Type == SubmarineType.Player;
        bool running = !ours && PowerOn && FissionRate > 1f && rods.Count > 0;
        var fuel = rods.Count > 0 ? rods.GroupBy(FuelOf).MaxBy(g => g.Count())!.Key : Fuel.LEU;
        double burnup = rods.Count > 0 ? 1 - rods.Average(r => r.Condition / r.MaxCondition) : 0;
        double power = running ? Math.Clamp(Load / Math.Max(GetMaxOutput(), 1f), 0.05, 1) : 1e-6;
        var p = ours ? Plant.Cold(fuel, rods.Count) : Plant.Steady(power, fuel, burnup, Math.Max(1, rods.Count));
        p.Canisters = rods.Count;
        p.Automation = AutoTemp;
        if (!running)
        {
            // A reactor that's off starts shut down cleanly: every rod in, nothing tripped, no RESET needed.
            p.ShutdownBank = p.ControlBank = p.RodTarget = 0;
            p.ShutdownBankOut = p.AutoRods = false;
            if (Net.Authority) { PowerOn = true; }
        }
        if (ours)
        {
            // A new game starts cold (no pressure, pumps off) with the core empty: the fuel goes to the reactor cabinet (or the floor).
            // And dark (design/49): the battery off the bus, the ship power breaker open. The generator wakes it up.
            p.Canisters = 0;
            p.BatteryIsolated = true;
            if (Net.Authority) { ShipPower = false; }
            Item? cabinet = Item.ItemList.FirstOrDefault(i => i.Submarine == item.Submarine && i.HasTag("reactorcab".ToIdentifier()) && i.OwnInventory != null);
            foreach (Item rod in rods)
            {
                if (cabinet == null || !cabinet.OwnInventory.TryPutItem(rod, null)) { rod.Drop(null); }
            }
            // design/45: fuel to suit the class. Tier 1 LEU, bigger boats HALEU; MOX and HEU need the fuel licence upgrade.
            // Only as many as the rating needs and the rods can hold. The other vanilla rods go.
            int tier = item.Submarine?.Info.Tier ?? 1;
            Fuel start = tier >= 2 ? Fuel.HALEU : Fuel.LEU;
            int need = Math.Clamp((int)MathF.Ceiling(GetMaxOutput() / Specs[start].KW), 1, Specs[start].Margin + (Hafnium > 0 ? 1 : 0));
            var prefab = ItemPrefab.FindByIdentifier($"nuc_fuel_{start.ToString().ToLowerInvariant()}".ToIdentifier()) as ItemPrefab;
            var vanilla = rods.Where(r => VanillaRods.ContainsKey(r.Prefab.Identifier.Value)).ToList();
            for (int n = 0; n < vanilla.Count; n++)
            {
                if (n >= need) { Entity.Spawner?.AddItemToRemoveQueue(vanilla[n]); }
                else if (prefab != null) { Replace(vanilla[n], prefab, prefab.Health); }
            }
        }
        return p;
    }

    // Fuel and the plant (design/42). Xenon lives in the canisters: a new load starts from their average, and while the core
    // runs they follow it. Touching the core at power without MAINT scrams it, and a pulled canister of anything but LEU
    // blows up in the hand. With the central rod in, nothing is at power.
    List<Item>? loaded;
    bool fuelLowLogged;

    static double XenonShare(Fuel fuel) => fuel switch
    {
        Fuel.HALEU => 0.7, Fuel.HEU => 0.85, Fuel.MOX => 0.25, Fuel.ThMOX => 0.35, Fuel.FuMOX => 0.5, _ => 1,
    };

    void WatchFuel(Plant p, float deltaTime)
    {
        if (p.MaintLeft > 0 && (p.MaintLeft -= deltaTime) <= 0)
        {
            p.MaintLeft = 0;
            p.MaintCooldown = 120;
            Log("MAINT OVER");
        }
        else if (p.MaintCooldown > 0) { p.MaintCooldown = Math.Max(0, p.MaintCooldown - deltaTime); }
        if (BotMaintOff > 0f && (BotMaintOff -= deltaTime) <= 0f && p.MaintLeft > 0)
        {
            p.MaintLeft = 0;
            p.MaintCooldown = 120;
            Log("MAINT OFF");
        }
        p.XenonWorth = 2700 * XenonShare(p.Fuel) * (1 - 0.15 * p.HeavyWater);

        bool low = p.Canisters > 0 && p.Burnup > 0.8;
        if (low && !fuelLowLogged) { Log("REACTOR FUEL LOW"); }
        fuelLowLogged = low;

        var rods = Rods();
        var fuels = rods.Select(r => r.GetComponent<NucFuel>()).OfType<NucFuel>().ToList();
        swapping.RemoveWhere(i => i.Removed);  // a swap whose callback never came (queue cleared, round over) must not block for good
        if (swapping.Count > 0) { loaded = null; return; }
        if (loaded != null && rods.SequenceEqual(loaded))
        {
            foreach (NucFuel f in fuels) { f.Xenon = (float)p.Xenon; f.Iodine = (float)p.Iodine; }
            return;
        }
        // Fuel into a core that had no live canister, with the control bank still in, is a first load: the bank holds it shut down.
        bool firstFuel = loaded != null && Live(loaded.Where(r => !r.Removed).ToList()).Count == 0 && p.ControlBank <= 0.01 && !loaded.Except(rods).Any();
        if (loaded != null && p.ShutdownBank > 0.01 && !p.ReactorTripped && p.MaintLeft <= 0 && !firstFuel)
        {
            foreach (Item gone in loaded.Except(rods).Where(r => !r.Removed && FuelOf(r) != Fuel.LEU))
            {
                Log($"{FuelOf(gone).ToString().ToUpperInvariant()} PULLED AT POWER WITHOUT MAINT");
                gone.GetComponent<NucFuel>()?.Explode();
            }
            p.ReactorTripped = true;
            p.TripCause = "fuel moved at power";
            p.ShutdownBankOut = false;
        }
        bool firstLoad = loaded == null;
        loaded = rods;
        if (fuels.Count > 0)
        {
            // A running non-player reactor switching into full mode keeps its steady-state xenon rather than zeroing it.
            if (firstLoad && p.Power > 0.01 && fuels.All(f => f.Xenon == 0f && f.Iodine == 0f))
            {
                foreach (NucFuel f in fuels) { f.Xenon = (float)p.Xenon; f.Iodine = (float)p.Iodine; }
            }
            else
            {
                p.Xenon = fuels.Average(f => f.Xenon);
                p.Iodine = fuels.Average(f => f.Iodine);
            }
        }
    }

    // Only the four core slots: the blanket holds canisters too, but they don't drive the core.
    // Fuel the core isn't licensed for (design/45): the rods can't hold it and the automatic trips don't see it. It runs away
    // until someone presses SCRAM; if the rods still hold then, that fuel has melted in its cladding. Too late, and the core goes.
    public static int LicenceFor(Item rod) => FuelOf(rod) switch { Fuel.HEU => 2, Fuel.MOX or Fuel.ThMOX or Fuel.FuMOX => 1, _ => 0 };

    public bool Unlicensed(Item rod) => rod.Condition > 0f && LicenceFor(rod) > FuelLicence;

    public bool UnlicensedFuel => Rods().Any(Unlicensed);

    void WatchLicence(Plant p, float deltaTime)
    {
        var bad = Rods().Where(Unlicensed).ToList();
        if (bad.Count == 0) { p.Unlicensed = 0; return; }
        if (!p.ReactorTripped && p.Power > 0.001) { p.Unlicensed += (60 + p.Unlicensed * 0.05) * deltaTime; }
        if (!p.ReactorTripped || p.Unlicensed <= 0 || p.Melted || p.ReactivityWith(0, 0) >= 0) { return; }
        foreach (Item rod in bad)
        {
            rod.Condition = 0f;
            if (rod.GetComponent<NucFuel>() is NucFuel f) { f.Heat = 1f; }
        }
        p.FailedFuel = true;
        p.Unlicensed = 0;
        Log("UNLICENSED FUEL FAILED IN THE CORE");
    }

    // A canister in a locked channel (left there from before) does nothing until it's taken out.
    public List<Item> Rods() => Enumerable.Range(0, FuelSlots).Where(i => !SlotLocked(i)).Select(i => item.OwnInventory?.GetItemAt(i)).OfType<Item>().Where(i => i.HasTag("nuc_fuel".ToIdentifier()) || VanillaRods.ContainsKey(i.Prefab.Identifier.Value)).ToList();

    public static Fuel FuelOf(Item rod) =>
        Enum.TryParse((VanillaRods.GetValueOrDefault(rod.Prefab.Identifier.Value) ?? rod.Prefab.Identifier.Value).Replace("nuc_fuel_", ""), ignoreCase: true, out Fuel fuel) ? fuel : Fuel.LEU;

    // A burnt-out canister is dead weight: no power, no margin, no reactivity. It still sits hot in its slot, and its
    // burnup still counts (it poisons the core) until someone pulls it.
    static List<Item> Live(List<Item> rods) => rods.Where(r => r.Condition > 0f).ToList();

    void ReadFuel(Plant p)
    {
        var all = Rods();
        var rods = Live(all);
        p.Canisters = rods.Count;
        p.FuelLimit = rods.Sum(r => Specs[FuelOf(r)].KW) / Math.Max(1f, GetMaxOutput());
        p.MarginUsed = rods.Sum(r => 1.0 / MarginOf(r));
        if (all.Count == 0) { return; }
        p.Fuel = (rods.Count > 0 ? rods : all).GroupBy(FuelOf).MaxBy(g => g.Count())!.Key;
        p.Burnup = 1 - all.Average(r => r.Condition / r.MaxCondition);
        if (p.Fuel == Fuel.HEU && CoolantPumps == 0) { p.FuelLimit = Math.Min(p.FuelLimit, 0.7); }  // HEU runs hot: above 70 % it needs bigger pumps
    }

    // Vanilla rods become ours. Items can't be made or removed while the game updates them, so in a round the spawner does
    // it between frames; until then the plant counts a vanilla rod as the fuel it will become.
    static readonly HashSet<Item> swapping = [];

    void SwapVanillaRods()
    {
        foreach (Item rod in Slots(0, FuelSlots).ToList()) { SwapRod(rod); }
    }

    void SwapRod(Item rod)
    {
        if (VanillaRods.TryGetValue(rod.Prefab.Identifier.Value, out string? ours) && ItemPrefab.FindByIdentifier(ours.ToIdentifier()) is ItemPrefab prefab)
        {
            Replace(rod, prefab, rod.Condition / rod.MaxCondition * prefab.Health);
        }
    }

    // Puts a new item where the old one was: the same slot of the same container, or the same spot on the floor.
    internal static void Replace(Item old, ItemPrefab prefab, float condition, Action<Item>? setup = null)
    {
        if (old.Removed || swapping.Contains(old) || Entity.Spawner?.IsInRemoveQueue(old) == true) { return; }
        Inventory? inventory = old.ParentInventory;
        int slot = inventory?.FindIndex(old) ?? -1;
        void Place(Item fresh)
        {
            setup?.Invoke(fresh);
            if (inventory == null || !inventory.TryPutItem(fresh, slot, false, false, null)) { inventory?.TryPutItem(fresh, null); }
        }
        if (Entity.Spawner == null)
        {
            old.Drop(null);
            old.Remove();
            Place(new Item(prefab, old.WorldPosition, old.Submarine) { Condition = condition });
            return;
        }
        swapping.Add(old);
        Entity.Spawner.AddItemToRemoveQueue(old, _ => swapping.Remove(old));
        Entity.Spawner.AddItemToSpawnQueue(prefab, old.WorldPosition, old.Submarine, condition, onSpawned: Place);
    }

    public override PowerRange MinMaxPowerOut(Connection conn, float load)
    {
        if (!FullMode || Plant == null) { return base.MinMaxPowerOut(conn, load); }
        float output = (float)Plant.GridOutput * Scale;
        minUpdatePowerOut = maxUpdatePowerOut = output;
        return new PowerRange(output, output, GetMaxOutput());
    }

    // In full mode vanilla's temperature autopilot never runs: AUTO is our regulator.
    public override void UpdateAutoTemp(float speed, float deltaTime, Character? operatingCharacter = null)
    {
        if (!FullMode) { base.UpdateAutoTemp(speed, deltaTime, operatingCharacter); }
    }

    // Bots at our console don't use vanilla's routine (it would pull burnt-out canisters and stuff them in a cabinet).
    [HarmonyPatch(typeof(ReactorBase), nameof(ReactorBase.CrewAIOperate))]
    static class BotsAtOurConsole
    {
        static bool Prefix(ReactorBase __instance, Character character, AIObjectiveOperateItem objective, ref bool __result)
        {
            if (__instance is not NucReactor { FullMode: true } reactor) { return true; }
            __result = reactor.BotOperate(character, objective);
            return false;
        }
    }

    // A bot runs the plant on AUTO, regulator or not (design/48 Q2). One of us
    // at the console, or a plant one of us set up, and it leaves. It never touches the fuel here.
    bool BotOperate(Character bot, AIObjectiveOperateItem objective)
    {
        if (Net.IsClient) { return false; }
        bot.AIController.SteeringManager.Reset();
        if (Character.CharacterList.Any(c => c.IsPlayer && c.SelectedItem == item && c.TeamID == bot.TeamID))
        {
            if (bot.SelectedItem == item) { bot.SelectedItem = null; }
            bot.Speak("You have the reactor.", identifier: "nuc_reactortaken".ToIdentifier(), minDurationBetweenSimilar: 30f);
            // If explicitly ordered to operate the reactor, wait politely instead of abandoning the order so the bot resumes when the player closes the console.
            return !objective.objectiveManager.IsOrder(objective);
        }
        if (!objective.Override && !objective.objectiveManager.IsOrder(objective) && LastUserWasPlayer && LastUser?.TeamID == bot.TeamID) { return true; }
        if (objective.Option == "shutdown")
        {
            if (Plant is { ReactorTripped: false }) { Stopping = true; AutoTemp = false; }
            return true;
        }
        if (objective.SubObjectives.Any(o => o is NucBotRefuel or NucBotLoad or NucBotRepair)) { return false; }
        // Reassigned or fresh operator bot: clear stale retry lockouts so it acts right away.
        if (LastAIUser != bot)
        {
            BotRefuelAt = -999;
            BotLoadAt = -999;
        }
        // If this bot was interrupted mid-refuel while holding tongs with used fuel, finish casking it first.
        if (bot.Inventory.FindItem(i => i.GetComponent<NucTongs>()?.Held?.GetComponent<NucFuel>() is { Fissioned: true }, recursive: true) is Item loadedTongs &&
            loadedTongs.GetComponent<NucTongs>()?.Held is Item carriedUsed)
        {
            objective.AddSubObjective(new NucBotRefuel(bot, objective.objectiveManager, null, carriedUsed));
            return false;
        }
        if (Timing.TotalTime - BotRefuelAt > 60 && Rods().FirstOrDefault(r => r.Condition <= 0f) is Item dead)
        {
            objective.AddSubObjective(new NucBotRefuel(bot, objective.objectiveManager, this, dead));
            return false;
        }
        LastUser = LastAIUser = bot;
        if (Plant is not { ReactorTripped: true }) { PowerOn = true; }
        // A shut-down core short of fuel (a cold start, or after a refuel): the operator loads fresh canisters by hand, up to
        // what the boat needs and the rods can hold, before anything else. AUTO stays off meanwhile so the rods stay in.
        if (Timing.TotalTime - BotLoadAt > 60 && ShutDown && WantsFuel)
        {
            if (AutoTemp) { AutoTemp = false; }
            objective.AddSubObjective(new NucBotLoad(bot, objective.objectiveManager, this, NucBotLoad.Job.Fuel));
            return false;
        }
        if (Live(Rods()).Count == 0)
        {
            bot.Speak("The core is empty and there's no fresh fuel aboard.", identifier: "nuc_nofuel".ToIdentifier(), minDurationBetweenSimilar: 60f);
            return false;
        }
        // No good diesel can in the generator: put one in, so the plant has its backup.
        if (Timing.TotalTime - BotLoadAt > 60 && !GeneratorTanks.Any() && GeneratorSlotFree() >= 0 &&
            Item.ItemList.Any(i => i.Submarine == item.Submarine && NucBotLoad.GoodDiesel(i, this)))
        {
            objective.AddSubObjective(new NucBotLoad(bot, objective.objectiveManager, this, NucBotLoad.Job.Diesel));
            return false;
        }
        // Operator bot handles fault diagnostics, radio callouts, Engineer spare-part swaps, and post-repair TEST.
        if (FaultList.FirstOrDefault(f => f.State == 'R') is { Code: not null } repaired)
        {
            TestSystem(repaired.Code[0]);
            bot.Speak($"Reactor {repaired.Code} tested and back in service.", identifier: "nuc_fault_ok".ToIdentifier(), minDurationBetweenSimilar: 30f);
        }
        else if (FaultList.FirstOrDefault(f => f.State == 'D') is { Code: not null } detected && Timing.TotalTime - BotDiagAt > 5)
        {
            BotDiagAt = Timing.TotalTime;
            TestSystem(detected.Code[0]);
            Identify(detected.Code);
            AnnounceFault(bot, detected.Code);
        }
        else if (Timing.TotalTime - BotRepairAt > 60 && FaultList.FirstOrDefault(f => f.State == 'I' && NeedsPart(f.Code) &&
            Orders.TryGetValue(f.Code, out var ord) && ord.Trade == "ENGINEER") is { Code: not null } engPart)
        {
            objective.AddSubObjective(new NucBotRepair(bot, objective.objectiveManager, this, engPart.Code));
            return false;
        }
        if (!AutoTemp)
        {
            AutoTemp = true;
            Log($"AUTO ON BY {bot.Name.ToUpperInvariant()}");
        }
        return false;
    }

    // The bot's fuel change (NucBotRefuel): when it last gave up, and when it takes MAINT off again. BotLoadAt / BotRepairAt:
    // when a load or repair job last gave up. BotDiagAt: rate-limit automatic fault diagnosis.
    public double BotRefuelAt = -999, BotLoadAt = -999, BotRepairAt = -999, BotDiagAt = -999;
    public float BotMaintOff;
    double botResetAt = -999;
    float tripAge;
    string botResetCause = "";
    bool botResetHeld;

    void ClearBotReset()
    {
        botResetAt = -999;
        botResetCause = "";
        botResetHeld = false;
    }

    // Every rod in: the central rod and the bank. Fuel can go in by hand.
    public bool ShutDown => Plant is Plant p && p.ShutdownBank <= 0.01 && p.ControlBank <= 0.01;

    // The core still wants a canister: its live ones can't carry the boat's full output, a channel is free, and rod margin has room.
    public bool WantsFuel => Live(Rods()).Sum(r => Specs[FuelOf(r)].KW) < GetMaxOutput() &&
        Live(Rods()).Sum(r => 1.0 / MarginOf(r)) < 0.999 && FreeCoreSlot() >= 0;

    // This canister fits the rods' margin on top of the live ones (burnt-out ones don't count).
    public bool HasMarginFor(Item fresh) => Live(Rods()).Sum(r => 1.0 / MarginOf(r)) + 1.0 / MarginOf(fresh) <= 1.0001;

    public int FreeCoreSlot() => Enumerable.Range(0, FuelSlots).FirstOrDefault(i => !SlotLocked(i) && item.OwnInventory?.GetItemAt(i) == null, -1);

    // A generator slot that's open and empty, or holds an empty can.
    public int GeneratorSlotFree() => Enumerable.Range(GeneratorSlot, 1 + GeneratorLevel)
        .FirstOrDefault(i => !SlotLocked(i) && (item.OwnInventory?.GetItemAt(i) is not Item can || can.Condition <= 0f), -1);

    // The nearest sound cask on this boat with room for the canister, not past the fissile limit, not being carried.
    public static Item? CaskFor(Item fuel, Vector2 from) => Item.ItemList
        .Where(c => c.Submarine == fuel.Submarine && c.HasTag("nuc_cask".ToIdentifier()) && c.Condition > 10f && c.ParentInventory == null &&
            c.OwnInventory?.CanBePut(fuel) == true && NucFuel.Fissile(c) + NucFuel.FissileOf(fuel) <= NucFuel.CaskLimit)
        .OrderBy(c => Vector2.DistanceSquared(c.WorldPosition, from)).FirstOrDefault();

    // Vanilla bots never load or unload our core: the operator does it by the book in NucBotRefuel.
    protected override bool NeedMoreFuel(float minimumOutputRatio, float minCondition = 0) => !FullMode && base.NeedMoreFuel(minimumOutputRatio, minCondition);

    public override bool TooMuchFuel() => !FullMode && base.TooMuchFuel();

    public override void UpdateBroken(float deltaTime, Camera cam)
    {
        base.UpdateBroken(deltaTime, cam);
        if (FullMode && Plant != null)
        {
            // A dead core still has decay heat and radiation; it runs at the plant's own 20 steps a second.
            ReadFuel(Plant);
            if (Net.Authority) { WatchFuel(Plant, deltaTime); WatchLicence(Plant, deltaTime); }
            stepTimer = Math.Min(stepTimer + deltaTime, 0.5f);
            while (stepTimer >= Plant.Dt)
            {
                Plant.Step();
                stepTimer -= (float)Plant.Dt;
            }
            UpdateSystems(Plant, deltaTime);
            CheckMeltdown(Plant);
        }
    }
}
