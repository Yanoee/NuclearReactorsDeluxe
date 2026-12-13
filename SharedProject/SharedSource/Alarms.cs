using ReactorSim;

namespace NuclearReactorsDeluxe;

// The annunciator: eight big tiles on the main screen, the full board of 20 on the ALARMS page,
// and the one-line advice that says what to do next. Each tile is an AlarmPoint on the reactor (NucReactor.Board): it
// comes in when On holds, and goes out only when Still no longer does, so a value on a limit doesn't chatter. White tiles
// are status lamps: lit while true, nothing to acknowledge, nothing in the log.
public static class Alarms
{
    public enum Level { Red, Amber, White }

    public static readonly (string Name, Level Level, Func<NucReactor, Plant, bool> On)[] Main =
    [
        ("OVERHEAT", Level.Red, (_, p) => p.HotCladTemp > 630 || p.SubcoolingMargin < 10 || p.THot > 325),
        ("COOLANT LOW", Level.Amber, (_, p) => (p.Flow < 0.7 && p.Power > 0.15) || p.SteamGeneratorLevel < 25 || p.CoreWater < 0.95),
        ("SCRAM", Level.Red, (_, p) => p.ReactorTripped),
        ("FUEL LOW", Level.Amber, (_, p) => p.Canisters == 0 || p.Burnup > 0.8),
        ("TURBINE TRIP", Level.Red, (_, p) => TurbineTrip(p)),
        ("PUMP POWER", Level.Amber, (r, p) => r.PowerSource is "REACTOR BATTERY" or "NONE"),
        ("RADIATION", Level.Red, (r, p) => p.FailedFuel || r.RoomRate > 1f),
        ("FIRE", Level.Red, (r, _) => r.Item.CurrentHull?.FireSources.Count > 0 || r.SuppressionCountdown >= 0f),
    ];

