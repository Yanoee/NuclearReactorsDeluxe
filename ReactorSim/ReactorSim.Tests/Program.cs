using System.Text.Json;
using ReactorSim;
using ReactorSim.Tests;

// The Stage 1 acceptance tests from design/02, plus overdrive. Each writes a CSV and an SVG graph to results/.
//   dotnet run --project ReactorSim/ReactorSim.Tests
string outDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "results"));
Directory.CreateDirectory(outDir);
var results = new List<(string Name, bool Pass, string Detail)>();

void Check(string name, bool pass, string detail)
{
    results.Add((name, pass, detail));
    Console.ForegroundColor = pass ? ConsoleColor.Green : ConsoleColor.Red;
    Console.Write(pass ? "PASS " : "FAIL ");
    Console.ResetColor();
    Console.WriteLine($"{name}: {detail}");
}

static double LoadFor(Plant p, double fraction) => fraction * Plant.RatedElectric - p.HouseLoad;

(string, string, Func<Plant, double>)[] Core =
[
    ("power", "%", p => p.Power * 100), ("heat", "%", p => p.CoreHeat / Plant.RatedHeat * 100),
    ("T-avg", "°C", p => p.TAvg), ("T-hot", "°C", p => p.THot),
    ("control bank", "% out", p => p.ControlBank * 100), ("reactivity", "pcm", p => p.Reactivity),
    ("xenon", "pcm", p => p.XenonReactivity), ("spare with rods out", "pcm", p => p.SpareReactivity),
    ("hot cladding", "°C", p => p.HotCladTemp), ("hot pellet", "°C", p => p.HotPelletTemp),
    ("flow", "%", p => p.Flow * 100), ("heat removal margin", "", p => p.HeatRemovalMargin),
    ("generator", "kW", p => p.ElectricOutput), ("voltage", "", p => p.Voltage), ("rotor speed", "%", p => p.Omega * 100),
    ("steam pressure", "MPa", p => p.SteamPressure), ("primary pressure", "MPa", p => p.PrimaryPressure), ("steam dump", "%", p => p.SteamDump * 100),
    ("startup rate", "DPM", p => p.StartupRate), ("core water", "%", p => p.CoreWater * 100),
    ("overdrive heat", "%", p => p.OverdriveHeat * 100),
    ("battery", "%", p => p.Battery * 100), ("fuel damage", "%", p => p.FuelDamage * 100), ("steam generator level", "%", p => p.SteamGeneratorLevel),
];

// 1. Steady full power with fresh LEU
{
    var run = new Recorder(Plant.Steady(1.0), Core);
    run.Run(300);
    var p = run.Plant;
    Check("1 steady 100 %", Math.Abs(p.TAvg - 300) <= 1 && p.ControlBank is > 0.65 and < 0.75 && Math.Abs(p.ElectricOutput - 5400) <= 100,
        $"T-avg {p.TAvg:0.0} °C, control bank {p.ControlBank * 100:0.0} %, {p.ElectricOutput:0} kW gross, T-hot {p.THot:0.0}, T-cold {p.TCold:0.0}, " +
        $"hot pellet {p.HotPelletTemp:0}, hot cladding {p.HotCladTemp:0} °C, margin {p.HeatRemovalMargin:0.00}, steam {p.SteamPressure:0.00} MPa, xenon {p.XenonReactivity:0} pcm");
    run.Save(outDir, "test1-steady", "Test 1: steady 100 % power, fresh LEU",
        ["power", "heat"], ["T-avg", "T-hot"], ["control bank"], ["generator"]);
}

// 2. Load step 50 % -> 80 % with auto-rods and the governor
{
    var run = new Recorder(Plant.Steady(0.5), Core);
    run.Run(10);
    run.Mark("load 50 -> 80 %");
    run.Plant.GridLoad = LoadFor(run.Plant, 0.8);
    run.Run(110);
    var after = run.Series("T-avg").Where(s => s.Time > 10).ToList();
    double dip = 300 - after.Min(s => s.Value);
    double settled = after.Where(s => Math.Abs(s.Value - 300) > 1).Select(s => s.Time - 10).DefaultIfEmpty(0).Max();
    double vMin = run.Series("voltage").Where(s => s.Time > 10).Min(s => s.Value), vMax = run.Max("voltage");
    Check("2 load step 50 -> 80 %", dip <= 5 && settled <= 60 && vMin >= 0.9 && vMax <= 1.3 && !run.Plant.ReactorTripped,
        $"T-avg dip {dip:0.0} °C, back within 1 °C after {settled:0} s, voltage {vMin:0.00}-{vMax:0.00}, rotor low {run.Min("rotor speed"):0.0} %, power now {run.Plant.Power * 100:0} %");
    run.Save(outDir, "test2-load-step", "Test 2: load step 50 -> 80 % (auto-rods + governor)",
        ["power", "heat"], ["T-avg"], ["control bank"], ["voltage"], ["rotor speed"]);
}

