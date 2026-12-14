using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using ReactorSim;

namespace NuclearReactorsDeluxe;

// What a player can do at the console, and the plant state the server sends back (design/15).
public partial class NucReactor : INucActor, INucFx
{
    public enum Do : byte
    {
        Scram, Reset, StartTurbine, TripTurbine, Auto, CentralRod, Overdrive, PumpA, PumpB, Rods, Flow, Turbine,
        Generator, Flood, Release, Abort, AutoRelease, CircleWilliam, BattleShort, Test, Identify, Setpoint, AccumHold, Valve, PatchLeak, Stop,
        Maint, Exchange, FitPart, ShipPower, DumpMode, GeneralAlarm, Silence, ManualOverride
    }

    public enum Show : byte { Discharge, CircleWilliam, Flooded, GenStart, GenStop, GenCrank, Silenced }

    // The bridge's GENERAL ALARM switch, ALARM SILENCE, and MANUAL OVERRIDE, on the nav terminal: the captain's alone.
    public bool GeneralAlarm;

    [Serialize(false, IsPropertySaveable.Yes)]
    public bool ManualOverride { get; set; }

    public static bool IsCaptain(Character? who) => who?.Info?.Job?.Prefab.Identifier == "captain";

    public float SyncTimer;  // server: seconds to the next plant message; 0 = send now
    public int LogTotal;
    float keepControls;  // a client keeps its own lever positions for a moment after moving them
    public string LastAnswer = "";  // what the last TEST or ID said (a client runs Act itself first)

    // TEST and ID also work by radio from a linked PDA; bridge controls work from the nav terminal.
    public static bool Remote(byte action) => action is (byte)Do.Test or (byte)Do.Identify;
    public static bool FromBridge(byte action) => (Do)action is Do.Scram or Do.Release or Do.Abort or Do.CircleWilliam or Do.GeneralAlarm or Do.Silence or Do.ManualOverride;

    // An ID code travels as two characters packed in the value.
    public static float Pack(string code) => code.Length < 2 ? 0 : code[0] * 256 + code[1];

    // STOP REACTOR drives the rods and the turbine itself: those levers wait until it's done or cancelled.
    public bool LeverLocked(Plant p, int i) => Stopping && i != 1 || i == 0 && (!p.HasPower || p.Automation || p.ReactorTripped || p.ShutdownBank < 1);

    // Engineers and Mechanics run the reactor whatever their electrical skill; anyone else needs the skill the item asks for,
    // unless the Captain flips the Bridge Manual Override switch.
    // Without it the console is look-only, but anyone may SCRAM, fight a fire, run the generator or work the pipes.
    public bool Qualified(Character? who) => ManualOverride || who == null || HasRequiredSkills(who);

    public static bool AnyoneMay(Do what) =>
        what is Do.Scram or Do.Release or Do.Abort or Do.CircleWilliam or Do.Generator or Do.Valve or Do.PatchLeak or Do.Test or Do.Identify or Do.FitPart
            or Do.GeneralAlarm or Do.Silence or Do.ManualOverride;

    [HarmonyPatch]
    static class EngineersNeedNoSkill
    {
        static System.Reflection.MethodBase TargetMethod() =>
            AccessTools.Method(typeof(ItemComponent), nameof(ItemComponent.HasRequiredSkills), [typeof(Character), typeof(Skill).MakeByRefType()]);

        static void Postfix(ItemComponent __instance, Character character, ref Skill? insufficientSkill, ref bool __result)
        {
            if (__result || __instance is not NucReactor || character?.Info?.Job?.Prefab.Identifier.Value is not ("engineer" or "mechanic")) { return; }
            __result = true;
            insufficientSkill = null;
        }
    }

