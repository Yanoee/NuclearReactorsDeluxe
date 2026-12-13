using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace NuclearReactorsDeluxe;

public partial class NucReactor : Reactor
{
    // Where the wreck's breach is, from the item's centre in sprite pixels (y up). Art/reactor.py writes it.
    [Serialize("0,0", IsPropertySaveable.No)]
    public Vector2 BreachOffset { get; set; }

    // The turbine's blade-row frames at the bottom of reactor.png: width, height, count, then their centre from the item's
    // centre (y up). And where steam leaks, as offsets "x,y;x,y". Art/reactor.py writes both.
    [Serialize("0,0,0,0,0", IsPropertySaveable.No)]
    public string RotorFrames { get; set; } = "";

    [Serialize("", IsPropertySaveable.No)]
    public string SteamLeaks { get; set; } = "";

    // The turbine's two hand valves (main steam stop valve; crossover valve) as "x,y;x,y", and where the two steam leak faults
    // blow from (the steam chest flange; the crossover pipe) with the way the jet points, "x,y,dx,dy;...". Art/reactor.py writes both.
    [Serialize("", IsPropertySaveable.No)]
    public string Valves { get; set; } = "";

    [Serialize("", IsPropertySaveable.No)]
    public string LeakPoints { get; set; } = "";

    // "1,2;3,4" as {{1, 2}, {3, 4}}. Read once per text, since the draw and update code ask every frame.
    static readonly Dictionary<string, float[][]> numbers = [];

    public static float[][] Numbers(string list)
    {
        if (!numbers.TryGetValue(list, out float[][]? parsed))
        {
            numbers[list] = parsed = list.Split(';', StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Split(',').Select(n => float.TryParse(n, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float f) ? f : 0f).ToArray()).ToArray();
        }
        return parsed;
    }

    // One of those places in the world, and its direction (flipped with the item).
    public Vector2 Spot(string list, int index, out Vector2 direction)
    {
        float[][] spots = Numbers(list);
        float[] v = index >= 0 && index < spots.Length ? spots[index] : [0f, 0f];
        float flip = item.FlippedX ? -1f : 1f;
        direction = v.Length >= 4 ? Vector2.Normalize(new Vector2(v[2] * flip, v[3])) : Vector2.UnitY;
        return item.WorldPosition + new Vector2(v[0] * flip, v.Length > 1 ? v[1] : 0f) * item.Scale;
    }

    public Vector2 BreachPosition => item.WorldPosition + new Vector2(item.FlippedX ? -BreachOffset.X : BreachOffset.X, BreachOffset.Y) * item.Scale;

    // Off: the reactor runs the vanilla code (pirates, beacons, tutorials). On: our simulation, radiation, our console.
    [Serialize(false, IsPropertySaveable.Yes)]
    public bool FullMode { get; set; }

    // Upgrade levels, read by the upgrade sprites' conditionals.
    [Serialize(0, IsPropertySaveable.No)]
    public int CoolantPumps { get; set; }

    [Serialize(0, IsPropertySaveable.No)]
    public int LeadShielding { get; set; }

    [Serialize(0, IsPropertySaveable.No)]
    public int AccumulatorLevel { get; set; }

    [Serialize(0, IsPropertySaveable.No)]
    public int Hafnium { get; set; }

    // Fuel licence upgrade (design/45): 1 lets MOX fuels in, 2 HEU as well.
    [Serialize(0, IsPropertySaveable.No)]
    public int FuelLicence { get; set; }

    [Serialize(0, IsPropertySaveable.No)]
    public int HeavyWaterSlots { get; set; }

    [Serialize(0, IsPropertySaveable.No)]
    public int VentFilter { get; set; }

    public string Placement { get; private set; } = "as saved";

    public NucReactor(Item item, ContentXElement element) : base(item, element) { }

    public override void Update(float deltaTime, Camera cam)
    {
        CheckMode();
        ReadUpgrades();
        if (FullMode) { UpdateFull(deltaTime); }
        else
        {
            WatchOutpostFuel();
            base.Update(deltaTime, cam);
        }
        Hands(deltaTime);
    }

    partial void Hands(float deltaTime);

    // Outpost reactors stay vanilla, but pulling fuel out of a running one blows it up: people leave outposts alone.
    int outpostRods = -1;

    void WatchOutpostFuel()
    {
        if (item.Submarine?.Info?.IsOutpost != true || item.OwnInventory == null) { return; }
        int rods = item.OwnInventory.AllItems.Count();
        if (rods < outpostRods && FissionRate > 1f && item.Condition > 0f && GameMain.NetworkMember is not { IsClient: true })
        {
            new Explosion(750f, 25f, 500f, 300f, 500f, empStrength: 1.25f).Explode(item.WorldPosition, item);
            VanillaMeltDown(this);
        }
        outpostRods = rods;
    }

    // The player's own subs run in full mode. Anyone else's reactor switches over for good the moment a player
    // operates it, refuels it, repairs it or rewires it (all of those select the item). Tutorials and wrecks never switch.
    public void CheckMode()
    {
        if (FullMode || Net.IsClient || item.Prefab.Identifier == "reactor1wrecked" || item.Submarine?.Info?.IsOutpost == true ||
            GameMain.GameSession?.GameMode?.Preset == GameModePreset.Tutorial) { return; }
        FullMode = item.Submarine?.TeamID is CharacterTeamType.Team1 or CharacterTeamType.Team2
            || Character.CharacterList.Any(c => c.IsPlayer && c.SelectedItem == item);
    }

