namespace ReactorSim;

public enum Fuel { LEU, HALEU, HEU, MOX, ThMOX, FuMOX }
public enum PumpSpeed { Off, Slow, Fast }

// The Compact naval PWR from design/02: 18 MWt, 5,400 kW gross. Plain C#, no game code, 20 fixed steps per second.
// Everything is a public field so a save is just the object serialized, and the game can show any value on a gauge.
public class Plant
{
    public const double Dt = 0.05;
    public const double RatedHeat = 18;        // MW
    public const double RatedElectric = 5400;  // kW

    // ---- Tunables (would be XML attributes in game) ----
    public double LambdaRising = 0.08;         // 1/s, one-group precursor constant for rising power
    public double LambdaDeep = 0.01;           // 1/s, approached far below critical: gives the real -80 s period after a trip
    public double NeutronSource = 1e-9;        // keeps a shut-down core visible on the source range
    public double ShutdownBankWorth = 2000, ControlBankWorth = 13500;  // the control bank alone holds any core shut down, even cold: the central rod never makes it critical
    public double DopplerCoefficient = -2.5;   // pcm/°C of average fuel temperature above 300 °C
    public double ModeratorCoefficient = -10;  // pcm/°C at 300 °C, fading to 0 at 20 °C (cold water is a weak moderator brake)
    public double VoidCoefficient = -50;       // pcm per % void
    public double XenonWorth = 2700;           // pcm at equilibrium, 100 % power
    public double IodineHalfLife = 264, XenonHalfLife = 360;  // s (real 6.6 h and 9.1 h, ~90x faster)
    public double XenonBurnout = 4.2;          // neutron burn-up of xenon at 100 % power, relative to its decay
    public double DirectXenonYield = 0.05;
    public double[] DecayHeatShare = [0.049, 0.0085, 0.0075];  // of rated heat, 6.5 % in total
    public double[] DecayHeatTime = [3.8, 146, 4000];          // s
    public double FuelHeatCapacity = 0.115, FuelConductance = 0.0383;  // MJ/°C, MW/°C (pellet to cladding)
    public double CoreWaterHeatCapacity = 0.25, LoopHeatCapacity = 3; // MJ/°C
    public double CladdingCooling = 0.6;       // MW/°C at full flow (film), falls with flow
    public double FilmBoilingCooling = 0.005, SteamCooling = 0.00005;
    public double FlowConductance = RatedHeat / 35;  // MW/°C at full flow: 35 °C across the core at 100 %
    public double HotRodFactor = 2.5, HotPelletFactor = 1.8;
    public double CoreBoilOffEnergy = 65;      // MJ to boil the water around the core dry (when nothing flows)
    public double SteamGeneratorConductance = 0.6;  // MW/°C at full flow
    public double SteamHeatCapacity = 20;      // MJ per MPa
    public double SteamDumpCapacity = 1.0;     // fraction of full steam flow
    public double Efficiency = 0.30;
    public double BatteryCapacity = 300;       // MJ: ~13 min of house load with fast pumps, ~24 min with slow
    public double SteamGeneratorInventory = 10; // s of full-power steaming that boils a full steam generator dry
    public double RotorInertia = 6;            // s (H)
    public double GovernorRate = 0.05, AutoRodSpeed = 0.0014;    // per second
    public bool NaturalCirculation = true;

    // ---- Controls ----
    public Fuel Fuel = Fuel.LEU;
    public bool ShutdownBankOut;
    public int ControlBankMove;                // -1 insert, 0 hold, +1 withdraw (manual, 1 %/s)
    public double RodTarget = -1;              // the rod lever: where the control bank should go (0..1); below 0 = not used
    public double FlowValve = 1;               // the coolant flow lever: 0..1 of what the pumps can push
    public double TurbineLimit = 1;            // the turbine lever, 0..1 of the valve's travel: the governor never opens it past this
    public double PumpBoost = 1;               // coolant pump upgrades: more flow at FAST
    public bool ExternalPower;                 // the sub's batteries or the emergency generator carry the plant's own machines
    public bool Flooded;                       // the sea flood valve was opened: the core is drowned in borated sea water, for good
    public double PowerCap = 9;                // limp mode after a wreck: trips above this power
    public double SteamGeneratorFouling;       // fault: silt in the steam generator, 0..0.6 less heat transfer
    public bool StickyRods, WornPumpBearing;   // faults: rods move at half speed; pump B gives 70 % at FAST
    public bool StuckRod, GovernorHunting, LowVacuum, TurbineBearing;  // faults: one rod stays put (3 % less bank worth); speed swings ±3 %; output -25 %; output -15 %
    public int SteamLeak;                      // fault: 1 a leak on the main steam line, 2 on the crossover pipe
    public bool InletShut, CrossoverShut;      // the turbine's two hand valves: the main steam stop valve and the crossover valve
    public double Blanket;                     // pcm soaked up by canisters in the breeder blanket
    public double Unlicensed;                  // pcm from fuel the core isn't licensed for (design/45): grows while it runs; the automatic trips miss it
    public double MarginUsed;                  // share of the rods' hold the canisters take (1 = all of it): past 1 the core runs hot and wild
    public double FuelLimit = 9;               // share of full output the loaded canisters can carry: the turbine valve opens no further
    public int HeavyWater;                     // heavy water canisters beside the core: a little more reactivity
    public double Dirt;                        // 0..1 crud in the coolant: output falls, 40 % less at 80 % dirty
    public double MaintLeft, MaintCooldown;    // s: MAINT (fuel may be moved at power) and the wait before it can be set again
    public bool Infected, Cleaned;             // ballast flora in the loop; reactor cleaner poured in (the exchange can clear it)
    public double Tritium;                     // 0..1 in the coolant, from heavy water beside the core
    public double ExchangeLeft;                // s left of a coolant exchange
    public double CartridgeLife = 1;           // the coolant cleanup cartridge: 0 = spent, the activity stays in the water
    public bool Automation;                    // the AUTO switch: start-up, rods, turbine and pumps
    public double TAvgSetpoint = 300;          // AUTO holds T-avg here (SKALA: AUTO TAVG 290-310)
    public double AccumulatorSize;             // s of full-power steam the accumulator upgrade holds (0 = not fitted)
    public bool AccumulatorHold;               // HOLD: the accumulator keeps its charge, neither fills nor feeds
    public bool AutoRods, Governor = true, AutoPressure = true, AutoFeed = true, AuxiliaryFeed = true;
    public PumpSpeed[] Pumps = [PumpSpeed.Fast, PumpSpeed.Fast];
    public double ThrottleCommand;             // manual throttle when the governor is off
    public double Overdrive = 1;               // 1.0 - 1.2: voltage the governor aims for
    public double GridLoad;                    // kW the sub draws (house load comes on top)
    public bool SteamDumpBroken, ScramButton;
    public bool TripsBypassed, InterlocksBypassed;  // battle short / sabotage
    public bool ProtectionDisabled;            // test only: a broken RPS that doesn't fail safe