    public static readonly (string Name, Level Level, Func<Plant, bool> On, Func<Plant, bool> Still)[] Tiles =
    [
        ("SCRAM", Level.Red, p => p.ReactorTripped, p => p.ReactorTripped),
        ("HIGH POWER", Level.Red, p => p.Power > 1.05, p => p.Power > 1.0),
        ("HIGH SUR", Level.Red, p => p.StartupRate > 4 && p.ShutdownBank > 0.01 && p.Power is > 1e-6 and < 0.10,
            p => p.StartupRate > 3 && p.ShutdownBank > 0.01 && p.Power is > 1e-6 and < 0.10),
        ("ROD BLOCK", Level.White, p => p.RodBlock && !p.Automation && p.RodTarget > p.ControlBank + 0.01, p => p.RodBlock && !p.Automation),
        ("LOW FLOW", Level.Red, p => p.Flow < 0.7 && p.Power > 0.15, p => p.Flow < 0.75 && p.Power > 0.12),
        ("PZR PRESSURE", Level.Amber, p => p.PrimaryPressure > 16.2 || (p.PrimaryPressure < 14 && p.SafetyInjectionArmed),
            p => p.PrimaryPressure > 16.0 || (p.PrimaryPressure < 14.2 && p.SafetyInjectionArmed)),
        ("PORV OPEN", Level.Red, p => p.ReliefValveOpen, p => p.ReliefValveOpen),
        ("LOW SUBCOOL", Level.Red, p => p.SubcoolingMargin < 10, p => p.SubcoolingMargin < 12),
        ("HIGH TEMP", Level.Red, p => p.HotCladTemp > 630, p => p.HotCladTemp > 620),
        ("TURBINE TRIP", Level.Red, TurbineTrip, TurbineTrip),
        ("TURBINE OFF", Level.White, p => p.TurbineTripped && !TurbineTrip(p), p => p.TurbineTripped && !TurbineTrip(p)),
        ("TURBINE RUNBACK", Level.Amber, p => p.TurbineRunback, p => p.TurbineRunback),
        ("PRE-TRIP", Level.Red, p => p.PreTrip != "", p => p.PreTrip != ""),
        ("PLANT FAULT", Level.Amber, p => p.FaultDetected, p => p.FaultDetected),
        ("ON ACCUMULATOR", Level.White, p => p.OnAccumulator, p => p.OnAccumulator),
        ("ACCUMULATOR LOW", Level.Red, p => p.OnAccumulator && p.AccumulatorSeconds < 30, p => p.OnAccumulator && p.AccumulatorSeconds < 35),
        ("SG LEVEL LOW", Level.Amber, p => p.SteamGeneratorLevel < 25, p => p.SteamGeneratorLevel < 28),
        ("STEAM DUMP OPEN", Level.White, p => p.SteamDump > 0.05, p => p.SteamDump > 0.02),
        ("HIGH VOLTS", Level.Red, p => p.Voltage > 1.3, p => p.Voltage > 1.25),
        ("ON BATTERY", Level.Amber, p => (p.TurbineTripped || p.Omega < 0.9) && !p.ExternalPower && p.Battery > 0 && !p.BatteryIsolated,
            p => (p.TurbineTripped || p.Omega < 0.92) && !p.ExternalPower && p.Battery > 0 && !p.BatteryIsolated),
        ("BATTERY LOW", Level.Red, p => p.Battery < 0.25 && (p.TurbineTripped || p.Omega < 0.9) && !p.ExternalPower && !p.BatteryIsolated,
            p => p.Battery < 0.3 && (p.TurbineTripped || p.Omega < 0.92) && !p.ExternalPower && !p.BatteryIsolated),
        ("SAFETY INJECTION", Level.Red, p => p.SafetyInjection, p => p.SafetyInjection),
        ("FAILED FUEL", Level.Red, p => p.FailedFuel, p => p.FailedFuel),
        ("XENON TRANSIENT", Level.White, p => p.ReactorTripped && p.Canisters > 0 && p.SpareReactivity < 500, p => p.ReactorTripped && p.Canisters > 0 && p.SpareReactivity < 550),
        ("LOW FUEL", Level.Amber, p => p.Burnup > 0.8 || p.Canisters == 0, p => p.Burnup > 0.8 || p.Canisters == 0),
        ("NO MARGIN", Level.Red, p => p.MarginUsed > 1.01, p => p.MarginUsed > 1.01),
        ("MAINT", Level.White, p => p.MaintLeft > 0, p => p.MaintLeft > 0),
        ("DIRTY COOLANT", Level.Amber, p => p.Dirt > 0.5 || p.Infected, p => p.Dirt > 0.45 || p.Infected),
        ("BATTLE SHORT", Level.White, p => p.TripsBypassed, p => p.TripsBypassed),
    ];

    public static int Index(string name) => Array.FindIndex(Tiles, t => t.Name == name);

    // A real trip, with its cause. A turbine that was never started, or stopped by hand, is only OFF.
    public static bool TurbineTrip(Plant p) => p.TurbineTripped && p.TurbineTripCause is not ("" or "tripped by hand" or "normal stop" or "main steam valve shut");

    public static string PreTripText(Plant p) => $"{p.PreTrip.ToUpperInvariant()}: SCRAM IN {Math.Max(0, p.PreTripLeft):0} S";

    // The SCRAM lamp (design/49): 0 dark, 1 close to a trip that has no countdown, 2 a pre-trip counting down, 3 scrammed.
    public enum Lamp { Off, Near, PreTrip, Tripped }

    public static Lamp ScramLamp(Plant p) =>
        p.ReactorTripped ? Lamp.Tripped : p.PreTrip != "" ? Lamp.PreTrip :
        !p.ProtectionDisabled && (p.Power > 1.05 || p.Power > p.PowerCap + 0.05 || p.StartupRate > 4 && p.Power is > 1e-6 and < 0.10 ||
            p.HeatRemovalMargin < 1.25 && !p.TripsBypassed) ? Lamp.Near : Lamp.Off;