    public void ReadUpgrades()
    {
        CoolantPumps = item.GetUpgrade("nuc_coolantpumps".ToIdentifier())?.Level ?? 0;
        LeadShielding = item.GetUpgrade("nuc_leadshielding".ToIdentifier())?.Level ?? 0;
        Regulator = item.GetUpgrade("nuc_regulator".ToIdentifier())?.Level ?? 0;
        Breeder = item.GetUpgrade("nuc_breeder".ToIdentifier())?.Level ?? 0;
        GeneratorLevel = Math.Min(2, item.GetUpgrade("nuc_generator".ToIdentifier())?.Level ?? 0);
        AutoStart = item.GetUpgrade("nuc_autostart".ToIdentifier())?.Level ?? 0;
        AccumulatorLevel = Math.Min(3, item.GetUpgrade("nuc_accumulator".ToIdentifier())?.Level ?? 0);
        Hafnium = item.GetUpgrade("nuc_hafnium".ToIdentifier())?.Level ?? 0;
        HeavyWaterSlots = item.GetUpgrade("nuc_heavywater".ToIdentifier())?.Level ?? 0;
        FuelLicence = item.GetUpgrade("nuc_fuellicence".ToIdentifier())?.Level ?? 0;
        VentFilter = item.GetUpgrade("nuc_ventfilter".ToIdentifier())?.Level ?? 0;
    }

    // The sub's contamination and dirty suits, saved with the reactor so a save or the next campaign round keeps them.
    string loadedRadiation = "";

    [Serialize("", IsPropertySaveable.Yes)]
    public string RadiationSave
    {
        get => Radiation.Save(item.Submarine);
        set => loadedRadiation = value ?? "";
    }

    public override void OnMapLoaded()
    {
        base.OnMapLoaded();
        if (!Net.IsClient) { Radiation.Load(item.Submarine, loadedRadiation); }
        loadedRadiation = "";
        int width = (int)(640 * item.Scale), height = (int)(336 * item.Scale);
        if (item.Rect.Width != width || item.Rect.Height != height) { FitIntoRoom(width, height); }
    }

    // Subs store the old reactor's box. Grow it to our size, keep it on the floor,
    // and turn the turbine end towards the side with room.
    // It sits as deep as an item can (0.9): behind wall devices (0.8-0.85), in front of background walls (0.96+),
    // so junction boxes and cabinets next to it stay visible and clickable. Wrecks have background walls at 0.85, so there it
    // comes forward to 0.84.
    void FitIntoRoom(int width, int height)
    {
        item.SpriteDepth = item.Submarine?.Info?.IsWreck == true ? 0.84f : 0.9f;
        Rectangle old = item.Rect;
        float centerY = old.Y - old.Height / 2f;
        int top = (int)(centerY + 0.45f * height), bottom = (int)(centerY - 0.55f * height);
        int vanillaHalfWidth = (int)(264 * item.Scale);
        Rectangle before = Box(Math.Min(old.X, old.Center.X - vanillaHalfWidth), Math.Max(old.Right, old.Center.X + vanillaHalfWidth),
                               Math.Max(old.Y, top), Math.Min(old.Y - old.Height, bottom));

        (string side, int x)[] sides = [("center", old.Center.X - width / 2), ("right", old.X), ("left", old.Right - width)];

        bool TryPlace(string side, int x)
        {
            if (Blocked(Box(x, x + width, top, bottom), before)) { return false; }
            item.Rect = new Rectangle(x, (int)(centerY + height / 2f), width, height);
            bool turbineLeft = side == "left";
            if (side != "center" && item.FlippedX != turbineLeft) { item.FlipX(relativeToSub: false); }
            Placement = side;
            return true;
        }

        if (!sides.Any(s => TryPlace(s.side, s.x)))
        {
            item.Rect = new Rectangle(sides[0].x, (int)(centerY + height / 2f), width, height);
            Placement = "BLOCKED, center";
        }
    }

    static Rectangle Box(int left, int right, int top, int bottom) => new(left, top, right - left, top - bottom);

    static bool Hits(Rectangle a, Rectangle b) => a.X < b.Right && b.X < a.Right && a.Y - a.Height < b.Y && b.Y - b.Height < a.Y;

    // Only walls, doors and ladders the old reactor didn't already overlap count.
    bool Blocked(Rectangle box, Rectangle before)
    {
        bool NewHit(Rectangle r) => Hits(r, box) && !Hits(r, before);
        return Structure.WallList.Any(w => w.Submarine == item.Submarine && w.HasBody && !w.IsPlatform && NewHit(w.Rect))
            || Item.ItemList.Any(i => i.Submarine == item.Submarine && (i.GetComponent<Door>() != null || i.GetComponent<Ladder>() != null) && NewHit(i.Rect));
    }

    // Saves, sub files and events look the reactor up by the name "Reactor", so we keep that name.
    [HarmonyPatch(typeof(ItemComponent), nameof(ItemComponent.Load), typeof(ContentXElement), typeof(Item), typeof(bool))]
    static class KeepVanillaName
    {
        static void Postfix(ItemComponent __result)
        {
            if (__result is NucReactor reactor) { reactor.name = "Reactor"; }
        }
    }

    // Vanilla upgrades only touch components of the exact type they name, so "Reactor" upgrades would skip us.
    [HarmonyPatch(typeof(Upgrade), "FindItemComponent")]
    static class LetVanillaUpgradesIn
    {
        static void Postfix(Item item, string name, ref ISerializableEntity[]? __result)
        {
            if (__result == null && name.Equals("Reactor", StringComparison.OrdinalIgnoreCase) && item.GetComponent<NucReactor>() is NucReactor reactor)
            {
                __result = [reactor];
            }
        }
    }
}
