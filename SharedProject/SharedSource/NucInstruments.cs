using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace NuclearReactorsDeluxe;

// A line of text for whoever is at this screen.
static partial class Note
{
    public static void Show(Character? who, string text, bool bad = false)
    {
        ShowSide(who, text, bad);
        if (Net.IsServer) { Net.SendNote(who, text, bad); }
    }
    static partial void ShowSide(Character? who, string text, bool bad);
}

// Dosimeter badge (design/42, 43): every crew member gets one. It adds up its wearer's dose until a medic clears it (hold it 3 s,
// Medical 30). Like a real electronic dosimeter it chirps with the dose rate (every 4 s above 0.1 mSv/h, twice a second above
// 10 mSv/h, a steady alarm above 1 Sv/h), beeps three times as the dose passes 1 Sv and 2 Sv, and alarms past 8 Sv.
// Click to read it; right-click mutes the chirps for 20 s (the alarms can't be muted).
public partial class NucDosimeter : ItemComponent, INucActor
{
    public const float Deadly = 8000f;

    [Serialize(0f, IsPropertySaveable.Yes)]
    public float Reading { get; set; }

    public float Rate { get; private set; }  // mSv/h the wearer is getting now

    Character? wearer;
    float last, held, beep, window, windowStart, muted;
    bool mark;
    double lastUse;

    public NucDosimeter(Item item, ContentXElement element) : base(item, element) { IsActive = true; }

    public override void Update(float deltaTime, Camera cam)
    {
        var holder = item.GetRootInventoryOwner() as Character;
        float now = holder == null ? 0f : Radiation.Dose.GetValueOrDefault(holder);
        if (holder != wearer) { (wearer, last) = (holder, now); }
        float before = Reading;
        if (!Net.IsClient)
        {
            Reading += Math.Max(0f, now - last);
            item.Condition = item.MaxCondition * Math.Clamp(1f - Reading / Deadly, 0.01f, 1f);
        }
        last = now;

        // The rate over the last 2 s (doses reach clients about once a second).
        if ((window += deltaTime) >= 2f)
        {
            Rate = (Reading - windowStart) * 3600f / window;
            (window, windowStart) = (0f, Reading);
        }
        muted -= deltaTime;
        if (before < 1000f && Reading >= 1000f || before < 2000f && Reading >= 2000f) { mark = true; }
        if ((beep -= deltaTime) > 0f) { return; }
        if (mark) { mark = false; beep = 1.2f; Beep(2); }
        else if (Reading > Deadly || Rate > 1000f) { beep = 2f; Beep(3); }   // the alarm piece is 2 s of steady beeps
        else if (Rate > 0.1f && muted <= 0f) { beep = Rate > 10f ? 0.5f : 4f; Beep(1); }
    }

    public void SyncReading(float value)
    {
        if (value < Reading - 0.5f)
        {
            windowStart = value;
            window = 0f;
            if (value <= 0f) { Rate = 0f; }
        }
        Reading = value;
    }

    public override bool Use(float deltaTime, Character? character = null)
    {
        if (character == null) { return false; }
        held = Timing.TotalTime - lastUse > 0.3 ? 0f : held + deltaTime;
        lastUse = Timing.TotalTime;
        if (held == 0f) { Note.Show(character, $"DOSIMETER: {Reading:0} mSv, NOW {Rate:0.0} mSv/h", Reading > 1000f); }
        if (held > 3f && held - deltaTime <= 3f && character.GetSkillLevel("medical".ToIdentifier()) >= 30f)
        {
            if (Net.IsClient) { Net.Act(item, 0); }
            else { Clear(); }
            Note.Show(character, "DOSIMETER CLEARED");
        }
        return true;
    }

    public void Act(Character who, byte action, float value)
    {
        if (action == 0 && who.GetSkillLevel("medical".ToIdentifier()) >= 30f) { Clear(); }
    }

    void Clear()
    {
        Reading = 0f;
        windowStart = 0f;
        window = 0f;
        Rate = 0f;
    }

    public override bool SecondaryUse(float deltaTime, Character? character = null)
    {
        if (character == null || muted > 19f) { return false; }
        muted = 20f;
        Note.Show(character, "DOSIMETER: CHIRPS MUTED FOR 20 S");
        return true;
    }

    partial void Beep(int kind);
}

// Alpha probe (design/42): reads the plutonium dust a room remembers from MOX, plutonium and nuclear blasts, which a
// radiometer can't see. Click to read the floor you stand on.
public partial class NucAlphaProbe : ItemComponent
{
    public NucAlphaProbe(Item item, ContentXElement element) : base(item, element) { }

    public override bool Use(float deltaTime, Character? character = null)
    {
        if (character?.CurrentHull is not Hull room || !character.IsKeyHit(InputType.Use)) { return false; }
        float cps = Radiation.Alpha.GetValueOrDefault(room) * 100f;
        Note.Show(character, cps < 1f ? "ALPHA: BACKGROUND, CLEAN" : $"ALPHA: {cps:0} COUNTS/S. PLUTONIUM DUST: MASKS ON, WASH THE FLOOR", cps >= 1f);
        return true;
    }
}