    public void Act(Character who, byte action, float value)
    {
        if (Plant is not Plant p) { return; }
        if (!AnyoneMay((Do)action) && !Qualified(who) || !float.IsFinite(value)) { return; }  // a client's number is never trusted
        bool on = value > 0.5f;
        if ((Do)action is Do.GeneralAlarm or Do.Silence or Do.ManualOverride)
        {
            if (!IsCaptain(who) || Net.IsClient) { return; }
            if ((Do)action == Do.Silence)
            {
                Net.Fx(item, (byte)Show.Silenced);
                Log($"ALARMS SILENCED FROM THE BRIDGE BY {who.Name.ToUpperInvariant()}");
            }
            else if ((Do)action == Do.ManualOverride)
            {
                if (ManualOverride != on)
                {
                    ManualOverride = on;
                    SyncTimer = 0f;
                    Log($"REACTOR CREW OVERRIDE {(on ? "ON" : "OFF")} FROM THE BRIDGE BY {who.Name.ToUpperInvariant()}");
                }
            }
            else if (GeneralAlarm != on)
            {
                GeneralAlarm = on;
                SyncTimer = 0f;
                Log($"GENERAL ALARM {(on ? "ON" : "OFF")} FROM THE BRIDGE BY {who.Name.ToUpperInvariant()}");
            }
            return;
        }
        LastUser = who;
        SyncTimer = 0f;
        keepControls = 1f;
        if ((Do)action is Do.Auto or Do.StartTurbine or Do.CentralRod) { Stopping = false; }
        switch ((Do)action)
        {
            case Do.Stop:
                Stopping = on && !p.ReactorTripped;
                if (Stopping) { AutoTemp = false; }
                if (!Net.IsClient) { Log($"{(Stopping ? "STOP REACTOR" : "STOP CANCELLED")} BY {who.Name.ToUpperInvariant()}"); }
                break;
            case Do.Scram when !p.ReactorTripped: PowerOn = false; break;
            case Do.Reset when p.HasPower: PowerOn = true; p.ResetTrip(); ClearBotReset(); break;
            case Do.StartTurbine when p.CanStartTurbine: p.StartTurbine(); break;
            case Do.TripTurbine when !p.TurbineTripped:
                p.TurbineTripped = true;
                p.TurbineTripCause = "tripped by hand";
                break;
            case Do.Auto when (HasRegulator && p.HasPower) || !on:
                AutoTemp = on;
                if (!on) { p.RodTarget = p.ControlBank; }
                break;
            case Do.CentralRod when !p.Automation && !p.ReactorTripped && (!on || p.HasPower): p.ShutdownBankOut = on; break;
            case Do.Overdrive when (!p.OverdriveCooling && p.HasPower) || !on: p.Overdrive = on ? 1.2 : 1; break;
            case Do.PumpA or Do.PumpB when !p.Automation: p.Pumps[action - (byte)Do.PumpA] = (PumpSpeed)Math.Clamp((int)value, 0, 2); break;
            case Do.Rods when !LeverLocked(p, 0): p.RodTarget = Math.Clamp(value, 0, 1); break;
            case Do.Flow: p.FlowValve = Math.Clamp(value, 0.05, 1); break;
            case Do.Turbine when !LeverLocked(p, 2): p.TurbineLimit = Math.Clamp(value, 0, 1); break;
            case Do.AutoRelease: SuppressionArmed = on; break;
            case Do.BattleShort: p.TripsBypassed = on; break;
            case Do.ShipPower:
                ShipPower = on;
                if (!Net.IsClient) { Log($"SHIP POWER BREAKER {(on ? "SHUT" : "OPEN")} BY {who.Name.ToUpperInvariant()}"); }
                break;
            case Do.Test: LastAnswer = TestSystem((char)(int)value); break;
            case Do.Identify: LastAnswer = Identify($"{(char)((int)value / 256)}{(char)((int)value % 256)}"); break;
            case Do.Setpoint: p.TAvgSetpoint = Math.Clamp(value, 290, 310); break;
            case Do.AccumHold: p.AccumulatorHold = on; break;
            case Do.DumpMode:
                p.DumpMode = Math.Clamp((int)value, 0, 2);
                if (!Net.IsClient) { Log($"STEAM DUMP V.3 {(p.DumpMode switch { 1 => "OPEN", 2 => "SHUT", _ => "AUTO" })} BY {who.Name.ToUpperInvariant()}"); }
                break;
            case Do.Maint when on && p.MaintLeft <= 0 && p.MaintCooldown <= 0:
                p.MaintLeft = 30;
                if (!Net.IsClient) { Log($"MAINT ON BY {who.Name.ToUpperInvariant()}: 30 S"); }
                break;
            case Do.Exchange when ExchangeBlocked(p) == null:
                p.ExchangeLeft = 30;
                if (!Net.IsClient) { Log($"COOLANT EXCHANGE BY {who.Name.ToUpperInvariant()}: DUMPING OVER THE SIDE"); }
                break;
            case Do.Maint when !on && p.MaintLeft > 0:
                p.MaintLeft = 0;
                p.MaintCooldown = 120;
                if (!Net.IsClient) { Log($"MAINT OFF BY {who.Name.ToUpperInvariant()}"); }
                break;
            case Do.Valve:  // value: valve * 2 + 1 to shut it, + 0 to open it
                bool shut = ((int)value & 1) == 1;
                if ((int)value / 2 == 0) { p.InletShut = shut; } else { p.CrossoverShut = shut; }
                if (!Net.IsClient) { Log($"{ValveNames[Math.Clamp((int)value / 2, 0, 1)]} {(shut ? "SHUT" : "OPENED")} BY {who.Name.ToUpperInvariant()}"); }
                break;
            case Do.CircleWilliam:
                if (on && !CircleWilliam) { Net.Fx(item, (byte)Show.CircleWilliam); }
                CircleWilliam = on;
                break;
        }
        // These depend on luck or start things for the whole boat: only the server decides.
        if (Net.IsClient) { return; }
        switch ((Do)action)
        {
            case Do.Generator:
                bool wasRunning = GeneratorRunning;
                bool ok = CrankGenerator();
                Net.Fx(item, (byte)(wasRunning ? Show.GenStop : ok ? Show.GenStart : Show.GenCrank));
                break;
            case Do.Flood when !p.Flooded:
                FloodCore();
                Net.Fx(item, (byte)Show.Flooded);
                break;
            case Do.Release: StartSuppression(); break;
            case Do.Abort: AbortSuppression(); break;
            case Do.FitPart when value >= 0 && value < FaultInfo.Length * 2:
                FitPart(who, FaultInfo[(int)value / 2].Code, ((int)value & 1) == 1);
                break;
            case Do.PatchLeak when (int)value is 1 or 2 && who.HeldItems.Any(i => i.Prefab.Identifier == "wrench" || i.HasTag("wrench".ToIdentifier())):
                Tell(who, PatchLeak(who, (int)value));
                break;
        }
    }