    // Heat in (the core) against heat out (the turbine, the steam dump and losses), in % of rated heat.
    public static double HeatIn(Plant p) => p.CoreHeat / Plant.RatedHeat * 100;

    public static double HeatOut(Plant p) => (p.TurbineHeat + p.DumpHeat + Math.Max(0, p.SteamGeneratorHeat - p.TurbineHeat - p.DumpHeat)) / Plant.RatedHeat * 100;

    static string PreTripHint(string cause) => cause switch
    {
        "low coolant flow" => ". PUMPS TO FAST, FLOW LEVER UP",
        "high primary pressure" => ". LOWER THE RODS",
        "low primary pressure" => ". POWER UNDER 5 %",
        "high T-hot" => ". LOWER THE RODS OR RAISE FLOW",
        "low heat removal margin" => ". LOWER THE RODS, FLOW UP",
        _ => ". CHECK THE FEED, LOWER THE RODS",
    };

    static string Minutes(Plant p) => p.XenonWait() switch { < 0 => "HALF AN HOUR OR MORE", < 60 => "A MINUTE", var s => $"{Math.Ceiling(s / 60):0} MIN" };

    // Advice codes (design/37): the console shows only the code and a word, ADV <code> at SKALA reads it.
    // A system letter, 0 and a small letter; advice for a fault carries the fault's own code (T1a, T1b).
    // The first one whose When holds is the advice. Urgent ones flash and replace the shown one at once.
    public record Tip(string Code, string Title, bool Urgent, Func<NucReactor, Plant, bool> When, Func<NucReactor, Plant, string> Text);

    static bool Manual(Plant p) => !p.Automation && p.TurbineTripped;

