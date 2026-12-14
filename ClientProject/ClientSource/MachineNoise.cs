using Barotrauma;
using Barotrauma.Sounds;
using Microsoft.Xna.Framework;
using ReactorSim;

namespace NuclearReactorsDeluxe;

// The plant's running noise (design/15, 25): six machine loops at every full-mode reactor near you, each turned up, down and
// re-pitched by what its plant is doing, and now and then a clank, a pipe knock or a breaker. The turbine is a recorded
// machine hall pitched with the shaft's speed, so it spins up and coasts down with the plant; starting it thumps and winds
// up, a trip winds down. The electrical hum only comes in while it's making power. Also the heavy hazmat suit's breathing
// and steps, steam bursts and the ship's bell. Sounds from Art/sounds.py and Art/sfx.py (recorded).
static class MachineNoise
{
    class Running
    {
        public readonly Dictionary<string, SoundChannel> Loops = [];
        public float Hear = 1f, Heard = 1f, HearIn, NextHiss = 15f, NextRelease = 150f, ReleaseIn = -1f, RodsMoving;
        public bool Muffled;
        public bool TurbineTripped, Venting, Tripped, CtrOut;
        public double Rods, LastRodInAt = -999;
    }

    static readonly Dictionary<NucReactor, Running> running = [];
    static readonly Dictionary<Character, float> strides = [];
    static SoundChannel? breath;
    static float scan;

    public static void Update(float deltaTime)
    {
        if (GameMain.SoundManager == null || GameMain.SoundManager.Disabled || GameMain.GameScreen == null) { return; }
        bool inGame = Screen.Selected == GameMain.GameScreen && GameMain.GameSession != null;
        Vector2 listener = GameMain.GameScreen.Cam.WorldViewCenter;
        foreach (var (reactor, r) in running.ToList())
        {
            if (inGame && !reactor.Item.Removed && reactor is { FullMode: true, Plant: not null } && Vector2.Distance(listener, reactor.Item.WorldPosition) < 3000f) { continue; }
            foreach (SoundChannel channel in r.Loops.Values) { channel.FadeOutAndDispose(); }
            running.Remove(reactor);
        }
        Suits(inGame);
        NucReactor.UpdateHum();
        if (!inGame) { return; }
        if ((scan -= deltaTime) <= 0f)
        {
            scan = 1f;
            foreach (Item item in Item.ItemList)
            {
                if (item.GetComponent<NucReactor>() is { FullMode: true, Plant: Plant p } reactor && !running.ContainsKey(reactor) &&
                    Vector2.Distance(listener, item.WorldPosition) < 2500f)
                {
                    // Starts from how the plant is now, so walking up to it doesn't sound a breaker or a steam burst.
                    running[reactor] = new Running
                    {
                        TurbineTripped = p.TurbineTripped, Venting = Venting(p), Tripped = p.ReactorTripped,
                        CtrOut = p.ShutdownBank >= 1, Rods = p.ControlBank,
                    };
                }
            }
        }
        foreach (var (reactor, r) in running) { Drive(reactor, reactor.Plant!, r, deltaTime); }
    }

    static bool Venting(Plant p) => p.ReliefValveOpen || p.SteamDump > 0.3;

    // The liquidator suit (design/22): you hear yourself breathe in the mask, faster as you overheat, and anyone wearing one
    // clumps along with the lead plates rattling.
    static void Suits(bool inGame)
    {
        Character? me = Character.Controlled;
        if (inGame && me is { IsDead: false } && Radiation.Suit(me) is Item worn && Radiation.IsHeavy(worn))
        {
            if (breath == null || !breath.IsPlaying)
            {
                breath = ShipAlarms.Play("suit_breath", 0.3f);
                if (breath != null) { breath.Looping = true; }
            }
            if (breath != null) { breath.FrequencyMultiplier = 1f + me.CharacterHealth.GetAfflictionStrengthByIdentifier("nuc_heatstress".ToIdentifier()) / 250f; }
        }
        else if (breath != null)
        {
            breath.FadeOutAndDispose();
            breath = null;
        }
        if (!inGame) { strides.Clear(); return; }
        foreach (Character c in strides.Keys.Where(c => c.Removed).ToList()) { strides.Remove(c); }
        Vector2 ear = GameMain.GameScreen.Cam.WorldViewCenter;
        foreach (Character c in Character.CharacterList)
        {
            // Only those near enough to hear: the suit check looks through their pockets.
            if (c.IsDead || Vector2.DistanceSquared(c.WorldPosition, ear) > 1200f * 1200f || Radiation.Suit(c) is not Item suit || !Radiation.IsHeavy(suit)) { strides.Remove(c); continue; }
            float side = MathF.Sign(MathF.Sin(c.AnimController.WalkPos));
            if (strides.TryGetValue(c, out float last) && last != side && c.AnimController.OnGround && Math.Abs(c.AnimController.Collider.LinearVelocity.X) > 0.3f)
            {
                ShipAlarms.Play("suit_step", 0.45f, c.WorldPosition, 900f);
            }
            strides[c] = side;
        }
    }