    // ---- State ----
    public double Time;
    public double Burnup;                      // 0..1, core average
    public int Canisters = 1;                  // fuel canisters in the core (0-4). One is enough for full power
    public double Battery = 1;                 // 0..1, runs the pumps, feed and heaters while the turbine is off
    public bool BatteryIsolated;               // a new boat's battery sits off the bus, full, until the generator first runs
    public int DumpMode;                       // steam dump V.3: 0 auto, 1 open, 2 shut
    public bool FailedFuel;                    // cladding broke somewhere: coolant turns radioactive
    public double FuelDamage;                  // 0..1, 1 = the core has melted
    public double OverheatTime;                // s the cladding has been past 800 °C; nothing breaks for the first 20
    public double ShutdownBank, ControlBank;   // 0 = in, 1 = out
    public double Precursors;                  // normalized: equals Power when critical
    public double Iodine, Xenon;               // Xenon = 1 at equilibrium at 100 %
    public double[] DecayHeat = [0, 0, 0];     // fractions of rated heat
    public double FuelTemp = 300, CoreTemp = 300, LoopTemp = 300;  // °C
    public double CoreWater = 1;               // 1 = core covered
    public double Void;                        // %
    public double Boron;                       // pcm (negative)
    public double FuelSeated = double.NaN;     // pcm the core has taken from its fuel: a canister going in or out settles over about a minute
    public double[] PumpFlow = [0.5, 0.5];
    public double SteamPressure = 8.5, SteamGeneratorLevel = 50;
    public double PrimaryPressure = 15.5;
    public double PressurizerTemp = 344.8;     // °C of the pressurizer's steam bubble: its boiling pressure is the most the loop can hold
    public bool ReliefValveOpen, SafetyInjection, SafetyInjectionArmed = true;  // armed once the plant has been above 14 MPa
    public double Throttle, MechanicalPower, Omega = 1;  // pu
    public bool ReactorTripped, TurbineTripped = true;
    public string TripCause = "", TurbineTripCause = "";  // first out: the reactor's, and the turbine's own
    public string PreTrip = "";                // a trip condition counting down to a scram, so the operator can still act
    public double PreTripLeft;                 // s
    public bool TurbineRunback;                // the governor is closing the valve: steam or T-avg too low
    public double Accumulator;                 // 0..1 charge of the steam accumulator
    public bool OnAccumulator;                 // steam generator isolated, the turbine runs on stored steam
    public double TurbineLowTime, ChargeHeat;  // s below the turbine trip limits; MW going into the accumulator
    public bool FaultDetected;                 // the game has a plant fault not yet repaired (the PLANT FAULT tile)
    public double OverdriveHeat;               // 0..1, at 1 overdrive is locked out until it cools to 0.2
    public double PreviousTAvg = 300, TAvgRate;
    public bool OverdriveCooling;
    public bool Melted => FuelDamage >= 1;
    public double StartupRate;                 // decades per minute, filtered like a real meter

    // ---- Results of the last step (gauges) ----
    public double Power, Reactivity, RodReactivity, DopplerReactivity, ModeratorReactivity, XenonReactivity, VoidReactivity, FuelReactivity;
    public double CoreHeat, CladTemp, HotCladTemp, HotPelletTemp, Flow, HeatRemovalMargin, SubcoolingMargin;
    public double SteamGeneratorHeat, TurbineHeat, DumpHeat, SteamDump;
    public double Surge, Spray;                // pressurizer: MPa/s the loop swells into it (+) or draws out (-); spray 0..0.3
    public double ElectricOutput, GridOutput, Voltage, HouseLoad;  // kW; GridOutput is what's left for the sub

    public double TAvg => (CoreTemp + LoopTemp) / 2;
    public double THot => CoreTemp;
    public double TCold => LoopTemp;

    // The accumulator's pressure falls as it empties: 8.5 MPa full, 3.5 MPa (turbine trip) at 9 %.
    public double AccumulatorPressure => 3 + 5.5 * Accumulator;
    public bool AccumulatorReady => AccumulatorSize > 0 && !AccumulatorHold && AccumulatorPressure > 4.5;
    public double AccumulatorSeconds => (Accumulator - 0.5 / 5.5) * AccumulatorSize * RatedHeat / Math.Max(TurbineHeat, 0.5);
    double RunbackTAvg => LowVacuum ? 290 : 285;
    double RunbackSteam => LowVacuum ? 4.5 : 4;

    static double Saturation(double[,] table, double pressure)
    {
        int last = table.GetLength(0) - 1;
        if (pressure <= table[0, 0]) { return table[0, 1]; }
        for (int i = 1; i <= last; i++)
        {
            if (pressure <= table[i, 0])
            {
                double f = (pressure - table[i - 1, 0]) / (table[i, 0] - table[i - 1, 0]);
                return table[i - 1, 1] + f * (table[i, 1] - table[i - 1, 1]);
            }
        }
        return table[last, 1];
    }

    // Water boils at (MPa, °C)
    static readonly double[,] SaturationTable =
    {
        { 0.1, 100 }, { 1, 180 }, { 2, 212 }, { 3, 234 }, { 4, 250.4 }, { 5, 263.9 }, { 5.5, 269.9 }, { 6, 275.6 }, { 7, 285.8 },
        { 8, 295 }, { 8.5, 299.3 }, { 9, 303.3 }, { 10, 311 }, { 12, 324.7 }, { 13, 330.9 }, { 14, 336.7 }, { 15, 342.2 },
        { 15.5, 344.8 }, { 16, 347.4 }, { 17, 352.3 }, { 18, 357 },
    };
    public static double BoilingPoint(double pressure) => Saturation(SaturationTable, pressure);