    public static readonly Tip[] Tips =
    [
        new("H0a", "CORE MELTED", true, (_, p) => p.Melted, (_, _) => "LEAVE THE COMPARTMENT, CLOSE THE DOORS, SET CIRCLE WILLIAM"),
        new("H0b", "WRECKED", true, (r, _) => r.Wrecked, (_, _) => "REPAIR IT (SCREWDRIVER) FOR LIMP MODE. FULL FIX AT AN OUTPOST"),
        new("C0a", "FUEL MELTING", true, (_, p) => p.FuelDamage > 0, (_, _) => "COOL IT NOW: PUMPS ON, FLOW UP. LAST RESORT: SEA FLOOD"),
        new("C0b", "FUEL OVERHEAT", true, (_, p) => p.OverheatTime > 0 && !p.FailedFuel,
            (_, p) => $"DAMAGE IN {Math.Max(0, 20 - p.OverheatTime):0} S. SCRAM OR RODS DOWN, PUMPS FAST"),
        new("H0c", "SUPPRESSION", true, (r, _) => r.SuppressionCountdown >= 0, (r, _) => $"AGENT IN {r.SuppressionCountdown:0} S: GET OUT OF THE ROOM"),
        new("F0d", "NO LICENCE", true, (r, _) => r.UnlicensedFuel, (r, p) => !p.ReactorTripped && p.Power > 0.001
            ? "UNLICENSED FUEL RUNNING AWAY: SCRAM NOW" : "THIS CORE ISN'T LICENSED FOR THAT FUEL: PULL IT IN MAINT (FUEL LICENCE UPGRADE)"),
        new("H0f", "HOT FUEL WET", true, (r, _) => NucFuel.WetIn(r.Item.Submarine), (_, _) => "HOT FUEL IN WATER: STEAM EXPLOSION COMING. GET CLEAR, THEN CLASS D ON THE FIRE"),
        new("E0a", "PUMPS DEAD", true, (r, _) => r.PowerSource == "NONE", (r, _) => r.ShipPower ? "NO POWER FOR THE PUMPS: START THE EMERGENCY GENERATOR (DIESEL)" : "NO POWER FOR THE PUMPS: START THE EMERGENCY GENERATOR, OR SHUT THE SHIP POWER BREAKER (DOOR C)"),
        new("E0b", "LAST BATTERY", true, (r, p) => r.PowerSource == "REACTOR BATTERY" && p.Battery < 0.5,
            (_, p) => $"PUMPS ON THE LAST BATTERY ({p.Battery * 100:0} %): START THE GENERATOR OR RESTART"),
        new("F0a", "NO FUEL", false, (_, p) => p.Canisters == 0 && p.ExchangeLeft <= 0, (_, _) => "LOAD A FUEL CANISTER"),
        new("W0a", "EXCHANGE", true, (_, p) => p.ExchangeLeft > 0, (_, p) => $"COOLANT GOING OVER THE SIDE, {p.ExchangeLeft:0} S. DIVERS KEEP CLEAR"),
        new("F0b", "NO MARGIN", true, (_, p) => p.MarginUsed > 1.01, (_, _) => "MORE FUEL THAN THE RODS HOLD: RUNS HOT AND WEARS. PULL ONE IN MAINT"),
        new("P0a", "PUMPS OFF", false, (_, p) => p.TurbineTripped && p.PumpFlow.Sum() < 0.05, (_, _) => "SET PUMPS A AND B TO FAST"),
        new("X0a", "BORON", false, (_, p) => p.Power < 0.01 && p.Boron < -200,
            (_, p) => $"BORON FROM SAFETY INJECTION: {(p.SafetyInjection ? "WAIT FOR 14 MPA (HEATERS ON)" : "WASHING OUT")}, ABOUT {Minutes(p)}"),
        new("X0b", "XENON", false, (_, p) => p.Power < 0.01 && p.SpareReactivity < 300,
            (_, p) => $"THE CORE CAN'T GO CRITICAL FOR ABOUT {Minutes(p)}. PUMPS TO SLOW AND WAIT"),
        new("R0a", "SCRAM", true, (_, p) => p.ReactorTripped, (_, p) => $"SCRAM ({p.TripCause.ToUpperInvariant()}): FIX THE CAUSE, PRESS RESET"),
        new("R0b", "PRE-TRIP", true, (_, p) => p.PreTrip != "", (_, p) => PreTripText(p) + PreTripHint(p.PreTrip)),
        new("T0a", "ACCUM LOW", true, (_, p) => p.OnAccumulator && p.AccumulatorSeconds < 30,
            (_, p) => $"TURBINE TRIP IN {Math.Max(0, p.AccumulatorSeconds):0} S"),
        new("T0b", "ON ACCUM", false, (_, p) => p.OnAccumulator,
            (_, p) => $"{p.AccumulatorSeconds:0} S LEFT: GET THE CORE BACK UP OR START THE GENERATOR"),
        new("H0d", "FAILED FUEL", true, (_, p) => p.FailedFuel, (_, _) => "COOLANT IS RADIOACTIVE. HAZMAT SUITS, KEEP AWAY"),
        new("FAULT", "", false, (r, _) => r.FaultTip() != null, (_, _) => ""),
        new("T0c", "STOP VALVE", false, (_, p) => p.InletShut && p.SteamLeak != 1, (_, _) => "MAIN STEAM STOP VALVE SHUT: OPEN IT ON THE SWITCHBOARD, DOOR B"),
        new("T0d", "CROSSOVER", false, (_, p) => p.CrossoverShut && p.SteamLeak != 2, (_, _) => "CROSSOVER VALVE SHUT: OPEN IT ON THE SWITCHBOARD FOR FULL OUTPUT"),
        new("T0e", "RUNBACK", false, (_, p) => p.TurbineRunback, (_, _) => "SHORT OF STEAM. RAISE THE RODS OR LOWER THE TURBINE LEVER"),
        new("R0c", "FAST RISE", true, (r, _) => r.Board[Index("HIGH SUR")].Active, (_, _) => "POWER RISING TOO FAST: LOWER THE RODS A LITTLE (TRIP AT 5 DPM)"),
        new("R0d", "ROD BLOCK", false, (r, _) => r.Board[Index("ROD BLOCK")].Active, (_, _) => "POWER RISING FAST, THE RODS WAIT. HOLD THE LEVER"),
        new("E0c", "HIGH VOLTS", true, (_, p) => p.Voltage > 1.3, (_, _) => "LOWER THE TURBINE LEVER"),
        new("F0c", "FUEL SHORT", false, (_, p) => !p.TurbineTripped && p.Voltage < 0.95 && p.FuelLimit < 0.98 && p.Throttle >= 1.04 * p.FuelLimit,
            (_, p) => $"THE FUEL CARRIES {p.FuelLimit * 100:0} % OF FULL OUTPUT: MORE OR BETTER FUEL"),
        new("W0b", "DIRTY WATER", false, (_, p) => p.Dirt > 0.5 || p.Infected,
            (_, p) => p.Infected && !p.Cleaned ? "BALLAST FLORA IN THE LOOP: REACTOR CLEANER, THEN EXCHANGE" : $"COOLANT {p.Dirt * 100:0} % DIRTY: EXCHANGE IT (SKALA EXCHANGE)"),
        new("E0d", "LOW VOLTS", false, (_, p) => !p.TurbineTripped && p.Voltage < 0.9 && p.Omega > 0.9, (_, _) => "NOT ENOUGH POWER: RAISE THE RODS"),
        new("T0f", "STEAM LEAK", false, (_, p) => p.SteamLeaking, (_, _) => "SHUT ITS VALVE ON THE SWITCHBOARD (ID THE CODE AT SKALA), THEN WRENCH IT AT THE TURBINE"),
        new("T0g", "STEAM READY", false, (_, p) => p.CanStartTurbine, (_, p) => $"START THE TURBINE{(p.Automation ? "" : ", THEN AUTO ON")}"),
        new("C0c", "NEAR BOILING", false, (_, p) => p.SubcoolingMargin < 20 && p.Power > 0.005, (_, _) => "LOWER THE RODS, LET THE PRESSURE CATCH UP"),
        new("R0e", "SHUT DOWN", false, (_, p) => !p.ShutdownBankOut && !p.Automation, (_, _) => "CENTRAL ROD OUT, THEN RAISE THE RODS (OR AUTO ON)"),
        new("R0f", "CTR ROD", false, (_, p) => p.ShutdownBank < 1 && !p.Automation, (_, _) => "THE CENTRAL ROD IS COMING OUT. THE RODS LEVER UNLOCKS WHEN IT'S ALL THE WAY OUT"),
        new("C0d", "PRESSURIZING", false, (_, p) => Manual(p) && p.PrimaryPressure < 13 && p.Power > 0.04,
            (_, p) => $"{p.PrimaryPressure:0.0} OF 13 MPA: LOWER THE RODS, POWER UNDER 5 %"),
        new("R0g", "SUBCRITICAL", false, (_, p) => Manual(p) && p.Reactivity < 0 && p.Power < 0.02, (_, _) => "RAISE THE RODS UNTIL POWER CLIMBS"),
        new("C0e", "PRESSURIZING", false, (_, p) => Manual(p) && p.PrimaryPressure < 13, (_, p) => $"{p.PrimaryPressure:0.0} OF 13 MPA: HOLD THE RODS, POWER UNDER 5 %"),
        new("C0f", "HEAT UP", false, (_, p) => Manual(p) && p.TAvg < 275 && p.Power > 0.88, (_, p) => $"{p.TAvg:0} °C AND OVER 80 %: LOWER THE RODS A LITTLE"),
        new("R0h", "CLIMBING", false, (_, p) => Manual(p) && p.TAvg < 275 && p.StartupRate > 1, (_, p) => $"POWER {p.Power * 100:0.0} % AND CLIMBING: HOLD THE RODS"),
        new("C0g", "HEAT UP", false, (_, p) => Manual(p) && p.TAvg < 275 && p.Power < 0.55, (_, p) => $"{p.TAvg:0} °C: RAISE THE RODS A LITTLE, POWER TO 60-80 %"),
        new("C0h", "HEAT UP", false, (_, p) => Manual(p) && p.TAvg < 275 && p.Power >= 0.55, (_, p) => $"{p.TAvg:0} °C: HOLD POWER AT 60-80 % UNTIL 275 °C"),
        new("C0i", "NEARLY HOT", false, (_, p) => Manual(p) && p.TAvg >= 275, (_, p) => $"{p.TAvg:0} °C: THE TURBINE STARTS ABOVE 285 °C"),
        new("C0j", "HEAT IN > OUT", false, (_, p) => !p.Automation && p.THot > 315, (_, _) => "LOWER THE RODS OR RAISE COOLANT FLOW"),
        new("C0k", "TOO COLD", false, (_, p) => !p.Automation && p.TAvg < 292 && p.Power > 0.02, (_, _) => "TOO COLD FOR THE LOAD: RAISE THE RODS"),
        new("R0i", "AUTO START", false, (_, p) => p.Automation && p.TurbineTripped, (_, _) => "RODS COMING OUT, THE TURBINE STARTS ON ITS OWN AT 285 °C"),
        new("H0e", "LIMP MODE", false, (r, _) => r.LimpMode, (_, _) => "20 % MAX. GET TO AN OUTPOST FOR REPAIRS"),
    ];