    static void Drive(NucReactor reactor, Plant p, Running r, float deltaTime)
    {
        // Through a shut door the plant is a faint rumble. The loops duck hard while the 1MC is on, from the bell to the
        // end of the alarm, and a little while the emergency generator runs: it's the loudest thing in the room.
        if ((r.HearIn -= deltaTime) <= 0f)  // the way through the boat is worked out five times a second, not every frame
        {
            r.HearIn = 0.2f;
            (r.Heard, r.Muffled) = ShipSpeakers.Hearing(reactor.Item.WorldPosition, 1500f);
        }
        r.Hear = ShipAlarms.Speaking ? r.Heard * 0.35f : r.Heard;
        float plant = reactor.GeneratorRunning ? 0.8f : 1f;
        float omega = (float)Math.Clamp(p.Omega, 0, 1.3);
        float pumps = (float)Math.Clamp(p.PumpFlow.Sum(), 0, 1.2);
        float electric = (float)Math.Clamp(p.ElectricOutput / Plant.RatedElectric, 0, 1.2);
        Set(reactor, r, "mach_hum", 0.30f * electric * plant, Math.Max(0.5f, omega), 900f, deltaTime);
        Set(reactor, r, "mach_turbine", 0.78f * MathF.Pow(omega, 0.7f) * plant, 0.25f + 0.75f * omega, 1500f, deltaTime);
        Set(reactor, r, "mach_whine", 0.50f * Math.Clamp((omega - 0.3f) / 0.7f, 0f, 1f) * plant, 0.6f + 0.6f * omega, 1200f, deltaTime);
        Set(reactor, r, "mach_pump", 0.32f * Math.Min(1f, pumps) * plant, 0.6f + 0.4f * pumps, 1000f, deltaTime);
        Set(reactor, r, "mach_flow", 0.22f * (float)Math.Clamp(p.Flow, 0, 1.2) * plant, 1f, 800f, deltaTime);
        Set(reactor, r, "mach_steam", p.ReliefValveOpen ? 0.70f : 0.52f * (float)Math.Clamp(p.SteamDump, 0, 1), 1f, 2000f, deltaTime);
        Set(reactor, r, "mach_diesel", reactor.GeneratorRunning ? 0.72f : 0f, 1f, 2500f, deltaTime);
        Set(reactor, r, "mach_room", reactor.PowerSource != "NONE" ? 0.26f : 0f, 1f, 1500f, deltaTime);  // the room's own fans and pumps: gone on a dark boat

        Vector2 at = reactor.Item.WorldPosition;
        Vector2 Near() => at + new Vector2(Rand.Range(-220f, 220f), Rand.Range(-70f, 70f));

        // The turbine: the stop valve hisses open, a heavy thud as it takes the steam, then it winds up to a loud spin, and
        // near full speed the generator breaker closes. A trip slams the valves and it coasts down, and the turning gear clacks back in at the bottom.
        if (p.TurbineTripped != r.TurbineTripped)
        {
            r.TurbineTripped = p.TurbineTripped;
            if (!p.TurbineTripped)
            {
                ShipAlarms.Play("steam_burst", 0.75f, at, 1800f);
                ShipAlarms.Play("mach_start", 1f, at, 2500f);
            }
            else if (omega > 0.5f) { ShipAlarms.Play("mach_rundown", 0.6f, at, 1500f); }
        }

        // Rods: the drive mechanism ratchets while the bank moves; the central rod swells out with a rumble and goes back in
        // with a hit; on a scram the central rod's fall is the one sound (the clip). A couple of seconds later the steam lines blow down.
        if (Math.Abs(p.ControlBank - r.Rods) > 0.0002 && !p.ReactorTripped) { r.RodsMoving = 0.3f; }
        r.Rods = p.ControlBank;
        r.RodsMoving -= deltaTime;
        Set(reactor, r, "rod_drive", r.RodsMoving > 0f ? 0.35f : 0f, 1f, 900f, deltaTime * 4f);
        bool trippedNow = Rising(ref r.Tripped, p.ReactorTripped);
        if (trippedNow)
        {
            r.Rods = p.ControlBank;
            if (p.SteamPressure > 2) { r.ReleaseIn = 2f; }
        }
        bool wasOut = r.CtrOut;
        if (Rising(ref r.CtrOut, p.ShutdownBank >= 1) && p.Canisters > 0) { ShipAlarms.Play("reactor_start", 1f, at, 2400f); }  // a start-up begins
        if (((wasOut && !r.CtrOut) || (trippedNow && !wasOut && (p.ShutdownBank > 0.05 || p.ControlBank > 0.05))) && Timing.TotalTime - r.LastRodInAt > 1.5)
        {
            r.LastRodInAt = Timing.TotalTime;
            ShipAlarms.Play("ctr_rod_in", 1f, at, 2500f);
        }

        // Steam: a burst as the relief valve or the dump opens, little hisses off the pipework now and then, and a rarer
        // blow-off from a relief valve, more often when the steam runs high.
        bool venting = Venting(p);
        if (venting && !r.Venting) { ShipAlarms.Play("steam_burst", 0.65f, at, 1500f); }
        r.Venting = venting;
        if (r.ReleaseIn > 0f && (r.ReleaseIn -= deltaTime) <= 0f) { ShipAlarms.Play("steam_release", 0.75f, Near(), 1800f); }
        if (p.SteamPressure > 2)
        {
            if ((r.NextHiss -= deltaTime) <= 0f) { r.NextHiss = Rand.Range(12f, 40f); ShipAlarms.Play("steam_hiss", Rand.Range(0.25f, 0.45f), Near(), 1000f); }
            if ((r.NextRelease -= deltaTime * (p.SteamPressure > 7.5 ? 2.5f : 1f)) <= 0f)
            {
                r.NextRelease = Rand.Range(120f, 300f);
                ShipAlarms.Play("steam_release", 0.7f, Near(), 1800f);
            }
        }
    }