    public static double PressureFor(double boilingPoint)
    {
        double low = 0.1, high = 18;
        for (int i = 0; i < 60; i++)
        {
            double mid = (low + high) / 2;
            if (BoilingPoint(mid) < boilingPoint) { low = mid; } else { high = mid; }
        }
        return (low + high) / 2;
    }

    // Rods work best in the middle of the core: the S-curve.
    public static double RodCurve(double x) => x - Math.Sin(2 * Math.PI * x) / (2 * Math.PI);

    // Each fuel: its spare reactivity over life, delayed neutrons (less = twitchier), and how long it lasts.
    // More canisters: more spare reactivity (the rods hold more back, the core reacts faster), cooler fuel, slower burn-up each.
    // Past the margin (more canisters than the rods are made for) the core gains reactivity the rods struggle to hold.
    public double FuelExcess => Melted || Canisters <= 0 ? -20000 : 800 * (Canisters - 1) - Blanket + 500 * HeavyWater + 4000 * Math.Clamp(MarginUsed - 1, 0, 2) + Fuel switch
    {
        Fuel.HALEU => Burnup < 0.85 ? 7000 - 3000 * Burnup : 4450 - 20000 * (Burnup - 0.85),
        Fuel.HEU => Burnup < 0.9 ? 8000 : 8000 - 70000 * (Burnup - 0.9),
        Fuel.MOX => Burnup < 0.85 ? 8000 - 2500 * Burnup : 5875 - 40000 * (Burnup - 0.85),
        Fuel.ThMOX => Burnup < 0.4 ? 6000 + 2500 * Burnup : Burnup < 0.9 ? 7000 - 2000 * (Burnup - 0.4) : 6000 - 50000 * (Burnup - 0.9),
        Fuel.FuMOX => Burnup < 0.9 ? 8500 - 2000 * Burnup : 6700 - 70000 * (Burnup - 0.9),
        _ => Burnup < 0.8 ? 6000 - 2500 * Burnup : 4000 - 15000 * (Burnup - 0.8),
    };

    // Heat spread over more canisters: each runs cooler.
    public double CanisterSpread => 0.75 + 0.25 * Math.Max(1, Canisters);

    public double Beta => Fuel switch { Fuel.MOX => 250, Fuel.ThMOX => 300, Fuel.FuMOX => 200, _ => 650 };

    public double FuelLife => Fuel switch { Fuel.HALEU => 2, Fuel.HEU => 4.4, Fuel.MOX => 3.3, Fuel.ThMOX => 3.9, Fuel.FuMOX => 2.8, _ => 1 };

    double BankWorth => ControlBankWorth * (StuckRod ? 0.97 : 1);

    double ModeratorReactivityAt(double t) => ModeratorCoefficient / 280 * ((t - 20) * (t - 20) - 280 * 280) / 2;

    double LambdaI => Math.Log(2) / IodineHalfLife;
    double LambdaX => Math.Log(2) / XenonHalfLife;

    double SeatedFuel => double.IsNaN(FuelSeated) ? FuelExcess : FuelSeated;

    public double ReactivityWith(double controlBank, double shutdownBank) =>
        SeatedFuel
        - ShutdownBankWorth * (1 - RodCurve(shutdownBank)) - BankWorth * (1 - RodCurve(controlBank))
        + DopplerCoefficient * (FuelTemp - 300) + ModeratorReactivityAt(CoolantTemp)
        - XenonWorth * Xenon + Boron + VoidCoefficient * Void + Unlicensed;

    // Can the core go critical right now with every rod out? (The "reactor stall" check.)
    public double SpareReactivity => ReactivityWith(1, 1);

    // After a trip xenon keeps building from the iodine left in the core. Seconds until the core could go critical again
    // with every rod out (0: it can now; -1: not within 30 minutes, e.g. boron or no fuel).
    public double XenonWait()
    {
        double now = SpareReactivity - 300;
        if (now > 0) { return 0; }
        for (double t = 10; t <= 1800; t += 10)
        {
            double x = Xenon * Math.Exp(-LambdaX * t) + LambdaI * Iodine / (LambdaX - LambdaI) * (Math.Exp(-LambdaI * t) - Math.Exp(-LambdaX * t));
            double boron = Math.Min(0, Boron + (SafetyInjection ? 0 : 8000.0 / 240 * t));
            if (now + XenonWorth * (Xenon - x) + boron - Boron > 0) { return t; }
        }
        return -1;
    }

    double CoolantTemp => CoreTemp - 0.5 * Math.Clamp(Flow / 0.05, 0, 1) * (CoreTemp - LoopTemp);

    public void Step()
    {
        Automate();
        MoveRods();

        // ---- Neutrons ----
        RodReactivity = -ShutdownBankWorth * (1 - RodCurve(ShutdownBank)) - BankWorth * (1 - RodCurve(ControlBank));
        // A canister changes the core's reactivity slowly (a real plant never refuels at power): slow enough for the rods to
        // follow. An empty or melted core is dead at once; fuel going into one starts from just critical.
        double fuel = FuelExcess;
        if (double.IsNaN(FuelSeated) || fuel <= -20000) { FuelSeated = fuel; }
        FuelSeated = Math.Max(FuelSeated, Math.Min(fuel, 0));
        FuelSeated += Math.Clamp(fuel - FuelSeated, -50 * Dt, 50 * Dt);
        FuelReactivity = FuelSeated;
        DopplerReactivity = DopplerCoefficient * (FuelTemp - 300);
        ModeratorReactivity = ModeratorReactivityAt(CoolantTemp);
        XenonReactivity = -XenonWorth * Xenon;
        VoidReactivity = VoidCoefficient * Void;
        Reactivity = FuelReactivity + RodReactivity + DopplerReactivity + ModeratorReactivity + XenonReactivity + Boron + VoidReactivity + Unlicensed;

        double gap = Math.Max(Beta - Reactivity, 10);  // prompt jump: power answers rod moves instantly, then the slow period follows
        double lambda = Reactivity >= 0 ? LambdaRising : LambdaDeep + (LambdaRising - LambdaDeep) * Beta / gap;
        double previousPower = Power;
        Precursors = Precursors * Math.Exp(Math.Min(lambda * (Beta - gap) / gap * Dt, 2)) + NeutronSource * Dt;
        Power = Beta / gap * Precursors;
        if (Power > 0.1) { NeutronSource = Math.Min(NeutronSource, 1e-9); }  // a new core's startup source is spent once it has run

        double rawRate = previousPower > 0 ? Math.Log(Power / previousPower) / Dt * 60 / Math.Log(10) : 0;
        StartupRate += (rawRate - StartupRate) * Dt / 2;

        // ---- Fission products ----
        double xenonLoss = LambdaX * (1 + XenonBurnout);  // at 100 %: decay plus burn-up
        Iodine += ((1 - DirectXenonYield) * xenonLoss * Power - LambdaI * Iodine) * Dt;
        Xenon += (DirectXenonYield * xenonLoss * Power + LambdaI * Iodine - LambdaX * Xenon - LambdaX * XenonBurnout * Power * Xenon) * Dt;
        for (int i = 0; i < 3; i++) { DecayHeat[i] += (DecayHeatShare[i] * Power - DecayHeat[i]) / DecayHeatTime[i] * Dt; }
        Burnup = Math.Min(1, Burnup + Power * Dt / 2700 / FuelLife / Math.Max(1, Canisters));  // one LEU canister: 45 min at full power
        CoreHeat = RatedHeat * ((1 - DecayHeatShare.Sum()) * Power + DecayHeat.Sum());

        StepCooling();
        StepSteamAndTurbine();
        StepPressurizer();
        Protect();
        DamageFuel();
        Time += Dt;
    }