    // Every advice that holds now, most urgent first.
    public static IEnumerable<(string Code, string Title, string Text, bool Urgent)> AllAdvice(NucReactor r, Plant p)
    {
        foreach (var tip in Tips)
        {
            if (!tip.When(r, p)) { continue; }
            if (tip.Code == "FAULT") { var f = r.FaultTip()!.Value; yield return (f.Code, f.Title, f.Text, false); }
            else { yield return (tip.Code, tip.Title, tip.Text(r, p), tip.Urgent); }
        }
    }

    // The advice now: its code, its word and its text. Code "" means nothing to do.
    public static (string Code, string Title, string Text, bool Urgent) Advice(NucReactor r, Plant p)
    {
        foreach (var a in AllAdvice(r, p)) { return a; }
        return ("", "NORMAL", "NOTHING TO DO", false);
    }

    // ADV <code> at SKALA. The live advice reads with its numbers; another known code reads too, so a code
    // written down earlier can still be looked up. ADV ALL lists everything that holds now.
    public static string Read(NucReactor r, Plant p, string code)
    {
        if (code.Equals("ALL", StringComparison.OrdinalIgnoreCase))
        {
            var all = AllAdvice(r, p).Select(a => $"{a.Code} {a.Title}: {a.Text}").ToList();
            return all.Count == 0 ? "NO ADVICE. PLANT NORMAL" : string.Join("\n", all);
        }
        var now = Advice(r, p);
        if (code == "" || code.Equals(now.Code, StringComparison.OrdinalIgnoreCase))
        {
            return now.Code == "" ? "NO ADVICE. PLANT NORMAL" : $"{now.Code} {now.Title}: {now.Text}";
        }
        if (Tips.FirstOrDefault(t => t.Code.Equals(code, StringComparison.OrdinalIgnoreCase) && t.Code != "FAULT") is Tip tip)
        {
            return $"{tip.Code} {tip.Title}: {tip.Text(r, p)}" + (tip.When(r, p) ? "" : " (NOT NOW)");
        }
        return NucReactor.FaultTipFor(code) ?? $"NO ADVICE CODE {code.ToUpperInvariant()}";
    }
}
