using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using ReactorSim;

namespace NuclearReactorsDeluxe;

// Coolant water (design/42). Crud builds while the core runs and takes output with it: about a quarter after an hour at full
// power. Ballast flora growing on the boat can get into the loop and foul it four times as fast. The exchange (in MAINT, the
// core empty, the central rod in, the decay heat gone) dumps the old water over the side and fills fresh, cold and
// unpressurised: dirt, boron, activity and tritium go with it, and divers near the boat get what went out. Infected water
// needs reactor cleaner poured in first.
public partial class NucReactor
{
    float infectRoll, dumpTick;

    void UpdateWater(Plant p, float deltaTime)
    {
        if (p.ExchangeLeft > 0) { Exchange(p, deltaTime); return; }
        if (Net.IsClient) { return; }
        if (p.Power > 0.05) { p.Dirt = Math.Min(1, p.Dirt + p.Power * deltaTime / 3600 * 0.27 * (p.Infected ? 4 : 1)); }
        if (p.Infected || (infectRoll += deltaTime) < 60f) { return; }
        infectRoll = 0f;
        if (Hull.HullList.Any(h => h.Submarine == item.Submarine && h.BallastFlora != null) && Rand.Range(0f, 1f) < 0.05f)
        {
            p.Infected = true;
            Log("COOLANT INFECTED: BALLAST FLORA IN THE LOOP");
        }
    }

    public string? ExchangeBlocked(Plant p) =>
        p.ExchangeLeft > 0 ? "EXCHANGE ALREADY RUNNING" :
        p.MaintLeft <= 0 ? "SET MAINT FIRST" :
        Rods().Count > 0 ? "TAKE THE FUEL OUT FIRST" :
        p.ShutdownBank > 0.01 ? "CENTRAL ROD IN FIRST" :
        p.DecayHeat.Sum() > 0.002 ? "STILL HOT: WAIT FOR THE DECAY HEAT TO DIE DOWN" :
        p.Infected && !p.Cleaned ? "INFECTED: POUR IN REACTOR CLEANER FIRST" : null;

    // mSv/h in the water going over the side.
    public static double DumpRate(Plant p) => 300 + (p.FailedFuel ? 3000 : 0) + 800 * p.Dirt + 500 * p.Tritium + (p.Infected ? 300 : 0);

    void Exchange(Plant p, float deltaTime)
    {
        p.ExchangeLeft = Math.Max(0, p.ExchangeLeft - deltaTime);
        if (Net.IsClient) { return; }
        if ((dumpTick -= deltaTime) <= 0f)
        {
            dumpTick = 1f;
            foreach (Character c in Character.CharacterList.Where(c => !c.IsDead && c.CurrentHull == null && Vector2.Distance(c.WorldPosition, item.WorldPosition) < 1500f))
            {
                Radiation.Expose(c, (float)DumpRate(p), 1f);
            }
        }
        if (p.ExchangeLeft > 0) { return; }
        p.Dirt = p.Tritium = p.Boron = 0;
        p.Infected = p.Cleaned = p.FailedFuel = p.SafetyInjection = p.SafetyInjectionArmed = false;
        p.FuelTemp = p.CoreTemp = p.LoopTemp = p.PreviousTAvg = 40;
        p.PressurizerTemp = 100;
        p.PrimaryPressure = p.SteamPressure = 0.1;
        p.CoreWater = 1;
        p.Void = 0;
        Log("COOLANT EXCHANGE DONE: FRESH WATER, COLD AND UNPRESSURISED");
        Changed();
    }

    public void PourCleaner(Character who)
    {
        if (Plant is not Plant p) { return; }
        p.Cleaned = true;
        p.Dirt = Math.Max(0, p.Dirt - 0.1);
        Log($"REACTOR CLEANER POURED IN BY {who.Name.ToUpperInvariant()}");
    }
}

// Reactor cleaner and the cleanup cartridge (design/42): held by the reactor and used, the cleaner pours in over three seconds
// (caustic soda for a loop with ballast flora in it); the cartridge goes in the same way and the old one comes out.
public partial class NucCleaner : ItemComponent
{
    [Serialize(false, IsPropertySaveable.No)]
    public bool Cartridge { get; set; }

    public NucCleaner(Item item, ContentXElement element) : base(item, element) { }

    public override bool Use(float deltaTime, Character? character = null)
    {
        if (character == null || item.Condition <= 0f) { return false; }
        var reactor = Item.ItemList.Select(i => i.GetComponent<NucReactor>())
            .FirstOrDefault(r => r is { FullMode: true, Plant: not null } && Vector2.Distance(r.Item.WorldPosition, character.WorldPosition) < 450f);
        if (reactor == null) { return false; }
        if (Net.IsClient) { return true; }
        item.Condition -= item.MaxCondition * deltaTime / 3f;
        if (item.Condition > 0f) { return true; }
        if (Cartridge) { reactor.FitCartridge(character); } else { reactor.PourCleaner(character); }
        Entity.Spawner?.AddItemToRemoveQueue(item);
        return true;
    }
}