    void MoveRods()
    {
        if (ReactorTripped)
        {
            ShutdownBank = Math.Max(0, ShutdownBank - Dt / 2);
            ControlBank = Math.Max(0, ControlBank - Dt / 2);
            return;
        }
        bool blocked = RodBlock;
        double shutdownSpeed = 0.05;
        if (ShutdownBankOut && !blocked && HasPower) { ShutdownBank = Math.Min(1, ShutdownBank + shutdownSpeed * Dt); }
        if (!ShutdownBankOut) { ShutdownBank = Math.Max(0, ShutdownBank - shutdownSpeed * Dt); }

        // Out at 1 %/s, in at 1.5 %/s, half that in the last tenth at either end.
        double ends = ControlBank < 0.1 || ControlBank > 0.9 ? 0.5 : 1;
        double outSpeed = 0.01 * ends, inSpeed = 0.015 * ends;
        double speed = ControlBankMove * (ControlBankMove > 0 ? outSpeed : inSpeed);
        if (!AutoRods && ControlBankMove == 0 && RodTarget >= 0 && Math.Abs(RodTarget - ControlBank) > 0.002)
        {
            speed = Math.Sign(RodTarget - ControlBank) * Math.Min(RodTarget > ControlBank ? outSpeed : inSpeed, Math.Abs(RodTarget - ControlBank) / Dt);
        }
        if (AutoRods)
        {
            // Holds T-avg at 300 °C. It leads with the steam-vs-reactor mismatch so a load change doesn't wait for the temperature,
            // and eases off while power or T-avg are already moving the right way, so it doesn't overshoot and hunt.
            double error = (TAvgSetpoint - TAvg) - 20 * TAvgRate + 20 * (TurbineHeat + DumpHeat + ChargeHeat - CoreHeat) / RatedHeat - 3 * StartupRate;
            speed = Math.Abs(error) < 0.5 ? 0 : Math.Clamp(0.004 * error, -AutoRodSpeed, AutoRodSpeed);
            if (speed > 0 && ((StartupRate > 1.5 && Power < 0.1) || ControlBank >= 0.9)) { speed = 0; }  // the startup-rate stop is for startups
            if (speed < 0 && ControlBank <= 0.1) { speed = 0; }
        }
        if (speed > 0 && (blocked || !HasPower || (!InterlocksBypassed && ShutdownBank < 1))) { speed = 0; }  // nothing comes out without power or until the central rod is out
        if (StickyRods) { speed /= 2; }
        ControlBank = Math.Clamp(ControlBank + speed * Dt, 0, 1);
    }