// 3 and 4. Trip from full power: the xenon stall
(double Start, double End, double At90, double Min, Recorder Run) Stall(Fuel fuel, double burnup)
{
    var run = new Recorder(Plant.Steady(1.0, fuel, burnup), Core);
    run.Plant.BatteryCapacity = 1e9;  // shore power: this test is about xenon only
    run.Run(10);
    run.Plant.ScramButton = true;
    run.Run(40 * 60);
    var spare = run.Series("spare with rods out").Select(s => (Time: s.Time - 10, s.Value)).Where(s => s.Time > 0).ToList();
    var stalled = spare.Where(s => s.Value < 0).ToList();
    return (stalled.Count > 0 ? stalled[0].Time : double.NaN, stalled.Count > 0 ? stalled[^1].Time : double.NaN,
        spare.First(s => s.Time >= 90).Value, spare.Min(s => s.Value), run);
}
{
    var (start, end, at90, min, run) = Stall(Fuel.LEU, 0.4);
    Check("3 trip, mid-life LEU: stall", at90 > 0 && start / 60 is > 2.5 and < 4.5 && end / 60 is > 8 and < 10.5,
        $"spare {at90:+0;-0} pcm at 90 s; no restart from {start / 60:0.0} to {end / 60:0.0} min; xenon peak {run.Min("xenon"):0} pcm " +
        $"at {(run.Series("xenon").MinBy(s => s.Value).Time - 10) / 60:0.0} min; worst spare {min:0} pcm");
    run.Save(outDir, "test3-stall-midlife-leu", "Test 3: trip from 100 %, mid-life LEU (+5,000 pcm): the reactor stall",
        ["power", "heat"], ["xenon"], ["spare with rods out"]);

    var (_, _, _, minHeu, runHeu) = Stall(Fuel.HEU, 0.3);
    Check("4 trip, HEU: no stall", minHeu > 0, $"lowest spare {minHeu:0} pcm (never below zero)");
    runHeu.Save(outDir, "test4-no-stall-heu", "Test 4: same trip with HEU (+8,000 pcm): never stalls",
        ["xenon"], ["spare with rods out"]);

    var (lateStart, lateEnd, _, _, _) = Stall(Fuel.LEU, 0.8);
    var (_, _, _, freshMin, _) = Stall(Fuel.LEU, 0);
    var cold = new Plant { FuelTemp = 40, CoreTemp = 40, LoopTemp = 40 };
    Console.WriteLine($"     (info) cold (40 °C) shutdown margin, fresh LEU, both banks in, no xenon: {-cold.ReactivityWith(0, 0):0} pcm; " +
        $"hot zero power critical at control bank {Plant.Steady(1e-6).ControlBank * 100:0} %");
    Console.WriteLine($"     (info) late LEU stalls {lateStart / 60:0.0}-{lateEnd / 60:0.0} min; fresh LEU worst spare {freshMin:+0;-0} pcm");
}

// 5. Cooling after a trip
{
    var run = new Recorder(Plant.Steady(1.0), Core);
    run.Run(10);
    run.Plant.ScramButton = true;
    run.Plant.Pumps = [PumpSpeed.Slow, PumpSpeed.Slow];
    run.Mark("trip, pumps to slow");
    run.Run(30 * 60);
    double hottest = run.Series("hot cladding").Where(s => s.Time > 12).Max(s => s.Value);
    Check("5a trip, slow pumps, 30 min", hottest < 400, $"hottest cladding after the trip {hottest:0} °C, decay heat at 2 min / 10 min / 30 min: " +
        $"{run.Series("heat").First(s => s.Time >= 130).Value:0.0} / {run.Series("heat").First(s => s.Time >= 610).Value:0.0} / {run.Plant.CoreHeat / Plant.RatedHeat * 100:0.0} %");
    run.Save(outDir, "test5a-trip-slow-pumps", "Test 5a: trip, pumps on slow (batteries), 30 min",
        ["heat"], ["T-avg", "T-hot"], ["hot cladding"], ["flow"]);

    var dry = new Recorder(Plant.Steady(1.0), Core);
    dry.Run(10);
    var p = dry.Plant;
    p.ScramButton = true;
    p.Pumps = [PumpSpeed.Off, PumpSpeed.Off];
    p.NaturalCirculation = false;
    p.AutoFeed = p.AuxiliaryFeed = false;
    p.SteamGeneratorLevel = 0;
    dry.Mark("trip, no pumps, dry steam generator");
    dry.Run(10 * 60);
    double damage = dry.Series("hot cladding").FirstOrDefault(s => s.Value > 800).Time - 10;
    Check("5b trip, no cooling at all", damage / 60 is > 2.5 and < 5, $"fuel damage (cladding > 800 °C) {damage / 60:0.0} min after the trip");
    dry.Save(outDir, "test5b-no-cooling", "Test 5b: trip with no pumps, no natural circulation, dry steam generator",
        ["heat"], ["T-hot"], ["core water"], ["hot cladding", "hot pellet"]);
}

// 6. Both pumps lost at full power, protection bypassed
{
    var run = new Recorder(Plant.Steady(1.0), Core);
    run.Plant.TripsBypassed = true;
    run.Run(10);
    run.Plant.Pumps = [PumpSpeed.Off, PumpSpeed.Off];
    run.Mark("both pumps lost, trips bypassed");
    run.Run(120);
    double over = run.Series("hot cladding").FirstOrDefault(s => s.Value > 1200).Time - 10;
    Check("6 pumps lost at 100 %, no trip", over is > 0 and <= 45, $"cladding > 1,200 °C after {over:0} s (power fell to {run.Plant.Power * 100:0} % on its own)");
    run.Save(outDir, "test6-loss-of-flow", "Test 6: both pumps lost at 100 % with the trips bypassed",
        ["power", "heat"], ["flow"], ["heat removal margin"], ["hot cladding", "hot pellet"]);
}

// 7. Holding the rod-withdraw button from hot zero power
{
    var free = new Recorder(Plant.Steady(1e-6), Core);
    free.Plant.InterlocksBypassed = free.Plant.ProtectionDisabled = true;
    free.Run(5);
    free.Mark("withdraw held, nothing stops it");
    free.Plant.ControlBankMove = 1;
    double prompt = double.NaN;
    free.Run(20, p => { if (p.Reactivity >= p.Beta && double.IsNaN(prompt)) { prompt = p.Time - 5; } });
    Check("7a rod withdrawal, interlocks off", prompt is >= 1 and <= 4, $"prompt critical after {prompt:0.0} s");
    free.Save(outDir, "test7a-rods-no-interlocks", "Test 7a: rod withdrawal held from hot zero power, interlocks and RPS off",
        ["reactivity"], ["control bank"], ["startup rate"]);

    var safe = new Recorder(Plant.Steady(1e-6), Core);
    safe.Run(5);
    safe.Mark("withdraw held");
    safe.Plant.ControlBankMove = 1;
    safe.Run(60);
    var p = safe.Plant;
    double settledRate = safe.Series("startup rate").Where(s => s.Time > 30).Average(s => s.Value);
    Check("7b rod withdrawal, interlocks on", safe.Max("reactivity") < p.Beta && !p.ReactorTripped && settledRate is > 2 and < 3.5,
        $"max reactivity {safe.Max("reactivity"):0} pcm, startup rate held at {settledRate:0.00} DPM (peak {safe.Max("startup rate"):0.00}), " +
        $"bank stopped at {p.ControlBank * 100:0.0} %{(p.ReactorTripped ? ", TRIPPED: " + p.TripCause : "")}");
    safe.Save(outDir, "test7b-rods-interlocks", "Test 7b: rod withdrawal held from hot zero power, interlocks working",
        ["reactivity"], ["control bank"], ["startup rate"]);
}