    public void Fx(byte kind) => PlayFx((Show)kind);

    partial void PlayFx(Show kind);

    public PlantMsg ToMsg() => new(item.ID, PlantState, FullMode, Wrecked, LimpMode, GeneratorRunning, CircleWilliam, SuppressionArmed,
        SuppressionCountdown, Faults, AutoTemp, PowerOn, Stopping, LogTotal, EventLog.TakeLast(12).ToArray(), ShipPower, GeneralAlarm, TestLocksString, ManualOverride);

    public void Read(PlantMsg m)
    {
        var mine = Plant;
        PlantState = m.State;
        GeneralAlarm = m.GeneralAlarm;
        ManualOverride = m.ManualOverride;
        ReadTestLocks(m.TestLocks);
        if (keepControls > 0f && mine != null && Plant is Plant p)
        {
            p.RodTarget = mine.RodTarget;
            p.FlowValve = mine.FlowValve;
            p.TurbineLimit = mine.TurbineLimit;
        }
        FullMode = m.FullMode;
        Wrecked = m.Wrecked;
        LimpMode = m.LimpMode;
        GeneratorRunning = m.Generator;
        CircleWilliam = m.CircleWilliam;
        ShipPower = m.ShipPower;
        SuppressionArmed = m.Armed;
        SuppressionCountdown = m.Countdown;
        Faults = m.Faults;
        AutoTemp = m.AutoTemp;
        PowerOn = m.PowerOn;
        Stopping = m.Stopping;
        // The tail replaces the lines it overlaps (the server may have raised a count on one), then the new ones follow.
        int overlap = Math.Clamp(m.LogTail.Length - (m.LogTotal - LogTotal), 0, Math.Min(EventLog.Count, m.LogTail.Length));
        if (m.LogTotal != LogTotal || !EventLog.Skip(EventLog.Count - overlap).SequenceEqual(m.LogTail.Take(overlap)))
        {
            EventLog.RemoveRange(EventLog.Count - overlap, overlap);
            EventLog.AddRange(m.LogTail);
            if (EventLog.Count > 100) { EventLog.RemoveRange(0, EventLog.Count - 100); }
            LogVersion++;
        }
        LogTotal = m.LogTotal;
    }

    // The plant's log. Only the server (or singleplayer) writes it; clients get the lines with the plant.
    public void Log(string text)
    {
        if (Net.IsClient) { return; }
        EventLog.Add($"{Clock}  {text}");
        LogTotal++;
        if (EventLog.Count > 100) { EventLog.RemoveAt(0); }
        Changed();
    }

    void Changed()
    {
        LogVersion++;
        SyncTimer = 0f;
    }

    void TickNet(float deltaTime) => keepControls -= deltaTime;
}