    void StepCooling()
    {
        for (int i = 0; i < 2; i++)
        {
            double worn = i == 1 && WornPumpBearing ? 0.7 : 1;
            double target = !HasPower ? 0 : Pumps[i] switch { PumpSpeed.Fast => 0.5 * PumpBoost * worn, PumpSpeed.Slow => 0.125, _ => 0 } * Math.Clamp(FlowValve, 0.05, 1);
            PumpFlow[i] += (target - PumpFlow[i]) * Dt / (target < PumpFlow[i] ? 5 : 3);  // flywheels coast down over ~5 s
        }
        double pumped = PumpFlow[0] + PumpFlow[1];
        bool sgWet = SteamGeneratorLevel > 10;
        Flow = NaturalCirculation && sgWet ? Math.Max(pumped, 0.08) : pumped;

        double boiling = BoilingPoint(PrimaryPressure);
        SubcoolingMargin = boiling - THot;
        double effectiveFlow = Math.Max(Flow, 0.03);  // pool boiling still cools a covered core
        HeatRemovalMargin = Math.Min(9.99, 1.6 * Math.Pow(effectiveFlow, 0.6)
            * Math.Clamp(1 + 0.02 * (SubcoolingMargin - 27.5), 0.2, 2)
            * Math.Clamp(1 - 0.06 * (15.5 - PrimaryPressure), 0.3, 1.1)
            / Math.Max(CoreHeat / RatedHeat, 0.001));

        double wet = CladdingCooling * Math.Pow(effectiveFlow, 0.8) + 0.03;
        double film = FilmBoilingCooling + (wet - FilmBoilingCooling) * Math.Clamp((HeatRemovalMargin - 0.9) / 0.1, 0, 1);
        double cooling = SteamCooling + (film - SteamCooling) * Math.Clamp((CoreWater - 0.3) / 0.4, 0, 1);

        double coolant = CoolantTemp;
        double fuelToWater = (FuelTemp - coolant) / (1 / (FuelConductance * CanisterSpread) + 1 / cooling);
        CladTemp = coolant + fuelToWater / cooling;
        HotPelletTemp = coolant + HotPelletFactor * (FuelTemp - coolant);
        double hotRod = HotRodFactor * (1 + 0.6 * Math.Clamp(MarginUsed - 1, 0, 2));  // past the margin: hot spots
        HotCladTemp = Math.Min(coolant + hotRod * (CladTemp - coolant), HotPelletTemp);

        FuelTemp += (CoreHeat - fuelToWater) / FuelHeatCapacity * Dt;

        double carried = FlowConductance * Flow * (CoreTemp - LoopTemp);
        double sgPrimary = LoopTemp + 0.5 * Math.Clamp(Flow / 0.05, 0, 1) * (CoreTemp - LoopTemp);
        SteamGeneratorHeat = SteamGeneratorConductance * (1 - SteamGeneratorFouling) * Math.Pow(Math.Max(Flow, 0.03), 0.8) * Math.Clamp(SteamGeneratorLevel / 30, 0, 1)
            * (sgPrimary - (SteamPressure <= 0.11 ? Math.Min(100, sgPrimary) : BoilingPoint(SteamPressure)));  // cold: no steam until the water passes 100 °C
        double pumpHeat = PumpFlow.Sum(f => f > 0.2 ? 0.12 : f > 0.01 ? 0.03 : 0);

        CoreTemp += (fuelToWater - carried) / CoreWaterHeatCapacity * Dt;
        LoopTemp += (carried - SteamGeneratorHeat + pumpHeat) / LoopHeatCapacity * Dt;

        // Water can't get hotter than boiling: the extra heat makes steam (void), and boils the core dry if nothing flows.
        double boilPower = 0;
        if (CoreTemp > boiling)
        {
            boilPower = (CoreTemp - boiling) * CoreWaterHeatCapacity / Dt;
            CoreTemp = boiling;
        }
        Void += (Math.Clamp(100 * boilPower / Math.Max(CoreHeat, 0.5), 0, 70) + (1 - CoreWater) * 100 - Void) * Dt;
        CoreWater -= boilPower * Dt / CoreBoilOffEnergy * (1 - Math.Clamp(Flow / 0.1, 0, 1));
        CoreWater = Math.Min(1, CoreWater + Flow * Dt + (SafetyInjection ? 0.05 * Dt : 0));
        CoreWater = Math.Max(0, CoreWater);
        if (boilPower > 0 && Flow < 0.1) { PrimaryPressure += 0.1 * Dt; }

        if (Flooded)
        {
            double sea = 1 - Math.Exp(-Dt / 30);
            FuelTemp += (20 - FuelTemp) * sea;
            CoreTemp += (20 - CoreTemp) * sea;
            LoopTemp += (20 - LoopTemp) * sea;
            CoreWater = 1;
            Void = 0;
        }

        // Steam generator level: feed water against the steam boiled off
        double steaming = Math.Max(0, SteamGeneratorHeat) / RatedHeat;
        double feed = AutoFeed && HasPower ? Math.Clamp(steaming + (50 - SteamGeneratorLevel) * 0.02, 0, 1.5) : 0;
        if (AuxiliaryFeed && HasPower && SteamGeneratorLevel < 10) { feed = Math.Max(feed, 0.1); }  // the battery feed pump keeps the SG wet
        SteamGeneratorLevel = Math.Clamp(SteamGeneratorLevel + (feed - steaming) * Dt * 100 / SteamGeneratorInventory, 0, 100);
    }