// 8. Load rejection 100 % -> 20 % in one second
Recorder Rejection(bool dumpBroken)
{
    var run = new Recorder(Plant.Steady(1.0), Core);
    run.Plant.SteamDumpBroken = dumpBroken;
    run.Run(10);
    run.Mark("load 100 -> 20 %");
    double from = run.Plant.GridLoad, to = LoadFor(run.Plant, 0.2);
    double t = 0;
    run.Run(300, p => { t += Plant.Dt; p.GridLoad = from + (to - from) * Math.Min(1, t); });
    return run;
}
{
    var run = Rejection(false);
    var p = run.Plant;
    Check("8a load rejection, steam dump working", !p.TurbineTripped && !p.ReactorTripped && run.Max("rotor speed") < 110,
        $"no trip; rotor peak {run.Max("rotor speed"):0.0} %, T-hot peak {run.Max("T-hot"):0.0} °C, dump peak {run.Max("steam dump"):0} %, power now {p.Power * 100:0} %");
    run.Save(outDir, "test8a-load-rejection", "Test 8a: load rejection 100 -> 20 % with the steam dump",
        ["power", "heat"], ["T-avg", "T-hot"], ["steam dump"], ["rotor speed"], ["voltage"]);

    var broken = Rejection(true);
    var trip = broken.Events.FirstOrDefault(e => e.Text.Contains("trip"));
    bool tripped = trip.Text != null && trip.Time - 10 <= 120 && (trip.Text.Contains("T-hot") || trip.Text.Contains("high"));
    Check("8b load rejection, steam dump broken", tripped,
        $"{trip.Text ?? "no trip"} {(trip.Text != null ? $"{trip.Time - 10:0} s after the load drop" : "")}; T-hot peak {broken.Max("T-hot"):0.0} °C, steam peak {broken.Max("steam pressure"):0.00} MPa");
    broken.Save(outDir, "test8b-load-rejection-no-dump", "Test 8b: load rejection 100 -> 20 % with the steam dump broken",
        ["power", "heat"], ["T-avg", "T-hot"], ["steam pressure"], ["primary pressure"], ["rotor speed"]);
}

// 9. Determinism: the same inputs from the same save give a bit-identical 10-minute run
{
    var json = new JsonSerializerOptions { IncludeFields = true };
    void Script(Plant p, int step)
    {
        if (step == 30 * 20) { p.GridLoad = LoadFor(p, 0.6); }
        if (step == 200 * 20) { p.ScramButton = true; }
        if (step == 260 * 20) { p.Pumps = [PumpSpeed.Slow, PumpSpeed.Fast]; }
        if (step == 400 * 20) { p.ResetTrip(); p.ControlBankMove = 1; }
    }
    string Run(Plant p)
    {
        for (int i = 0; i < 600 * 20; i++) { Script(p, i); p.Step(); }
        return JsonSerializer.Serialize(p, json);
    }
    string save = JsonSerializer.Serialize(Plant.Steady(1.0), json);
    string a = Run(JsonSerializer.Deserialize<Plant>(save, json)!);
    string b = Run(JsonSerializer.Deserialize<Plant>(save, json)!);
    string c = Run(Plant.Steady(1.0));
    Check("9 determinism", a == b && b == c, a == b && b == c ? "three 10-minute runs (two from a save, one fresh) end bit-identical" : "runs differ");
}

// 10. Overdrive (design/11): 120 % voltage until the generator overheats; a load drop in overdrive burns junction boxes
{
    var run = new Recorder(Plant.Steady(0.8), Core);
    run.Run(10);
    run.Mark("overdrive 120 %");
    run.Plant.Overdrive = 1.2;
    double cooling = double.NaN;
    run.Run(300, p => { if (p.OverdriveCooling && double.IsNaN(cooling)) { cooling = p.Time - 10; } });
    double vMax = run.Max("voltage");
    Check("10a overdrive", vMax >= 1.18 && cooling is > 100 and < 200 && !run.Plant.ReactorTripped,
        $"voltage up to {vMax:0.00}, forced cool-down after {cooling:0} s, power peak {run.Max("power"):0} %");
    run.Save(outDir, "test10a-overdrive", "Test 10a: overdrive to 120 % from 80 % load",
        ["power"], ["voltage"], ["overdrive heat"], ["T-avg"]);

    var drop = new Recorder(Plant.Steady(0.8), Core);
    drop.Run(10);
    drop.Plant.Overdrive = 1.2;
    drop.Run(50);
    drop.Mark("load drops to 30 % in overdrive");
    drop.Plant.GridLoad = LoadFor(drop.Plant, 0.3);
    drop.Run(60);
    double peak = drop.Max("voltage");
    double back = drop.Series("voltage").Where(s => s.Time > 60 && s.Value > 1.25).Select(s => s.Time - 60).DefaultIfEmpty(0).Max();
    Check("10b load drop in overdrive", peak > 2, $"voltage peaks at {peak:0.00} (junction boxes burn above 2.0), back under 1.25 after {back:0} s");
    drop.Save(outDir, "test10b-overdrive-load-drop", "Test 10b: load drops to 30 % while in overdrive",
        ["voltage"], ["power"]);
}