// Coolant sample kit (design/42): hold it at the reactor for 5 s to draw a sample. Reads dirt, activity, infection and
// tritium. Ten samples a kit.
public partial class NucSampleKit : ItemComponent
{
    float drawing;
    double lastUse;

    public NucSampleKit(Item item, ContentXElement element) : base(item, element) { }

    public override bool Use(float deltaTime, Character? character = null)
    {
        if (character == null || item.Condition <= 0f) { return false; }
        var reactor = Item.ItemList.Select(i => i.GetComponent<NucReactor>())
            .FirstOrDefault(r => r is { FullMode: true, Plant: not null } && Vector2.Distance(r.Item.WorldPosition, character.WorldPosition) < 450f);
        if (reactor?.Plant is not ReactorSim.Plant p) { return false; }
        drawing = Timing.TotalTime - lastUse > 0.3 ? deltaTime : drawing + deltaTime;
        lastUse = Timing.TotalTime;
        if (drawing < 5f) { return true; }
        drawing = 0f;
        if (!Net.IsClient) { item.Condition -= item.MaxCondition * 0.1f; }
        Note.Show(character, $"SAMPLE: DIRT {p.Dirt * 100:0} %. ACTIVITY {(p.FailedFuel ? "HIGH, FAILED FUEL" : "NORMAL")}. " +
            $"{(p.Infected ? "BALLAST FLORA IN THE WATER" : "NO GROWTH")}. TRITIUM {(p.Tritium > 0.05 ? "PRESENT" : "NONE")}", p.Dirt > 0.5 || p.Infected || p.FailedFuel);
        return true;
    }
}

// RTG cell (design/42): a battery cell that never runs down. In a charging dock each one feeds the grid 60 kW, about 2 % of a
// small sub's reactor; four docked turn the dock into a small generator. It gives a small dose nearby (NucFuel base activity).
public partial class NucRtg : ItemComponent
{
    public const float KW = 60f;

    public NucRtg(Item item, ContentXElement element) : base(item, element) { IsActive = true; }

    public override void Update(float deltaTime, Camera cam)
    {
        if (!Net.IsClient && item.Condition < item.MaxCondition) { item.Condition = item.MaxCondition; }
    }

    static float Feed(Powered dock) =>
        dock.Item.HasTag("chargingdock".ToIdentifier()) ? KW * (dock.Item.OwnInventory?.AllItems.Count(i => i.GetComponent<NucRtg>() != null) ?? 0) : 0f;

    // The dock draws its own load less what its RTGs give; past zero it is a source on the grid.
    [HarmonyPatch(typeof(Powered), nameof(Powered.GetCurrentPowerConsumption))]
    static class DockLoad
    {
        static void Postfix(Powered __instance, Connection connection, Connection ___powerIn, ref float __result)
        {
            if (connection == ___powerIn && __instance.GetType() == typeof(Powered) && Feed(__instance) is float feed && feed > 0f) { __result -= feed; }
        }
    }

    [HarmonyPatch(typeof(Powered), nameof(Powered.MinMaxPowerOut))]
    static class DockRange
    {
        static void Postfix(Powered __instance, Connection conn, Connection ___powerIn, ref PowerRange __result)
        {
            if (conn != ___powerIn || __instance.GetType() != typeof(Powered)) { return; }
            float spare = Feed(__instance) - (__instance.IsActive ? __instance.PowerConsumption : 0f);
            if (spare > 0f) { __result = new PowerRange(spare, spare); }
        }
    }

    [HarmonyPatch(typeof(Powered), nameof(Powered.GetConnectionPowerOut))]
    static class DockOut
    {
        static void Postfix(Powered __instance, Connection conn, Connection ___powerIn, ref float __result)
        {
            if (conn != ___powerIn || __instance.GetType() != typeof(Powered)) { return; }
            float spare = Feed(__instance) - (__instance.IsActive ? __instance.PowerConsumption : 0f);
            if (spare > 0f) { __result = spare; }
        }
    }
}

// Heavy water still (design/42): with power on its wire it slowly concentrates heavy water out of seawater, one canister about
// every 20 minutes, into its own two slots.
public partial class NucStill : ItemComponent
{
    [Serialize(0f, IsPropertySaveable.Yes)]
    public float Progress { get; set; }

    [Serialize(false, IsPropertySaveable.No)]
    public bool Running { get; set; }

    public NucStill(Item item, ContentXElement element) : base(item, element) { IsActive = true; }

    public override void Update(float deltaTime, Camera cam)
    {
        bool room = item.OwnInventory?.AllItems.Count() < (item.OwnInventory?.Capacity ?? 0);
        Running = room && item.GetComponent<Powered>() is { Voltage: > 0.5f } && item.ParentInventory == null;
        if (!Running || Net.IsClient) { return; }
        Progress += deltaTime / 1200f;
        if (Progress < 1f || ItemPrefab.FindByIdentifier("nuc_heavywater".ToIdentifier()) is not ItemPrefab water) { return; }
        Progress = 0f;
        Entity.Spawner?.AddItemToSpawnQueue(water, item.OwnInventory);
    }
}