    void StepSteamAndTurbine()
    {
        // On the accumulator the steam generator is isolated: the turbine draws stored steam, the dump holds the SG.
        if (TurbineTripped || AccumulatorSize <= 0) { OnAccumulator = false; }
        double steam = OnAccumulator ? AccumulatorPressure : SteamPressure;
        double steamFlow = steam / 5.5 * RatedHeat;  // MW of steam with a valve fully open

        bool online = !TurbineTripped && Throttle > 0.05 && !OnAccumulator;
        SteamDump = SteamDumpBroken || DumpMode == 2 ? 0 : DumpMode == 1 ? 1 : online
            ? Math.Clamp((TAvg - TAvgSetpoint - 3) / 5, 0, 1)  // load rejection: dump steam while the rods catch up
            : Math.Clamp((SteamPressure - 8.6) / 0.5, 0, 1); // shut down: hold no-load steam pressure (= 300 °C)

        HouseLoad = PumpFlow.Sum(f => f > 0.2 ? 120 : f > 0.01 ? 30 : 0) + 150 + (AutoPressure ? 150 * HeaterDemand : 0);
        bool generating = !TurbineTripped && Omega > 0.9;
        double charging = (generating || ExternalPower) && Battery < 1 && !BatteryIsolated ? 100 : 0;  // the turbine or the generator tops it up
        if (!generating && !ExternalPower && !BatteryIsolated) { Battery = Math.Max(0, Battery - HouseLoad / 1000 * Dt / BatteryCapacity); }
        else { Battery = Math.Min(1, Battery + charging / 1000 * Dt / BatteryCapacity); }
        double load = (GridLoad + HouseLoad + charging) / RatedElectric;

        if (OverdriveHeat >= 1) { OverdriveCooling = true; }
        if (OverdriveHeat <= 0.2) { OverdriveCooling = false; }
        double voltageTarget = OverdriveCooling ? 1 : Math.Clamp(Overdrive, 1, 1.2);

        if (TurbineTripped) { Throttle = 0; }
        else
        {
            double wanted = Governor ? voltageTarget * load - MechanicalPower + 4 * (1 - Omega) : ThrottleCommand - Throttle;
            if (GovernorHunting) { wanted += 0.08 * Math.Sin(Time * 1.3); }
            double change = Math.Clamp(wanted, -GovernorRate, GovernorRate) * Dt;
            if (change > 0 && steam < 4 && !InterlocksBypassed) { change = 0; }
            if (!OnAccumulator)
            {
                if (change > 0 && Power > 1.02) { change = 0; }  // the turbine never asks the reactor for more than ~100 %
                // The turbine only takes what the core gives (AUTO, and by hand, where the rods lead): too little means low volts,
                // not a drained, cooling plant. Only the old T-avg rod program (tests) lets the turbine lead.
                if (change > 0 && (Automation || !AutoRods) && (Throttle * steamFlow > CoreHeat + 0.03 * RatedHeat || TAvg < RunbackTAvg)) { change = 0; }
                if (AutoRods && ControlBank >= 0.89 && TAvg < TAvgSetpoint - 3) { change = Math.Min(change, -0.01 * Dt); }  // out of rod (xenon): back off, don't drain the plant
            }
            // Runback: short of steam the valve closes 5 %/s, unloading the turbine before it would trip.
            TurbineRunback = !InterlocksBypassed && (OnAccumulator ? steam < 4 : TAvg < RunbackTAvg || steam < RunbackSteam);
            if (TurbineRunback) { change = Math.Min(change, -0.05 * Dt); }
            Throttle = Math.Clamp(Throttle + change, 0, Math.Min(1.2 * Math.Min(TurbineLimit, 1), Math.Max(0.05, 1.05 * FuelLimit)));  // older saves kept it as 0..1.2
            if (Omega > 1.03) { Throttle = Math.Max(0, Throttle - Dt); }  // overspeed protection snaps the valve shut
        }

        if (TurbineTripped) { TurbineRunback = false; }
        TurbineHeat = Throttle * steamFlow;
        double sgSteamFlow = SteamPressure / 5.5 * RatedHeat;
        DumpHeat = SteamDump * SteamDumpCapacity * sgSteamFlow;
        // The accumulator fills from steam to spare (full in 5 min per 60 s it holds), before the dump would take it.
        ChargeHeat = AccumulatorSize > 0 && !AccumulatorHold && !OnAccumulator && Accumulator < 1 && online
            ? Math.Min(3.6, Math.Max(0, RatedHeat - TurbineHeat)) * Math.Clamp((SteamPressure - 5) / 0.5, 0, 1) : 0;
        Accumulator = Math.Clamp(Accumulator + (ChargeHeat - (OnAccumulator ? TurbineHeat : 0)) * Dt / Math.Max(AccumulatorSize * RatedHeat, 1), 0, 1);
        double fromSg = OnAccumulator ? 0 : TurbineHeat;
        double safetyValves = Math.Max(0, SteamPressure - 11) * 50;  // steam safety valves, ~1.3x the no-load pressure
        LeakHeat = SteamLeaking ? 0.12 * RatedHeat * Math.Clamp(SteamPressure / 6.5, 0, 1.3) : 0;
        SteamPressure = Math.Max(0.1, SteamPressure + (SteamGeneratorHeat - fromSg - DumpHeat - ChargeHeat - safetyValves - LeakHeat - 0.05) / SteamHeatCapacity * Dt);

        // A leak wastes steam before the blades; a shut crossover leaves the low pressure end without any.
        double lost = (LowVacuum ? 0.75 : 1) * (TurbineBearing ? 0.85 : 1) * (SteamLeaking ? 0.85 : 1) * (CrossoverShut ? 0.6 : 1) * (1 - 0.5 * Math.Clamp(Dirt, 0, 1));
        MechanicalPower += (TurbineHeat / RatedHeat * Efficiency / 0.30 * lost - MechanicalPower) * Dt / 0.4;
        if (TurbineTripped)
        {
            ElectricOutput = GridOutput = 0;
            Voltage = 0;
            Omega = Math.Max(0, Omega - 0.01 * Dt);
            return;
        }

        // In overdrive the generator pushes everything into the grid (vanilla overvoltage). Otherwise it gives what the grid
        // draws, and the rotor's spin covers short gaps: it slows down when it gives more than the steam does, and speeds up when less.
        double reserve = 0.5 * Math.Clamp((Omega - 0.9) / 0.05, 0, 1);
        double output = voltageTarget > 1 ? MechanicalPower : Math.Min(load, MechanicalPower + reserve);
        Omega += (MechanicalPower - output) / (2 * RotorInertia) * Dt;
        ElectricOutput = output * RatedElectric;
        GridOutput = Math.Max(0, ElectricOutput - HouseLoad - charging);
        Voltage = load > 0.001 ? output / load : 1;
        OverdriveHeat = Math.Clamp(OverdriveHeat + (Voltage > 1.01 ? (Voltage - 1) / 0.2 / 120 : -0.01) * Dt, 0, 1);  // 2 min at 120 %
    }

    double PressureSetpoint => Math.Min(15.5, PressureFor(PressurizerTemp));
    public double HeaterDemand => HasPower ? Math.Clamp((PressureSetpoint - PrimaryPressure) / 0.2, 0, 1) : 0;

    // The plant's own machines run off the generator, or the battery while the turbine is off.
    public bool HasPower => (!TurbineTripped && Omega > 0.9) || ExternalPower || (Battery > 0 && !BatteryIsolated);

    void StepPressurizer()
    {
        double expansion = 0.1 * (TAvg - PreviousTAvg);
        TAvgRate = (TAvg - PreviousTAvg) / Dt;
        PreviousTAvg = TAvg;
        // The heaters warm the bubble at 6 °C/s: a cold plant takes under a minute to reach full pressure. Below that,
        // letdown and spray hold the pressure at what the bubble allows while the loop heats and swells.
        bool heaters = AutoPressure && HasPower;
        if (heaters) { PressurizerTemp = Math.Min(344.8, PressurizerTemp + 6 * Dt); }
        double control = heaters ? 0.3 * HeaterDemand - 0.3 * Math.Clamp((PrimaryPressure - PressureSetpoint - 0.1) / 0.2, 0, 1) : 0;
        if (PrimaryPressure >= 16.2) { ReliefValveOpen = true; }
        if (PrimaryPressure <= 15.8) { ReliefValveOpen = false; }
        double relief = (ReliefValveOpen ? 0.3 : 0) + (PrimaryPressure >= 17.2 ? 1 : 0);
        PrimaryPressure = Math.Max(0.1, PrimaryPressure + expansion + (control - relief) * Dt);
        Surge = expansion / Dt;
        Spray = Math.Max(0, -control);

        // Safety injection pumps borated water in below 12 MPa and stops once the pressure is back above 14; the boron then
        // washes out over about 4 minutes.
        if (PrimaryPressure > 14) { SafetyInjectionArmed = true; }  // blocked during a cold start, like the real P-11 block
        if (PrimaryPressure < 12 && SafetyInjectionArmed) { SafetyInjection = true; }
        if (PrimaryPressure > 14) { SafetyInjection = false; }
        Boron = Flooded ? -20000 : SafetyInjection ? Math.Max(-8000, Boron - 400 * Dt) : Math.Min(0, Boron + 8000.0 / 240 * Dt);
    }