// 11-13. The AUTO switch, and what happens to a tripped reactor nobody looks after (design/10, Q3)
{
    var start = new Recorder(Plant.Steady(1e-6), Core);
    start.Plant.Automation = true;
    start.Plant.GridLoad = LoadFor(start.Plant, 0.6);
    double online = double.NaN;
    start.Run(15 * 60, p => { if (!p.TurbineTripped && double.IsNaN(online)) { online = p.Time; } });
    var s = start.Plant;
    Check("11 automatic start-up from hot standby", online / 60 < 8 && !s.ReactorTripped && Math.Abs(s.Voltage - 1) < 0.05 && Math.Abs(s.TAvg - 300) < 2,
        $"turbine online after {online / 60:0.0} min, {(s.ReactorTripped ? "tripped: " + s.TripCause : "running")}, power now {s.Power * 100:0} %, voltage {s.Voltage:0.00}, T-avg {s.TAvg:0.0} °C, peak startup rate {start.Max("startup rate"):0.00} DPM");
    start.Save(outDir, "test11-auto-startup", "Test 11: AUTO start-up from hot standby to 60 % load",
        ["power"], ["startup rate"], ["control bank"], ["T-avg"], ["generator"]);

    var alone = new Recorder(Plant.Steady(1.0, Fuel.LEU, 0.4), Core);
    alone.Plant.Automation = true;
    alone.Run(10);
    alone.Plant.ScramButton = true;
    double flat = double.NaN, melted = double.NaN;
    alone.Run(120 * 60, p =>
    {
        if (p.Battery <= 0 && double.IsNaN(flat)) { flat = p.Time - 10; }
        if (p.Melted && double.IsNaN(melted)) { melted = p.Time - 10; }
    });
    Check("12 tripped and left alone: meltdown", melted / 60 is > 20 and < 90,
        $"battery flat after {flat / 60:0.0} min, steam generator dry, core melted {melted / 60:0.0} min after the trip");
    alone.Save(outDir, "test12-left-alone", "Test 12: trip from 100 %, nobody resets it (AUTO on)",
        ["battery"], ["steam generator level"], ["core water"], ["hot cladding"], ["fuel damage"]);

    var saved = new Recorder(Plant.Steady(1.0, Fuel.LEU, 0.4), Core);
    saved.Plant.Automation = true;
    saved.Run(10);
    saved.Plant.ScramButton = true;
    saved.Run(10 * 60);
    saved.Mark("reset after the stall");
    saved.Plant.ResetTrip();
    saved.Run(20 * 60);
    var r = saved.Plant;
    Check("13 tripped, restarted after the stall", !r.TurbineTripped && r.FuelDamage == 0 && r.Battery > 0.3,
        $"{(r.ReactorTripped ? "tripped: " + r.TripCause : "running")}, battery low point {saved.Min("battery"):0} %, now {r.Battery * 100:0} %, power {r.Power * 100:0} %, no fuel damage");
    saved.Save(outDir, "test13-restart", "Test 13: trip, wait out the stall, reset at 10 min (AUTO on)",
        ["power"], ["battery"], ["spare with rods out"], ["generator"]);
}

// 14. Refuel the safe way: one canister running, scram, load two more, reset, AUTO to 60 % load
{
    var fuel = new Recorder(Plant.Steady(1e-6, Fuel.LEU, 0, 1), Core);
    fuel.Plant.Automation = true;
    fuel.Plant.ScramButton = true;
    fuel.Run(5);
    fuel.Plant.Canisters = 3;
    fuel.Run(30);
    double shut = fuel.Plant.Reactivity;
    fuel.Mark("reset");
    fuel.Plant.ScramButton = false;
    fuel.Plant.ResetTrip();
    fuel.Plant.GridLoad = LoadFor(fuel.Plant, 0.6);
    double online = double.NaN;
    fuel.Run(15 * 60, p => { if (!p.TurbineTripped && double.IsNaN(online)) { online = p.Time - 35; } });
    var f = fuel.Plant;
    Check("14 refuelled while scrammed, then AUTO start-up", shut < -1000 && online / 60 < 10 && !f.ReactorTripped && Math.Abs(f.Voltage - 1) < 0.05,
        $"reactivity while loading {shut:0} pcm, turbine online after {online / 60:0.0} min, power {f.Power * 100:0} %, voltage {f.Voltage:0.00}");
    fuel.Save(outDir, "test14-refuel-restart", "Test 14: scram, refuel, reset, AUTO",
        ["power"], ["startup rate"], ["control bank"], ["T-avg"], ["steam pressure"]);
}

// 14c. A worn pump bearing at full power is a nuisance, not a scram
{
    var worn = new Recorder(Plant.Steady(1, Fuel.LEU, 0.3), Core);
    worn.Plant.Automation = true;
    worn.Plant.GridLoad = LoadFor(worn.Plant, 1);
    worn.Run(10);
    worn.Plant.WornPumpBearing = true;
    worn.Run(300);
    var w = worn.Plant;
    Check("14c worn pump bearing at full power", !w.ReactorTripped && w.Flow > 0.8 && w.HeatRemovalMargin > 1.3,
        $"{(w.ReactorTripped ? "tripped: " + w.TripCause : "running")}, flow {w.Flow * 100:0} %, margin {w.HeatRemovalMargin:0.00}, power {w.Power * 100:0} %");
    var fouled = new Recorder(Plant.Steady(1, Fuel.LEU, 0.3), Core);
    fouled.Plant.Automation = true;
    fouled.Plant.GridLoad = LoadFor(fouled.Plant, 1);
    fouled.Run(10);
    fouled.Plant.SteamGeneratorFouling = 0.4;
    fouled.Run(300);
    var g = fouled.Plant;
    Check("14c fouled steam generator at full power", !g.ReactorTripped,
        $"{(g.ReactorTripped ? "tripped: " + g.TripCause : "running")}, T-hot {g.THot:0.0} °C, T-avg {g.TAvg:0.0} °C, power {g.Power * 100:0} %, voltage {g.Voltage:0.00}");
}