    static bool Rising(ref bool state, bool now)
    {
        bool rose = now && !state;
        state = now;
        return rose;
    }

    static void Set(NucReactor reactor, Running r, string name, float gain, float pitch, float range, float deltaTime)
    {
        r.Loops.TryGetValue(name, out SoundChannel? channel);
        if (gain < 0.01f)
        {
            if (channel != null && channel.Gain < 0.02f) { channel.FadeOutAndDispose(); r.Loops.Remove(name); }
            else if (channel != null) { channel.Gain -= channel.Gain * Math.Min(1f, deltaTime * 2f); }
            return;
        }
        if (channel == null || !channel.IsPlaying)
        {
            channel = ShipAlarms.Play(name, 0.01f, reactor.Item.WorldPosition, range, track: false);
            if (channel == null) { return; }
            channel.Looping = true;
            r.Loops[name] = channel;
        }
        channel.Position = new Vector3(reactor.Item.WorldPosition, 0f);
        channel.Muffled = r.Muffled;
        channel.Gain += (gain * r.Hear - channel.Gain) * Math.Min(1f, deltaTime * 2f);
        channel.FrequencyMultiplier = Math.Clamp(channel.FrequencyMultiplier + (pitch - channel.FrequencyMultiplier) * Math.Min(1f, deltaTime * 2f), 0.3f, 2f);
    }

    public static void DisposeAll()
    {
        foreach (Running r in running.Values)
        {
            foreach (SoundChannel channel in r.Loops.Values) { channel.FadeOutAndDispose(); }
        }
        running.Clear();
        strides.Clear();
        breath?.FadeOutAndDispose();
        breath = null;
    }
}