    void Protect()
    {
        if (ProtectionDisabled) { return; }
        if (Unlicensed > 0 && !ScramButton && !Flooded) { PreTrip = ""; }
        else
        {
            // Only what can't wait trips at once. The rest counts down first (PRE-TRIP), so the operator can still fix it:
            // 8 s for flow and pressure, 15 s for temperatures and the steam generator.
            string cause =
                ScramButton ? "manual scram" :
                Flooded ? "core flooded" :
                Power > PowerCap + 0.1 ? "above the limp-mode limit" :
                Power > 1.10 ? "high neutron power" :
                // With the central rod all the way in, a rise is fuel going into the core multiplying the source, not a runaway.
                StartupRate > 5 && ShutdownBank > 0.01 && Power is > 1e-6 and < 0.10 ? "high startup rate" :
                HeatRemovalMargin < 1.0 && !TripsBypassed ? "heat removal margin gone" : "";
            string fast = TripsBypassed ? "" :
                Flow < 0.7 && Power > 0.15 ? "low coolant flow" :
                PrimaryPressure > 16.6 ? "high primary pressure" :
                PrimaryPressure < 13 && Power > 0.05 ? "low primary pressure" : "";
            string slow = TripsBypassed ? "" :
                THot > 330 ? "high T-hot" :
                HeatRemovalMargin < 1.15 ? "low heat removal margin" :
                SteamGeneratorLevel < 15 && Power > 0.05 ? "low steam generator level" : "";
            string pending = ReactorTripped ? "" : fast != "" ? fast : slow;
            if (pending == "") { PreTrip = ""; }
            else
            {
                double delay = fast != "" ? 8 : 15;
                PreTripLeft = (PreTrip == "" ? delay : Math.Min(PreTripLeft, delay)) - Dt;
                PreTrip = pending;
                if (PreTripLeft <= 0 && cause == "") { cause = pending; }
            }
            if (cause != "" && !ReactorTripped)
            {
                ReactorTripped = true;
                TripCause = cause;
                PreTrip = "";
                ShutdownBankOut = false;  // the central rod switch drops to IN with the rods: a reset never pulls it by itself
            }
        }

        // Short of steam the accumulator takes over: the steam generator is isolated and the turbine keeps running.
        bool sgShort = ReactorTripped || TAvg < RunbackTAvg || SteamPressure < RunbackSteam;
        if (!TurbineTripped && !OnAccumulator && sgShort && AccumulatorReady) { OnAccumulator = true; }
        if (OnAccumulator && !ReactorTripped && TAvg > TAvgSetpoint - 5 && SteamPressure > 5) { OnAccumulator = false; }
        if (ReactorTripped && !TurbineTripped && !OnAccumulator)
        {
            TurbineTripped = true;
            TurbineTripCause = "reactor scram";
        }
        if (InletShut && !TurbineTripped)
        {
            TurbineTripped = true;
            TurbineTripCause = "main steam valve shut";
            OnAccumulator = false;
        }
        if (Omega >= 1.10 && !TurbineTripped)
        {
            TurbineTripped = true;
            TurbineTripCause = "turbine overspeed";
        }
        // Without heat from the core the turbine would drain the steam and cool the whole plant until safety injection
        // fires. The runback unloads it first; it trips only below 275 °C or 3.5 MPa held for 5 s.
        double steam = OnAccumulator ? AccumulatorPressure : SteamPressure;
        bool low = !TurbineTripped && !InterlocksBypassed && (steam < 3.5 || (!OnAccumulator && TAvg < 275));
        TurbineLowTime = low ? TurbineLowTime + Dt : 0;
        if (TurbineLowTime >= 5)
        {
            TurbineTripped = true;
            TurbineTripCause = OnAccumulator ? "accumulator empty" : steam < 3.5 ? "low steam pressure" : "low T-avg";
            OnAccumulator = false;
            TurbineLowTime = 0;
        }
    }

    // The AUTO switch. Pulls the shutdown bank and brings the core up slowly (about 1 decade per minute), hands over
    // to T-avg control at 2 % power, starts the turbine once there's steam, and slows the pumps after a trip to save the battery.
    void Automate()
    {
        if (!Automation) { return; }
        Governor = true;
        if (ReactorTripped)
        {
            AutoRods = false;
            ControlBankMove = 0;
            if (Power < 0.05) { Pumps = [PumpSpeed.Slow, PumpSpeed.Slow]; }
            return;
        }
        Pumps = Power > 0.1 || !TurbineTripped ? [PumpSpeed.Fast, PumpSpeed.Fast] : [PumpSpeed.Slow, PumpSpeed.Slow];
        // A dark plant: no pumps, no heaters, so no pressure. It waits with the rods in until there's power.
        if (!HasPower)
        {
            AutoRods = false;
            ShutdownBankOut = false;
            ControlBankMove = ControlBank > 0 ? -1 : 0;
            return;
        }
        // An empty core: nothing to start. The rods stay in until a live canister is loaded, so loading it trips nothing.
        if (Canisters <= 0)
        {
            AutoRods = false;
            ShutdownBankOut = false;
            ControlBankMove = ControlBank > 0 ? -1 : 0;
            return;
        }
        bool heatingUp = TAvg < TAvgSetpoint - 5 && TurbineTripped;
        // The control bank holds any core shut down by itself, so the central rod always comes straight out first.
        ShutdownBankOut = true;
        AutoRods = (Power >= 0.02 || (!TurbineTripped && TAvg > 275)) && !heatingUp && ShutdownBank >= 1;
        if (ShutdownBank < 1) { ControlBankMove = 0; }
        else if (!AutoRods)
        {
            // Climb fast out of the source range, then ease off near the power it wants: 4 % until 13 MPa (the low-pressure
            // trip is at 5 %), full power for a cold heat-up (half near the end), a few % to finish heating. Far below critical
            // it just pulls: the rod block still guards the rate.
            double cap = PrimaryPressure < 13 ? 0.04 : !TurbineTripped ? 0.05 : TAvg < 220 ? 1.0 : TAvg < 260 ? 0.5 : heatingUp ? 0.08 : 0.05;
            double wantedRate = (Power < cap * 0.3 ? 2.5 : Power < cap * 0.8 ? 1.2 : 0.3) * Math.Clamp(Beta / 500, 0.8, 1);  // gentler on fast cores
            ControlBankMove = Reactivity < -500 || StartupRate < wantedRate - 0.2 ? 1 : StartupRate > wantedRate + 0.2 || Power > cap ? -1 : 0;
        }
        else { ControlBankMove = 0; }
        // Roll the turbine as soon as it's hot enough: it takes the heat-up's overshoot instead of the rods burying it.
        if (TurbineTripped && !ReactorTripped && !InletShut && ShutdownBank >= 1 && Power > 0.02 && SteamPressure > 5 && TAvg > 285)
        {
            if (TurbineLimit < 0.05) { TurbineLimit = 1; }
            StartTurbine();
        }
    }