// 14b. The same with a full core of four fresh canisters: strong cores go critical before the central rod is out
foreach (Fuel kind in new[] { Fuel.LEU, Fuel.HEU, Fuel.FuMOX })
{
    var full = new Recorder(Plant.Steady(1e-6, kind, 0, 1), Core);
    full.Plant.Automation = true;
    full.Plant.ScramButton = true;
    full.Run(5);
    full.Plant.Canisters = 4;
    full.Run(30);
    full.Mark("reset");
    full.Plant.ScramButton = false;
    full.Plant.ResetTrip();
    full.Plant.GridLoad = LoadFor(full.Plant, 0.6);
    double online = double.NaN, peakRate = 0;
    full.Run(15 * 60, p => { if (!p.TurbineTripped && double.IsNaN(online)) { online = p.Time - 35; } peakRate = Math.Max(peakRate, p.StartupRate); });
    var f = full.Plant;
    Check($"14b four fresh {kind} canisters, AUTO start-up", online / 60 < 4.5 && !f.ReactorTripped && Math.Abs(f.Voltage - 1) < 0.05 && peakRate < 4,
        $"turbine online after {online / 60:0.0} min, power {f.Power * 100:0} %, voltage {f.Voltage:0.00}, T-avg {f.TAvg:0.0}, central rod {f.ShutdownBank * 100:0} % out, " +
        $"peak startup rate {peakRate:0.00} DPM, {(f.ReactorTripped ? "tripped: " + f.TripCause : "running")}");
    full.Save(outDir, $"test14b-four-{kind}", $"Test 14b: four fresh {kind} canisters, AUTO",
        ["power"], ["startup rate"], ["control bank"], ["T-avg"], ["steam pressure"]);
}

// 15-17. Canister count (design/13): one canister gives full power; more give margin and cooler fuel, but more reactivity
{
    var one = new Recorder(Plant.Steady(1.0, Fuel.LEU, 0, 1), Core);
    one.Run(300);
    var four = new Recorder(Plant.Steady(1.0, Fuel.LEU, 0, 4), Core);
    four.Run(300);
    Check("15 one canister holds full power", !one.Plant.ReactorTripped && one.Plant.Power > 0.97 && one.Plant.HotCladTemp < 630,
        $"power {one.Plant.Power * 100:0} %, hot pellet {one.Plant.HotPelletTemp:0} °C (four canisters: {four.Plant.HotPelletTemp:0} °C), hot cladding {one.Plant.HotCladTemp:0} °C");
    double extra = Plant.Steady(1e-6, Fuel.LEU, 0, 4).SpareReactivity - Plant.Steady(1e-6, Fuel.LEU, 0, 1).SpareReactivity;
    var allIn = new Plant { Canisters = 4, Fuel = Fuel.FuMOX };
    Check("16 more canisters, more reactivity, still shut down", extra is > 2000 and < 2800 && allIn.ReactivityWith(0, 0) < 0,
        $"four canisters hold {extra:0} pcm more than one; four fulgurium with every rod in: {allIn.ReactivityWith(0, 0):0} pcm");
    double worst = Enum.GetValues<Fuel>().Max(f => new Plant { Canisters = 4, Fuel = f, FuelTemp = 40, CoreTemp = 40, LoopTemp = 40 }.ReactivityWith(0, 1));
    Check("16b central rod out alone never makes it critical", worst < -300, $"strongest core (four canisters, cold 40 °C), central rod out, control bank in: {worst:0} pcm");

    double Life(int canisters)
    {
        var p = Plant.Steady(1.0, Fuel.LEU, 0, canisters);
        p.BatteryCapacity = 1e9;
        double start = p.Burnup;
        for (int i = 0; i < 600 * 20; i++) { p.Step(); }
        return 600 / (p.Burnup - start) / 60;
    }
    double life1 = Life(1), life2 = Life(2);
    Check("17 canister life", life1 is > 38 and < 52 && Math.Abs(life2 / life1 - 2) < 0.15,
        $"one LEU canister lasts {life1:0} min at full power, two last {life2:0} min");
}

// 18-20. Limp mode, flooding the core, and the sub's batteries carrying the pumps
{
    var limp = new Recorder(Plant.Steady(0.15), Core);
    limp.Plant.PowerCap = 0.2;
    limp.Run(10);
    limp.Plant.GridLoad = LoadFor(limp.Plant, 0.6);
    limp.Run(300);
    Check("18 limp mode trips above 30 %", limp.Plant.ReactorTripped && limp.Plant.TripCause.Contains("limp"),
        $"{(limp.Plant.ReactorTripped ? "tripped: " + limp.Plant.TripCause : "running")}, power peak {limp.Max("power"):0} %");

    var flood = new Recorder(Plant.Steady(1.0), Core);
    flood.Plant.TripsBypassed = true;
    flood.Run(10);
    flood.Plant.Pumps = [PumpSpeed.Off, PumpSpeed.Off];
    flood.Run(10);
    flood.Mark("sea flood valve opened");
    flood.Plant.Flooded = true;
    flood.Run(600);
    var fl = flood.Plant;
    Check("19 sea flood stops a meltdown", fl.ReactorTripped && fl.FuelDamage < 0.2 && fl.HotCladTemp < 60 && fl.Reactivity < -10000,
        $"fuel damage {fl.FuelDamage * 100:0} %, cladding peak {flood.Max("hot cladding"):0} °C, now {fl.HotCladTemp:0} °C, reactivity {fl.Reactivity:0} pcm");
    flood.Save(outDir, "test19-sea-flood", "Test 19: pumps lost at 100 %, trips bypassed, sea flood valve after 10 s",
        ["power", "heat"], ["hot cladding"], ["reactivity"]);

    var shore = Plant.Steady(1.0);
    shore.ScramButton = true;
    shore.ExternalPower = true;
    for (int i = 0; i < 30 * 60 * 20; i++) { shore.Step(); }
    Check("20 sub batteries carry the pumps", shore.Battery == 1 && shore.FuelDamage == 0, $"reactor battery {shore.Battery * 100:0} % after 30 min tripped, no fuel damage");
}

