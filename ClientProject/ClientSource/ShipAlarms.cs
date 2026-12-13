using System.IO;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Sounds;
using Microsoft.Xna.Framework;
using ReactorSim;

namespace NuclearReactorsDeluxe;

// The 1MC: the boat's general announcing circuit (design/55). An urgent call is two rings, the voice, the mic click, then
// the general alarm; a routine one three rings, the voice and the click. "Get out now" calls open with the continuous ring, a
// reactor room fire ends on the fire bell. Fire and flooding are watched in every room of the sub you are in, the reactor
// through its plant. Calls come out of the ship's speakers (ShipSpeakers). The console beeps like bridge electronics (design/56).
static class ShipAlarms
{
    static readonly string SoundDir = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(ShipAlarms).Assembly.Location)!, "..", "..", "Content", "Sounds"));
    static readonly Dictionary<string, Sound?> sounds = new();
    static Queue<(string call, string step)> steps = new();  // each step knows its call, so a call can be taken back
    static string speaking = "";
    static double nextStep, voiceEnds;
    static ShipSpeakers.Announcement? voice, alarm, generalAlarm, leak;
    class ReactorWatch
    {
        public bool Primed, Tripped, TurbineRan, BatteryLow, FailedFuel, CoreDamage, Critical, LastBattery, Suppression, Wrecked, FuelLow, Licence, PreTrip, RedQuiet;
        public double LowSince;
        public float RedIn, ChimeIn, PreTripIn, AdviceIn, UnackedFor;
        public SoundChannel? Siren;
    }

    static readonly Dictionary<NucReactor, ReactorWatch> watches = [];
    static SoundChannel? roar, harsh;
    static float noFireTime, fuelCheck, roarWanted, ringIn = 20f;
    static List<Item> helms = [];  // the nav terminals: the bridge hears the unanswered-alarm buzz there
    static Submarine? sub;
    static List<Hull> hulls = [];
    static List<NucReactor> reactors = [];
    static readonly HashSet<Hull> flooded = [];
    static readonly Dictionary<Hull, float> burning = [];  // rooms on fire: seconds since the flames were last seen
    static bool gq, general, leakQuiet, harshQuiet, hotFuel, criticality;

    public static void Update(float deltaTime)
    {
        if (GameMain.SoundManager == null || GameMain.SoundManager.Disabled || Screen.Selected != GameMain.GameScreen)
        {
            if (sub != null || roar != null || harsh != null) { Reset(null); }
            return;
        }
        Preload();
        UpdateRoar(deltaTime);
        ShipSpeakers.Update(deltaTime);
        Submarine? current = Character.Controlled?.Submarine ?? Submarine.MainSub;
        if (current != null && (current.Info.IsOutpost || current.Info.Type != SubmarineType.Player)) { current = null; }
        if (current != sub) { Reset(current); }
        if (sub == null) { return; }

        WatchFire(deltaTime);
        WatchFlooding();
        WatchLooseFuel(deltaTime);
        foreach (NucReactor gone in watches.Keys.Where(r => r.Item.Removed).ToList())
        {
            watches[gone].Siren?.FadeOutAndDispose();
            watches.Remove(gone);
        }
        foreach (NucReactor reactor in reactors)
        {
            if (reactor.FullMode && reactor.Plant != null && !reactor.Item.Removed) { WatchReactor(reactor, reactor.Plant, deltaTime); }
        }
        // The reactor room's speaker rings once now and then while the plant has power.
        if ((ringIn -= deltaTime) <= 0f)
        {
            ringIn = Rand.Range(45f, 65f);
            foreach (NucReactor reactor in reactors.Where(r => !r.Item.Removed && r.FullMode && r.PowerSource != "NONE" && r.Item.CurrentHull != null))
            {
                Play("pa_start_1ring", 0.45f, new Vector2(reactor.Item.WorldPosition.X, reactor.Item.CurrentHull.WorldRect.Y - 28), 1500f);
            }
        }
        // The bridge's GENERAL ALARM switch: the call, then the general alarm round and round until it's switched off.
        bool on = reactors.Any(r => r.GeneralAlarm && !r.Item.Removed);
        if (on && !general) { Call("general_alarm"); }
        if (!on && general)
        {
            TakeBack("general_alarm");
            generalAlarm?.Stop();
            generalAlarm = null;
            Call("secure_general_alarm");
        }
        general = on;
        if (on && generalAlarm is not { IsPlaying: true } && speaking != "general_alarm" && !steps.Any(s => s.call == "general_alarm"))
        {
            generalAlarm = ShipSpeakers.Announce(Pick("pa_general_alarm"), 0.6f, looping: true);
        }

        // The mic clicks off on the last word's echo, like a handset going down; anything else waits for the voice and a breath.
        bool micNext = steps.Count > 0 && steps.Peek().step == "pa_mic";
        if (voice is { IsPlaying: false } || voice != null && micNext && Timing.TotalTime >= voiceEnds - 0.9) // the click lands as the words end, over the 0.8 s hull echo (Art/sounds.py TAIL)
        {
            voice = null;
            speaking = "";
            nextStep = Timing.TotalTime + (micNext ? 0 : 0.25);
        }
        if (voice == null && steps.Count > 0 && Timing.TotalTime >= nextStep)
        {
            (speaking, string step) = steps.Dequeue();
            if (step is "pa_general_alarm" or "fire_bell")
            {
                alarm?.Stop();
                alarm = ShipSpeakers.Announce(Pick(step), 0.6f);
            }
            else
            {
                voice = ShipSpeakers.Announce(Pick(step), step.StartsWith("1mc_") ? 0.6f : 0.5f);
                voiceEnds = Timing.TotalTime + (voice?.Sound.DurationSeconds ?? 0);
            }
        }
        // The alarms duck under any voice that follows them.
        bool talking = voice is { IsPlaying: true };
        if (alarm != null) { alarm.Volume = talking ? 0.3f : 1f; if (!alarm.IsPlaying) { alarm = null; } }
        if (generalAlarm != null) { generalAlarm.Volume = talking ? 0.3f : 1f; }
        if (leak != null) { leak.Volume = talking ? 0.3f : 1f; }
    }

    // Geiger counters: one tick per counted particle, at random, faster with the dose. The rate climbs about tenfold
    // per thousandfold dose, so background (~1.5/s), a hot room (~10/s) and a dangerous field (~35/s) sound apart.
    // Past ~35 a second the ticks run together and a dense recording of them fades in: a very hot field roars.
    public static void Geiger(float uSvPerHour, float gain, float deltaTime, Vector2? at = null)
    {
        float perSecond = 1.5f * MathF.Pow(Math.Max(uSvPerHour, 0.05f), 0.45f);
        for (float n = Math.Min(perSecond, 45f) * deltaTime; n > 0f; n -= 1f)
        {
            if (Rand.Range(0f, 1f) < n) { Play("geiger_click", gain, at); }
        }
        if (at == null) { roarWanted = Math.Max(roarWanted, gain * Math.Clamp((perSecond - 35f) / 60f, 0f, 1f)); }
    }

    static void UpdateRoar(float deltaTime)
    {
        if (roarWanted > 0.01f && roar is not { IsPlaying: true })
        {
            roar = Play("geiger_roar", 0f);
            if (roar != null) { roar.Looping = true; }
        }
        if (roar != null)
        {
            roar.Gain += (roarWanted - roar.Gain) * Math.Min(1f, deltaTime * 4f);
            if (roarWanted <= 0.01f && roar.Gain < 0.02f) { roar.FadeOutAndDispose(); roar = null; }
        }
        roarWanted = 0f;
    }

    static void Reset(Submarine? current)
    {
        sub = current;
        hulls = sub == null ? [] : Hull.HullList.Where(h => h.Submarine == sub).ToList();
        reactors = sub == null ? [] : Item.ItemList.Where(i => i.Submarine == sub).Select(i => i.GetComponent<NucReactor>()).Where(r => r != null).ToList();
        helms = sub == null ? [] : Item.ItemList.Where(i => i.Submarine == sub && i.GetComponent<Steering>() != null).ToList();
        general = reactors.Any(r => r.GeneralAlarm);  // already on when you come aboard: no call, just the alarm
        burning.Clear();
        flooded.Clear();
        steps.Clear();
        foreach (ReactorWatch w in watches.Values) { w.Siren?.Dispose(); }
        watches.Clear();
        gq = leakQuiet = harshQuiet = hotFuel = criticality = masksOn = steamWarn = false;
        speaking = "";
        noFireTime = fuelCheck = roarWanted = 0f;
        nextStep = voiceEnds = 0;
        roar?.Dispose();
        harsh?.Dispose();
        roar = harsh = null;
        ShipSpeakers.Clear();
        alarm = voice = generalAlarm = leak = null;
    }

    static void WatchFire(float deltaTime)
    {
        bool anyFire = false;
        // A room only counts as a new fire after half a minute without flames: a metal fire flaring back up every few
        // seconds is still the same fire.
        foreach (Hull hull in hulls)
        {
            if (hull.FireSources.Count == 0)
            {
                if (burning.TryGetValue(hull, out float quiet) && (burning[hull] = quiet + deltaTime) > 30f) { burning.Remove(hull); }
                continue;
            }
            anyFire = true;
            bool known = burning.ContainsKey(hull);
            burning[hull] = 0f;
            if (known) { continue; }
            Call("fire" + Place(hull));
        }
        noFireTime = anyFire ? 0 : noFireTime + deltaTime;
        if (gq && noFireTime > 20 && !watches.Values.Any(w => w.CoreDamage))
        {
            gq = false;
            Call("secure_gq");
        }
    }

    static void WatchFlooding()
    {
        foreach (Hull hull in hulls)
        {
            if (hull.IsWetRoom) { continue; }
            if (hull.WaterPercentage < 5) { flooded.Remove(hull); }
            else if (hull.WaterPercentage > 30 && flooded.Add(hull)) { Call("flooding" + Place(hull)); }
        }
    }

    static void WatchReactor(NucReactor reactor, Plant p, float deltaTime)
    {
        if (!watches.TryGetValue(reactor, out ReactorWatch? w)) { watches[reactor] = w = new ReactorWatch(); }
        // The first look only notes how things stand, so loading a sub doesn't set off every call.
        if (!w.Primed)
        {
            w.Primed = true;
            (w.Tripped, w.TurbineRan, w.FailedFuel, w.CoreDamage, w.FuelLow) = (p.ReactorTripped, !p.TurbineTripped && p.Omega > 0.9, p.FailedFuel, p.FuelDamage > 0, p.Burnup > 0.8);
            (w.LastBattery, w.Wrecked, w.Suppression) = (reactor.PowerSource is "REACTOR BATTERY" or "NONE", reactor.Wrecked, reactor.SuppressionCountdown >= 0f);
            w.Licence = reactor.UnlicensedFuel && !p.ReactorTripped && p.Power > 0.001;
            w.Critical = p.Reactivity >= 0 && p.Power > 1e-3;
            w.BatteryLow = p.Battery < 0.25;
            w.PreTrip = p.PreTrip != "";
            Array.Clear(reactor.NewAlarms);
            return;
        }
        if (Rising(ref w.PreTrip, p.PreTrip != "" && !p.ReactorTripped)) { Call("pretrip"); }
        bool lit = reactor.PowerSource != "NONE";  // the console's electronics
        Vector2 at = reactor.Item.WorldPosition;
        if (Rising(ref w.Tripped, p.ReactorTripped))
        {
            Call("scram");
        }
        // "Loss of main turbine" only when a turbine that was running trips by itself: not a cold start, a stop or a hand trip.
        if (!p.TurbineTripped && p.Omega > 0.9) { w.TurbineRan = true; }
        else if (p.TurbineTripped && w.TurbineRan)
        {
            w.TurbineRan = false;
            if (!p.ReactorTripped && p.TurbineTripCause is not ("normal stop" or "tripped by hand")) { Call("turbine_trip"); }
        }
        if (Rising(ref w.BatteryLow, p.Battery < 0.25 && (p.TurbineTripped || p.Omega < 0.9))) { Call("battery_low"); }
        if (Rising(ref w.FailedFuel, p.FailedFuel)) { Call("radiation"); }
        if (Rising(ref w.Licence, reactor.UnlicensedFuel && !p.ReactorTripped && p.Power > 0.001)) { Call("fuel_licence"); }
        if (Rising(ref w.CoreDamage, p.FuelDamage > 0)) { Call("core_damage"); }
        if (Rising(ref w.FuelLow, p.Burnup > 0.8 && reactor.Rods().Count > 0)) { Call("fuel_low"); }
        // "Reactor on line" once per start-up, AUTO and bots too: rods wiggling round critical don't repeat it. It re-arms after a scram, or once
        // the core has been shut down (below 0.01 %) for 30 s.
        if (p.Power > 1e-4) { w.LowSince = Timing.TotalTime; }
        if (p.ReactorTripped || Timing.TotalTime - w.LowSince > 30) { w.Critical = false; }
        if (!w.Critical && p.Reactivity >= 0 && p.Power > 1e-3 && !p.ReactorTripped)
        {
            w.Critical = true;
            Call("critical");
        }
        if (Rising(ref w.LastBattery, reactor.PowerSource is "REACTOR BATTERY" or "NONE")) { Call("pumps_battery"); }
        if (Rising(ref w.Wrecked, reactor.Wrecked) && p.Melted) { Call("gq"); }
        bool counting = reactor.SuppressionCountdown >= 0f;
        if (!counting && w.Suppression) { TakeBack("suppression"); }  // aborted (or gone): the call stops too
        if (Rising(ref w.Suppression, counting))
        {
            Call("suppression");
            w.Siren = Play("suppression_siren", 0.5f, reactor.Item.WorldPosition);
            if (w.Siren != null) { w.Siren.Looping = true; }
        }
        if (!counting && w.Siren != null)
        {
            w.Siren.FadeOutAndDispose();
            w.Siren = null;
        }

        // The console beeps like bridge electronics. A new amber tile double-beeps once, a white one chirps. A red tile beeps
        // two-tone until it's acknowledged; left half a minute, the louder chime joins in, on the bridge too. A pre-trip
        // beeps faster and faster, and an urgent advice nobody has looked at beeps softly.
        if (lit && reactor.NewAlarms[1] > 0) { Play("bridge_amber", 0.5f, at); }
        if (lit && reactor.NewAlarms[2] > 0) { Play("bridge_white", 0.4f, at); }
        if (reactor.NewAlarms[0] > 0) { w.RedQuiet = false; }  // a new red tile speaks up even after a silence
        Array.Clear(reactor.NewAlarms);
        bool unacked = false;
        for (int i = 0; i < Alarms.Tiles.Length; i++)
        {
            var (name, level, _, _) = Alarms.Tiles[i];
            if (level == Alarms.Level.Red && name != "SCRAM" && reactor.Board[i].Up && !reactor.Board[i].Acked) { unacked = true; }
        }
        w.UnackedFor = unacked ? w.UnackedFor + deltaTime : 0f;
        if (!unacked) { w.RedQuiet = false; }
        if (!unacked) { w.RedIn = 0f; }
        else if (lit && !w.RedQuiet && (w.RedIn -= deltaTime) <= 0f) { w.RedIn = 2f; Play("bridge_red", 0.5f, at); }
        if (lit && !w.RedQuiet && w.UnackedFor > 30f && (w.ChimeIn -= deltaTime) <= 0f)
        {
            w.ChimeIn = 10f;
            Play("bridge_unack", 0.7f, at);
            foreach (Item helm in helms.Where(h => !h.Removed)) { Play("bridge_unack", 0.6f, helm.WorldPosition); }
        }
        if (p.PreTrip == "" || p.ReactorTripped) { w.PreTripIn = 0f; }
        else if (lit && (w.PreTripIn -= deltaTime) <= 0f) { w.PreTripIn = 3.6f; Play("bridge_pretrip", 0.6f, at); }
        if (!lit || !reactor.AdviceCalling(p)) { w.AdviceIn = 0f; }
        else if ((w.AdviceIn -= deltaTime) <= 0f) { w.AdviceIn = 2f; Play("bridge_white", 0.25f, at); }
    }

    // A canister out of the core while still hot: the most dangerous thing on the boat.
    static bool masksOn, steamWarn;

    static void WatchLooseFuel(float deltaTime)
    {
        if ((fuelCheck -= deltaTime) > 0f) { return; }
        fuelCheck = 1f;
        bool hot = Item.ItemList.Any(i => i.Submarine == sub && i.GetComponent<NucFuel>() is { Shielded: false, Heat: > 0.5f });
        if (Rising(ref hotFuel, hot)) { Call("hot_fuel"); }
        bool flash = Item.ItemList.Any(i => i.Submarine == sub && i.HasTag("nuc_cask".ToIdentifier()) && NucFuel.Fissile(i) > NucFuel.CaskLimit);
        if (Rising(ref criticality, flash)) { Call("criticality"); }
        // Under those two calls, a harsh fast alarm at the console until it's over.
        Vector2? console = reactors.FirstOrDefault(r => !r.Item.Removed)?.Item.WorldPosition;
        if (!hot && !flash) { harshQuiet = false; }
        if ((hot || flash) && !harshQuiet && harsh is not { IsPlaying: true } && console != null)
        {
            harsh = Play("bridge_harsh", 0.6f, console);
            if (harsh != null) { harsh.Looping = true; }
        }
        if (!hot && !flash && harsh != null) { harsh.FadeOutAndDispose(); harsh = null; }
        if (Rising(ref steamWarn, NucFuel.WetIn(sub))) { Call("steam"); }
        // Fallout outside the reactor room: everyone puts a mask on.
        Hull? reactorRoom = Item.ItemList.FirstOrDefault(i => i.Submarine == sub && i.GetComponent<NucReactor>() != null)?.CurrentHull;
        bool spread = Radiation.Contamination.Any(h => h.Key.Submarine == sub && h.Key != reactorRoom && h.Value > 0.005f);
        if (Rising(ref masksOn, spread)) { Call("masks"); }
        // The radiation leak alarm goes round the whole boat while any room is over the limit.
        bool leaking = Radiation.Contamination.Any(h => h.Key.Submarine == sub && h.Value > (h.Key == reactorRoom ? 0.05f : 0.005f));
        if (!leaking) { leakQuiet = false; }
        if (leaking && !leakQuiet && leak is not { IsPlaying: true }) { leak = ShipSpeakers.Announce(Pick("radiation_leak"), 0.45f, looping: true); }
        if (!leaking && leak != null) { leak.Stop(); leak = null; }
    }

    public static void Announce(string name) => Call(name);

    public static bool Speaking => voice is { IsPlaying: true } || steps.Count > 0;

    static void TakeBack(string call)
    {
        steps = new(steps.Where(s => s.call != call));
        if (speaking != call) { return; }
        voice?.Stop();
        alarm?.Stop();
    }

    // The bridge's ALARM SILENCE: what's sounding now goes quiet; anything new still sounds. The general alarm switch and
    // the suppression countdown keep going.
    public static void Silence()
    {
        alarm?.Stop();
        leak?.Stop();
        harsh?.FadeOutAndDispose();
        harsh = null;
        leakQuiet = harshQuiet = true;
        foreach (ReactorWatch w in watches.Values) { w.RedQuiet = true; }
    }

    public static void DisposeAll()
    {
        Reset(null);
        foreach (Sound? s in sounds.Values) { s?.Dispose(); }
        sounds.Clear();
        preloaded = false;
    }

    // True once when the condition turns on; turns off again with the condition.
    static bool Rising(ref bool state, bool now)
    {
        bool rose = now && !state;
        state = now;
        return rose;
    }

    public static string Place(Hull hull)
    {
        string room = hull.RoomName.ToLowerInvariant();
        string? place =
            room.Contains("reactor") ? "reactor" :
            room.Contains("airlock") || room.Contains("dockingport") ? "airlock" :
            room.Contains("ballast") ? "ballast" :
            room.Contains("engine") || room.Contains("electrical") ? "engine" :
            room.Contains("command") ? "command" :
            room.Contains("cargo") ? "cargo" :
            room.Contains("quarters") || room.Contains("berthing") ? "quarters" :
            room.Contains("medbay") ? "medbay" :
            room.Contains("armory") || room.Contains("gunnery") ? "weapons" : null;
        return place == null ? "" : "_" + place;
    }

    static void Call(string name)
    {
        if (steps.Any(s => s.call == name)) { return; }
        bool routine = name is "battery_low" or "fuel_low" or "pumps_battery" or "critical" or "turbine_trip" or "secure_gq" or "secure_general_alarm";
        steps.Enqueue((name, name is "hot_fuel" or "criticality" ? "pa_start_continious" : routine ? "pa_start_3ring" : "pa_start_2ring"));
        steps.Enqueue((name, "1mc_" + name));
        steps.Enqueue((name, "pa_mic"));
        if (routine || name == "general_alarm") { return; }  // the switch's own alarm follows its call
        steps.Enqueue((name, name == "fire_reactor" ? "fire_bell" : "pa_general_alarm"));
        if (name is "core_damage" or "hot_fuel" or "criticality" or "gq" || name.StartsWith("fire")) { gq = true; }
    }

    // A name plays one of its variants at random (ui_button_1.ogg, ui_button_2.ogg...: CC0 and public-domain recordings, Art/sfx.py),
    // slightly re-pitched so repeated clicks don't sound copied. The valve comes from the game's own files.
    static readonly Dictionary<string, List<string>> variants = new()
    {
        ["ui_valve"] = ["Content/Items/Pump/ValveOpen1.ogg", "Content/Items/Pump/ValveOpen2.ogg"],
    };
    static bool preloaded;

    // Everything loads on the first game frame, so nothing is asked to play while it is still loading.
    static void Preload()
    {
        if (preloaded) { return; }
        preloaded = true;
        foreach (string file in Directory.GetFiles(SoundDir, "*.ogg"))
        {
            string name = System.Text.RegularExpressions.Regex.Replace(Path.GetFileNameWithoutExtension(file), @"_\d+$", "");
            if (!variants.TryGetValue(name, out var list)) { variants[name] = list = []; }
            list.Add(file);
        }
        foreach (string file in variants.Values.SelectMany(v => v)) { Load(file); }
    }

    static Sound? Load(string path)
    {
        if (sounds.TryGetValue(path, out Sound? sound)) { return sound; }
        try { sound = File.Exists(path) ? GameMain.SoundManager.LoadSound(path) : null; }
        catch (Exception e) { Plugin.DebugConsole.NewMessage($"[NUC] can't load {path}: {e.Message}", Color.Orange); }
        return sounds[path] = sound;
    }

    static Sound? Pick(string name)
    {
        Preload();
        if (!variants.TryGetValue(name, out var files)) { return null; }
        return Load(files[Rand.Int(files.Count)]) is Sound { Loading: false } sound ? sound : null;
    }

    // A sound at a place goes through the boat like everything else: muffled and quieter behind shut doors and under water,
    // checked again while it plays. The machine loops set their own volume (track: false).
    public static SoundChannel? Play(string name, float gain, Vector2? position = null, float range = 1500f, bool track = true)
    {
        Preload();
        if (!variants.TryGetValue(name, out var files)) { return null; }
        string path = files[Rand.Int(files.Count)];
        float pitch = files.Count > 1 || name.StartsWith("ui_") ? Rand.Range(0.94f, 1.06f) : 1f;
        if (Load(path) is not Sound sound || sound.Loading) { return null; }
        if (position is not Vector2 at)
        {
            SoundChannel? flat = sound.Play(gain, SoundManager.SoundCategoryDefault);
            if (flat != null) { flat.FrequencyMultiplier = pitch; }
            return flat;
        }
        var (g, muffled) = ShipSpeakers.Hearing(at, range);
        SoundChannel? channel = sound.Play(gain * g, range, pitch, at, muffle: muffled);
        if (channel != null && track) { ShipSpeakers.Track(channel, at, gain, range); }
        return channel;
    }
}