    // Cladding breaks above 800 °C (radioactive coolant); above 1,200 °C the fuel itself starts to melt. Either only after
    // 20 s past 800 °C, the warning time the advice line counts down.
    void DamageFuel()
    {
        OverheatTime = HotCladTemp > 800 ? OverheatTime + Dt : Math.Max(0, OverheatTime - Dt);
        if (OverheatTime < 20) { return; }
        if (HotCladTemp > 800) { FailedFuel = true; }
        if (HotCladTemp > 1200) { FuelDamage = Math.Min(1, FuelDamage + (HotCladTemp - 1100) / 100 * Dt / 120); }
    }

    public void ResetTrip()
    {
        ScramButton = false;
        PreTrip = "";
        ReactorTripped = false;
        TripCause = "";
    }

    // The rod block: nothing comes out while power climbs over 3 decades a minute, or above full power.
    public bool RodBlock => !InterlocksBypassed && (StartupRate > 3 || Power > 1.05);

    // The turbine can be rolled once the core makes heat (critical, not the dying tail after a scram) and there's steam.
    // At the end of a heat-up power sags a little as the water warms; with the central rod out that's still a live core.
    // Steam blowing out of a leak whose section is still open to the line.
    public bool SteamLeaking => (SteamLeak == 1 && !InletShut) || (SteamLeak == 2 && !CrossoverShut);
    public double LeakHeat;

    public bool CanStartTurbine => HasPower && TurbineTripped && !ReactorTripped && !InletShut && Power > 0.02 && (StartupRate > -0.1 || (ShutdownBank >= 1 && Power > 0.05)) && SteamPressure > 4 && TAvg > 285;

    public void StartTurbine()
    {
        TurbineTripped = false;
        TurbineTripCause = "";
        Omega = 1;
    }

    // A plant that has run at this power long enough for xenon, decay heat and temperatures to settle.
    public static Plant Steady(double power, Fuel fuel = Fuel.LEU, double burnup = 0, int canisters = 1)
    {
        var p = new Plant { Fuel = fuel, Burnup = burnup, Canisters = canisters, ShutdownBankOut = true, ShutdownBank = 1 };
        double heat = power * RatedHeat;
        p.Power = p.Precursors = power;
        double xenonLoss = p.LambdaX * (1 + p.XenonBurnout);
        p.Iodine = (1 - p.DirectXenonYield) * xenonLoss * power / p.LambdaI;
        p.Xenon = xenonLoss * power / (p.LambdaX + p.LambdaX * p.XenonBurnout * power);
        for (int i = 0; i < 3; i++) { p.DecayHeat[i] = p.DecayHeatShare[i] * power; }
        p.CoreHeat = heat;
        p.Flow = 1;
        p.CoreTemp = 300 + heat / p.FlowConductance / 2;
        p.LoopTemp = 300 - heat / p.FlowConductance / 2;
        p.PreviousTAvg = 300;
        p.FuelTemp = 300 + heat / p.CladdingCooling + heat / (p.FuelConductance * p.CanisterSpread);  // close; the settling run finishes it
        p.SteamPressure = PressureFor(300 - (heat + 0.24) / p.SteamGeneratorConductance);
        p.Throttle = heat / (p.SteamPressure / 5.5 * RatedHeat);
        p.MechanicalPower = p.Throttle * p.SteamPressure / 5.5;
        p.TurbineTripped = power < 0.01;
        if (p.TurbineTripped) { p.Throttle = p.MechanicalPower = 0; }
        p.GridLoad = Math.Max(0, p.MechanicalPower * RatedElectric - 390);  // pumps 240 + cabinets, feed and sea water 150

        double low = 0, high = 1;
        for (int i = 0; i < 60; i++)
        {
            double mid = (low + high) / 2;
            if (p.ReactivityWith(mid, 1) < 0) { low = mid; } else { high = mid; }
        }
        p.ControlBank = (low + high) / 2;
        p.AutoRods = power >= 0.05;
        for (int i = 0; i < 200 * 20; i++) { p.Step(); }  // 200 s with auto control to settle temperatures
        p.Time = 0;
        p.Battery = 1;
        return p;
    }

    // A plant that has never run: cold water, no pressure, pumps off, every rod in. A startup neutron source in the core
    // keeps the climb out of the source range to a few minutes.
    public static Plant Cold(Fuel fuel = Fuel.LEU, int canisters = 1) => new()
    {
        Fuel = fuel, Canisters = canisters,
        FuelTemp = 40, CoreTemp = 40, LoopTemp = 40, PreviousTAvg = 40,
        PressurizerTemp = 100, PrimaryPressure = 0.1, SteamPressure = 0.1, SafetyInjectionArmed = false,
        Pumps = [PumpSpeed.Off, PumpSpeed.Off], PumpFlow = [0, 0], Omega = 0, RodTarget = 0, NeutronSource = 1e-4, Power = 1e-3, Precursors = 1e-3,
    };
}

// One alarm point, the way a real annunciator treats it (ISA-18.2, a ship's alarm monitoring system): the condition must
// hold a moment before the alarm comes in, and it goes out only at a safer value (the "still" test) after a longer
// moment, so a value sitting on a limit doesn't chatter. Once in, the alarm stays on the board until acknowledged,
// even if it clears; coming back while it is still up only counts.
public sealed class AlarmPoint
{
    public bool Active, Up, Acked;
    public int Count;          // times it came in since it last left the board
    public double ClearFor;    // seconds since it went out
    double held;

    // Returns true the moment it comes in.
    public bool Update(bool on, bool still, double dt, double delay = 1)
    {
        if (!Active)
        {
            ClearFor += dt;
            held = on ? held + dt : 0;
            if (held < delay) { return false; }
            Active = true;
            held = ClearFor = 0;
            Count = Up ? Count + 1 : 1;
            Acked = false;
            Up = true;
            return true;
        }
        held = still ? 0 : held + dt;
        if (held >= delay * 2)
        {
            Active = false;
            held = ClearFor = 0;
            if (Acked) { Up = false; }
        }
        return false;
    }

    public void Acknowledge()
    {
        if (!Up) { return; }
        Acked = true;
        Up = Active;
    }
}