// 21. The turbine rolled on a shut-down core (the old bug: it drained the steam, cooled the plant to 225 °C, fired safety
// injection, and the boron never washed out). The console won't allow it any more, so the plant must stay warm.
{
    var dead = Plant.Steady(1e-6);
    dead.GridLoad = 2000;
    bool allowed = dead.CanStartTurbine;
    dead.StartTurbine();
    double lowest = 999;
    for (int i = 0; i < 10 * 60 * 20; i++) { dead.Step(); lowest = Math.Min(lowest, dead.TAvg); }
    Check("21 turbine on a dead core can't cool the plant down", !allowed && !dead.SafetyInjection && dead.Boron > -1 && lowest > 270,
        $"start allowed: {allowed}; {dead.TurbineTripCause}; T-avg low point {lowest:0} °C, safety injection {dead.SafetyInjection}, boron {dead.Boron:0} pcm");
}

// 22. Safety injection after a real cool-down resets itself once pressure is back, and the boron washes out.
{
    var si = Plant.Steady(1e-6);
    si.PrimaryPressure = 11;
    si.Step();
    bool fired = si.SafetyInjection;
    for (int i = 0; i < 8 * 60 * 20; i++) { si.Step(); }
    Check("22 safety injection clears and its boron washes out", fired && !si.SafetyInjection && si.Boron > -1,
        $"fired {fired}, pressure now {si.PrimaryPressure:0.0} MPa, injection {si.SafetyInjection}, boron {si.Boron:0} pcm after 8 min");
}

// 23. A manual scram at full power, then a manual restart: reset, central rod out, rods up, wait out the xenon, start the turbine.
{
    var man = Plant.Steady(1.0);
    man.GridLoad = LoadFor(man, 0.6);
    man.ScramButton = true;
    for (int i = 0; i < 30 * 20; i++) { man.Step(); }
    man.ResetTrip();
    man.AutoRods = false;
    man.ShutdownBankOut = true;
    man.RodTarget = 1;
    double wait = man.XenonWait(), critical = -1, online = -1;
    for (int i = 0; i < 25 * 60 * 20; i++)
    {
        man.Step();
        if (critical < 0 && man.Power > 0.01 && man.StartupRate > 0.3) { critical = man.Time; }
        if (online < 0) { man.RodTarget = man.Power < 0.05 ? 1 : man.ControlBank; }  // pull to 5 %, the rod block keeps it gentle
        if (online < 0 && man.CanStartTurbine) { man.StartTurbine(); online = man.Time; }
        // Then by hand, as the advice line says: rods up while the volts are low, down if it runs hot.
        if (online > 0) { man.RodTarget = Math.Clamp(man.ControlBank + (man.TAvg > 305 ? -0.01 : man.Voltage < 0.98 && man.TAvg < 302 ? 0.01 : 0), 0, 1); }
    }
    Check("23 manual restart after a manual scram", online > 0 && !man.ReactorTripped && !man.TurbineTripped && man.Power > 0.3,
        $"xenon wait shown at reset {wait / 60:0.0} min, critical at {critical / 60:0.0} min, turbine at {online / 60:0.0} min, power now {man.Power * 100:0} %, {(man.ReactorTripped ? man.TripCause : "running")}");
}

// 24. AUTO at 60 % loses the turbine (a breaker), then has to pick the load back up on its own within three minutes.
{
    var lost = Plant.Steady(0.6);
    lost.Automation = true;
    lost.GridLoad = LoadFor(lost, 0.6);
    for (int i = 0; i < 30 * 20; i++) { lost.Step(); }
    lost.TurbineTripped = true;
    var trace = new List<string>();
    for (int i = 0; i < 180 * 20; i++)
    {
        lost.Step();
        if (i % (20 * 20) == 0) { trace.Add($"{i / 20}s P{lost.Power * 100:0} T{lost.TAvg:0} {(lost.TurbineTripped ? "off" : "on")} {lost.TurbineTripCause}"); }
    }
    Check("24 AUTO picks the load back up after a turbine trip", !lost.TurbineTripped && !lost.ReactorTripped && lost.Power > 0.4 && Math.Abs(lost.Voltage - 1) < 0.05,
        $"power {lost.Power * 100:0} %, voltage {lost.Voltage:0.00}, {(lost.ReactorTripped ? lost.TripCause : "running")}; " + string.Join(" | ", trace));
}

// 25. AUTO at 60 % on four canisters: one is pulled for a second and put back. It must not fall into a long restart.
{
    var pull = Plant.Steady(0.6, Fuel.LEU, 0, 4);
    pull.Automation = true;
    pull.GridLoad = LoadFor(pull, 0.6);
    for (int i = 0; i < 60 * 20; i++) { pull.Step(); }
    pull.Canisters = 3;
    for (int i = 0; i < 20; i++) { pull.Step(); }
    pull.Canisters = 4;
    var trace = new List<string>();
    double low = 999;
    for (int i = 0; i < 180 * 20; i++)
    {
        pull.Step();
        low = Math.Min(low, pull.TAvg);
        if (i % (20 * 20) == 0) { trace.Add($"{i / 20}s P{pull.Power * 100:0} T{pull.TAvg:0} {(pull.TurbineTripped ? "off " : "on")}{pull.TurbineTripCause}"); }
    }
    Check("25 a canister pulled for a second at 60 %", !pull.TurbineTripped && pull.Power > 0.4,
        $"power {pull.Power * 100:0} %, T-avg low {low:0} °C; " + string.Join(" | ", trace));
}

// 26. The in-game self-test's run: AUTO at 60 % on four canisters with a worn pump, the turbine knocked off for 2 s, then
// a canister pulled for a second a minute later. It must be back on the load two minutes after that.
{
    var g = Plant.Steady(0.6, Fuel.LEU, 0, 4);
    g.Automation = true;
    g.WornPumpBearing = true;
    g.GridLoad = LoadFor(g, 0.6);
    for (int i = 0; i < 60 * 20; i++) { g.Step(); }
    g.TurbineTripped = true;
    for (int i = 0; i < 2 * 20; i++) { g.Step(); }
    g.ResetTrip();
    var trace = new List<string>();
    for (int i = 0; i < 60 * 20; i++)
    {
        g.Step();
        if (i % (10 * 20) == 0) { trace.Add($"{i / 20}s P{g.Power * 100:0} T{g.TAvg:0} CB{g.ControlBank:0.00} {(g.AutoRods ? "A" : "-")}{(g.TurbineTripped ? "off" : "on")}"); }
    }
    g.Canisters = 3;
    for (int i = 0; i < 20; i++) { g.Step(); }
    g.Canisters = 4;
    for (int i = 0; i < 120 * 20; i++)
    {
        g.Step();
        if (i % (20 * 20) == 0) { trace.Add($"+{i / 20}s P{g.Power * 100:0} T{g.TAvg:0} CB{g.ControlBank:0.00} {(g.AutoRods ? "A" : "-")}{(g.TurbineTripped ? "off" : "on")}"); }
    }
    Check("26 the in-game run: turbine trip, then a pulled canister", !g.TurbineTripped && g.Power > 0.4,
        $"power {g.Power * 100:0} %; " + string.Join(" | ", trace));
}

// 27. AUTO on four fresh canisters (a strong core: critical before the central rod is out) after a scram and a reset.
// It must climb back to the load, not hang at a few percent with the central rod stepping in and out.
{
    var s = Plant.Steady(0.6, Fuel.LEU, 0, 4);
    s.Automation = true;
    s.GridLoad = LoadFor(s, 0.6);
    for (int i = 0; i < 30 * 20; i++) { s.Step(); }
    s.ScramButton = true;
    for (int i = 0; i < 5 * 20; i++) { s.Step(); }
    s.ResetTrip();
    var trace = new List<string>();
    int online = -1;
    for (int i = 0; i < 10 * 60 * 20; i++)
    {
        s.Step();
        if (online < 0 && !s.TurbineTripped) { online = i / 20; }
        if (i % (60 * 20) == 0) { trace.Add($"{i / 20}s P{s.Power * 100:0.0} T{s.TAvg:0} SB{s.ShutdownBank:0.00} CB{s.ControlBank:0.00} {(s.AutoRods ? "A" : "-")}{(s.TurbineTripped ? "off" : "on")}"); }
    }
    Check("27 AUTO restart after a scram on a strong core", !s.TurbineTripped && !s.ReactorTripped && s.Power > 0.4,
        $"turbine at {online} s, power {s.Power * 100:0} % after 10 min; " + string.Join(" | ", trace));
}

// 28. A manual scram on a strong core (four fresh canisters), then RESET and nothing else. The central rod switch dropped
// to IN with the scram, so the rods stay in and the core stays shut down: a reset never restarts the reactor by itself.
{
    var r = Plant.Steady(0.6, Fuel.LEU, 0, 4);
    r.GridLoad = LoadFor(r, 0.6);
    r.AutoRods = false;
    r.RodTarget = r.ControlBank;
    for (int i = 0; i < 20 * 20; i++) { r.Step(); }
    r.ScramButton = true;
    for (int i = 0; i < 10 * 20; i++) { r.Step(); }
    r.ResetTrip();
    r.RodTarget = 0;  // the game drops the lever with the rods
    for (int i = 0; i < 3 * 60 * 20; i++) { r.Step(); }
    Check("28 RESET after a manual scram leaves the core shut down", !r.ShutdownBankOut && r.ShutdownBank < 0.01 && r.StartupRate < 0 && r.Power < 0.01,
        $"central rod {(r.ShutdownBankOut ? "OUT" : "IN")} at {r.ShutdownBank * 100:0} %, power {r.Power * 100:0.0000} % after 3 min and falling ({r.StartupRate:0.00} DPM)");
}

// 29. A new sub: cold (40 °C, no pressure), pumps off. It sits there safely, then AUTO heats, pressurizes and starts it
// in three minutes from the pumps going on (the user's target), and keeps running.
foreach (int canisters in new[] { 1, 4 })
{
    var cold = Plant.Cold(Fuel.LEU, canisters);
    cold.ExternalPower = true;
    for (int i = 0; i < 5 * 60 * 20; i++) { cold.Step(); }
    bool calm = !cold.ReactorTripped && !cold.SafetyInjection && cold.Boron == 0;
    cold.Pumps = [PumpSpeed.Fast, PumpSpeed.Fast];
    cold.Automation = true;
    double start = cold.Time, online = -1;
    for (int i = 0; i < 10 * 60 * 20 && !cold.ReactorTripped; i++)
    {
        cold.Step();
        if (online < 0 && !cold.TurbineTripped) { online = cold.Time - start; }
        if (online > 0 && cold.Time - start > online + 120) { break; }
    }
    Check($"29 cold start on AUTO, {canisters} LEU", calm && online > 0 && online <= 210 && !cold.ReactorTripped && !cold.TurbineTripped && cold.Void < 1,
        $"5 min cold and idle: {(calm ? "calm" : "NOT calm")}; turbine {online / 60:0.00} min after the pumps, " +
        $"{(cold.ReactorTripped ? cold.TripCause : "running")} 2 min later, power {cold.Power * 100:0} %, T-avg {cold.TAvg:0} °C");
}

// 29b. The same start by hand, a player doing only what the advice line says: pumps fast, central rod out, rods up until
// power rises (not over 3 DPM), under 5 % until 13 MPa, heat at 60-80 % to 275 °C, ease off, START TURBINE, then AUTO.
foreach (int canisters in new[] { 1, 4 })
{
    var man = Plant.Cold(Fuel.LEU, canisters);
    man.ExternalPower = true;
    for (int i = 0; i < 60 * 20; i++) { man.Step(); }
    man.Pumps = [PumpSpeed.Fast, PumpSpeed.Fast];
    man.ShutdownBankOut = true;
    double start = man.Time, online = -1, peak = 0;
    for (int i = 0; i < 10 * 60 * 20 && !man.ReactorTripped; i++)
    {
        man.Step();
        peak = Math.Max(peak, man.StartupRate);
        if (i % 20 != 0 || online > 0) { continue; }
        // Lever up 3 % a second while nothing happens, 1 % while it climbs slowly, hold when it climbs; the rod block does the rest.
        double cap = man.PrimaryPressure < 13 ? 0.04 : man.TAvg < 275 ? 0.8 : 0.5;
        man.RodTarget = man.StartupRate > 4 || man.Power > cap ? man.ControlBank - 0.01
            : man.Power > cap * 0.75 ? man.ControlBank
            : man.StartupRate < 0.5 ? Math.Min(1, man.ControlBank + 0.03) : man.StartupRate < 2 ? Math.Min(1, man.ControlBank + 0.01) : man.ControlBank;
        if (man.CanStartTurbine) { man.StartTurbine(); man.Automation = true; online = man.Time - start; }
    }
    for (int i = 0; i < 120 * 20 && online > 0; i++) { man.Step(); }
    Check($"29b cold start by hand, {canisters} LEU", online > 0 && online <= 210 && !man.ReactorTripped && !man.TurbineTripped && man.Void < 1,
        $"turbine {online / 60:0.00} min after the pumps, peak rate {peak:0.00} DPM, {(man.ReactorTripped ? man.TripCause : "running")} 2 min later, power {man.Power * 100:0} %, T-avg {man.TAvg:0} °C");
}

// 30. Alarms (design/29): a player raising and lowering the rods by hand round 4 DPM for 2 minutes. The startup rate swings
// across the HIGH SUR limit every second or so; the alarm comes in once, counts the returns, and nothing chatters. Then
// acknowledging: it burns steady while active, goes out once clear; one that clears before ACK stays up (slow flash).
{
    var sur = new AlarmPoint();
    int cameIn = 0, flips = 0;
    bool was = false;
    for (double t = 0; t < 120; t += 0.5)
    {
        double rate = 3.6 + 0.8 * Math.Sin(t * 2.3) + 0.3 * Math.Sin(t * 7.1);
        cameIn += sur.Update(rate > 4, rate > 3, 0.5) ? 1 : 0;
        flips += (rate > 4) != was ? 1 : 0;
        was = rate > 4;
    }
    sur.Acknowledge();
    bool steady = sur.Up && sur.Acked;
    for (double t = 0; t < 5; t += 0.5) { sur.Update(false, false, 0.5); }
    bool goneAfterAck = !sur.Up;
    var blip = new AlarmPoint();
    for (double t = 0; t < 2; t += 0.5) { blip.Update(true, true, 0.5); }
    for (double t = 0; t < 5; t += 0.5) { blip.Update(false, false, 0.5); }
    bool ringback = blip.Up && !blip.Active && !blip.Acked;
    blip.Acknowledge();
    var brief = new AlarmPoint();
    for (int k = 0; k < 20; k++) { brief.Update(k % 2 == 0, k % 2 == 0, 0.5); }
    Check("30 alarms don't chatter", cameIn == 1 && steady && goneAfterAck && ringback && !blip.Up && !brief.Active,
        $"raw signal crossed the limit {flips} times, the alarm came in {cameIn} time(s); ACK steady {steady}, out once clear {goneAfterAck}, " +
        $"cleared-before-ACK stays up {ringback}; a 0.5 s blip every second never comes in: {!brief.Active}");
}

// 31. Unlicensed fuel: the plugin adds reactivity while it runs and the automatic trips miss it. Left alone it melts;
// a manual scram in time still shuts the core down (the plugin then fails the canisters).
{
    var run = Plant.Steady(1.0);
    double peak = 0;
    for (int i = 0; i < 180 * 20 && run.FuelDamage < 1; i++)
    {
        if (!run.ReactorTripped) { run.Unlicensed += (60 + run.Unlicensed * 0.05) / 20; }
        run.Step();
        peak = Math.Max(peak, run.Power);
    }
    var scram = Plant.Steady(1.0);
    for (int i = 0; i < 10 * 20; i++) { scram.Unlicensed += (60 + scram.Unlicensed * 0.05) / 20; scram.Step(); }
    scram.ScramButton = true;
    for (int i = 0; i < 60 * 20; i++) { scram.Step(); }
    Check("31 unlicensed fuel runs away, a manual scram still stops it", !run.ReactorTripped && run.FuelDamage > 0.5 && scram.ReactorTripped && scram.ReactivityWith(0, 0) < 0,
        $"left alone: power peak {peak * 100:0} %, fuel damage {run.FuelDamage * 100:0} % after {run.Time:0} s; scram at 10 s: {(scram.ReactorTripped ? scram.TripCause : "running")}, shutdown margin {scram.ReactivityWith(0, 0):0} pcm, fuel damage {scram.FuelDamage * 100:0} %");
}

// Bug report 3: loading fuel into a new boat's cold, empty core (every rod in) scrammed it on "high startup rate".
{
    var p = Plant.Cold(Fuel.LEU, 0);
    p.ShutdownBank = p.ControlBank = p.RodTarget = 0;
    for (int i = 0; i < 20 * 20; i++) { p.Step(); }
    for (int k = 1; k <= 4; k++)
    {
        p.Canisters = k;
        for (int i = 0; i < 10 * 20; i++) { p.Step(); }
    }
    Check("32 fuel into a cold empty core doesn't scram it", !p.ReactorTripped, $"4 canisters in: {(p.ReactorTripped ? p.TripCause : "not tripped")}, power {p.Power:E1}");
}

// The game runs one step per plant every 50 ms; design/09 budgets 0.1 ms for it.
{
    var p = Plant.Steady(1.0);
    var watch = System.Diagnostics.Stopwatch.StartNew();
    for (int i = 0; i < 20 * 60 * 20; i++) { p.Step(); }
    double perStep = watch.Elapsed.TotalMilliseconds / (20 * 60 * 20);
    Check("speed", perStep < 0.1, $"{perStep * 1000:0.0} µs per step (budget 100 µs per plant)");
}

Console.WriteLine($"\n{results.Count(r => r.Pass)} of {results.Count} passed. Graphs and CSV: {outDir}");
File.WriteAllLines(Path.Combine(outDir, "summary.txt"), results.Select(r => $"{(r.Pass ? "PASS" : "FAIL")} {r.Name}: {r.Detail}"));
return results.All(r => r.Pass) ? 0 : 1;
