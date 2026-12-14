using Barotrauma.Items.Components;
using System.Diagnostics;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace NuclearReactorsDeluxe;

// Gamma from full-mode reactors and loose fuel canisters, four times a second. Dose rate falls off with the square of
// the distance and halves for every wall in the way (a steel bulkhead is about one half-value layer). Lead shielding
// upgrades halve the reactor's again. Contamination is radioactive water and dust a damaged reactor leaks into its room:
// it drifts through open doors and the air ducts, and a hazmat suit keeps it off you. Suits get dirty themselves.
// design/43-44: the dose drives radiation sickness, which never heals by itself; a person's rises at most 20 a minute, so even
// beside a pulled canister there's time: collapse at 30 (about 1:30), knocked out at 100, dead at 200 (about 10 minutes).
// The coverall stops 40 % of gamma, the liquidator suit 80 %; a medic's radioprotector halves the harm on top.
// It hurts everything alive: monsters inside the sub or just outside the hull get it three times as fast, uncapped.
static class Radiation
{
    const float PxPerMeter = 100f;
    const float RateAtOneMeter = 0.01f;    // mSv/h next to a healthy reactor at full power (10 µSv/h)
    public const float SicknessPerSievert = 12.5f;  // radiationsickness strength per Sv
    const float CapPerMinute = 20f;          // a person's sickness rises no faster than this

    public static float Boost = 1f;        // nuc_radiation <x>: pretend the shield is gone
    static readonly Identifier Heavy = "nuc_hazmat_heavy".ToIdentifier();
    static readonly Dictionary<Identifier, float> GammaStop = new() { ["pucs".ToIdentifier()] = 0.5f, [Heavy] = 0.8f, ["nuc_hazmat".ToIdentifier()] = 0.4f };
    static readonly Dictionary<Character, float> Recent = [];  // mSv in about the last minute, for the nausea wave
    static readonly Dictionary<Character, double> nauseaAt = [];
    public static readonly Dictionary<Item, float> SuitDirt = [];  // mSv/h stuck on each hazmat suit
    public static readonly Dictionary<Hull, float> HullRates = [];
    public static readonly Dictionary<Character, float> Dose = [];   // mSv received this round
    public static readonly Dictionary<Hull, float> Contamination = [];  // mSv/h in the room's air and on its floor
    public static readonly Dictionary<Hull, float> Alpha = [];  // plutonium dust from MOX and plutonium: only the alpha probe sees it
    static readonly HashSet<Character> badged = [];
    public static double LastComputeMs;
    static readonly Dictionary<Hull, float> tritium = [];  // the most tritium in any plant's coolant, by the room it stands in
    static List<(Item item, Vector2 position, float strength)> sources = [];
    static float timer, pruneTimer;

    public static void Update(float deltaTime)
    {
        if (Net.InRound) { Step(deltaTime); }
    }

    // One tick, round or not: the self-test runs it at the menu.
    public static void Step(float deltaTime)
    {
        if ((timer -= deltaTime) > 0f) { return; }
        float dt = Math.Min(0.25f - timer, 2f);  // what really passed since the last one (a stall doesn't lose time, a long one doesn't dump it all at once)
        timer = 0.25f;
        ComputeField();
        if ((pruneTimer -= dt) <= 0f) { pruneTimer = 30f; Prune(); }
        if (GameMain.NetworkMember is not { IsClient: true }) { SpreadContamination(dt); }
        if (GameMain.NetworkMember is { IsClient: true }) { return; }
        foreach (Character character in Character.CharacterList.ToList())
        {
            if (character.IsDead) { continue; }
            if (character.CurrentHull == null)
            {
                // Outside the hull: only what shines through from a source close by.
                if (sources.Any(s => Vector2.DistanceSquared(s.position, character.WorldPosition) < 1200f * 1200f)) { Expose(character, RateAt(character.WorldPosition), dt); }
                continue;
            }
            float room = Contamination.GetValueOrDefault(character.CurrentHull);
            Item? suit = Suit(character);
            float carried = PickUp(character, suit, room, dt);
            // The hazmat suit keeps the room and its own dirty outside off the skin and out of the lungs; what is already
            // on your skin stays there. Potassium iodide halves what's breathed in.
            float contamination = ((room + OnSuit(character)) * SuitFactor(character) + carried)
                * (character.CharacterHealth.GetAfflictionStrengthByIdentifier("nuc_ki".ToIdentifier()) > 0f ? 0.5f : 1f);
            float received = Expose(character, RateAt(character.WorldPosition) + contamination, dt);
            Body(character, suit, room, received, dt);
            if (suit?.Prefab.Identifier == Heavy) { character.CharacterHealth.ApplyAffliction(null, AfflictionPrefab.Prefabs["nuc_heatstress"].Instantiate(0.7f * dt)); }
            if (character.IsBot) { SuitUp(character); }
        }

        // Dirty suits, worn or hung up, leak a little into the room they are in and wear off like everything else.
        foreach (Item suit in SuitDirt.Keys.ToList())
        {
            float dirt = SuitDirt[suit] * MathF.Pow(0.5f, dt / 1800f);
            if (suit.Removed || dirt < 0.001f) { SuitDirt.Remove(suit); continue; }
            SuitDirt[suit] = dirt;
            Hull? hull = suit.GetRootInventoryOwner() is Character c ? c.CurrentHull : (suit.GetRootInventoryOwner() as Item)?.CurrentHull;
            if (hull != null && suit.Container?.HasTag("nuc_wastebag".ToIdentifier()) != true) { Contaminate(hull, dirt * 0.002f * dt); }
        }
    }

    // design/42: what gets inside. Breathing a dirty room without a suit or a mask takes in iodine (none with KI), caesium and,
    // where MOX or plutonium dust lies, plutonium; the reactor room gives tritium while the coolant holds it. Dust on the skin
    // burns the hands and feet. From 1 Sv the body tires; more than 1 Sv inside a minute brings a wave of nausea; past 30 sickness
    // a strong field (20 Sv/h) knocks you down until someone drags you out. Every crew member gets a dosimeter badge once a round.
    static void Body(Character c, Item? suit, float room, float received, float dt)
    {
        var health = c.CharacterHealth;
        void Add(string id, float amount, Limb? limb = null)
        {
            if (amount > 1e-5f) { health.ApplyAffliction(limb, AfflictionPrefab.Prefabs[id].Instantiate(amount)); }
        }
        bool masked = suit != null || c.Inventory?.AllItems.Any(i => Worn(c, i) && (i.HasTag("diving".ToIdentifier()) || i.HasTag("deepdiving".ToIdentifier()) || i.HasTag("nuc_dustmask".ToIdentifier()))) == true;
        if (!masked)
        {
            if (health.GetAfflictionStrengthByIdentifier("nuc_ki".ToIdentifier()) <= 0f) { Add("nuc_int_iodine", room / 500f * dt); }
            Add("nuc_int_caesium", room / 1500f * dt);
            Add("nuc_int_plutonium", Alpha.GetValueOrDefault(c.CurrentHull!) / 300f * dt);
            Add("nuc_int_tritium", tritium.GetValueOrDefault(c.CurrentHull!) * 0.1f * dt);
        }
        if (Carried(c) > 20f && c.AnimController.Limbs.Where(l => l.type is LimbType.LeftHand or LimbType.RightHand or LimbType.LeftFoot or LimbType.RightFoot).ToArray() is { Length: > 0 } skin)
        {
            Add("nuc_betaburn", Carried(c) / 2000f * dt, skin[Rand.Int(skin.Length)]);
        }
        Add("nuc_fatigue", Math.Clamp((Dose.GetValueOrDefault(c) - 1000f) / 50f, 0f, 100f) - health.GetAfflictionStrengthByIdentifier("nuc_fatigue".ToIdentifier()));
        Recent[c] = Recent.GetValueOrDefault(c) * MathF.Exp(-dt / 60f);
        if (Recent[c] > 1000f && Timing.TotalTime - nauseaAt.GetValueOrDefault(c, -999) > 120)
        {
            nauseaAt[c] = Timing.TotalTime;
            Add("nausea", 40f);
        }
        if (c.IsHuman && received > 20000f && health.GetAfflictionStrengthByIdentifier("radiationsickness".ToIdentifier()) >= 30f)
        {
            health.ApplyAffliction(null, AfflictionPrefab.Prefabs["stun"].Instantiate(1f));
        }
        if (c.IsHuman && c.TeamID == CharacterTeamType.Team1 && c.Inventory != null && badged.Add(c) &&
            !c.Inventory.AllItems.Any(i => i.Prefab.Identifier == "nuc_dosimeter") && ItemPrefab.FindByIdentifier("nuc_dosimeter".ToIdentifier()) is ItemPrefab badge)
        {
            Entity.Spawner?.AddItemToSpawnQueue(badge, c.Inventory);
        }
    }

    public static void Dust(Hull hull, float amount) => Alpha[hull] = Alpha.GetValueOrDefault(hull) + amount;

    // design/48 B8: a bot puts on what it carries for the room it's in: over 0.1 mSv/h a dust mask, over 2 a diving mask, over
    // 20 a hazmat suit (the heavy one first), but never a suit in a flooding room: diving gear goes there. Engineers without
    // a suit go and get one.
    static readonly Dictionary<Character, (AIObjectiveGetItem Job, double At)> fetching = [];

    // A room hotter than the bot's gear can take counts as unsafe: bots keep out of it and leave it, as they do a fire.
    // Bare or masked 50 mSv/h, light suit 500, heavy suit 5,000.
    [HarmonyLib.HarmonyPatch(typeof(HumanAIController), "CalculateHullSafety",
        [typeof(Hull), typeof(IEnumerable<Hull>), typeof(Character), typeof(bool), typeof(bool), typeof(bool), typeof(bool), typeof(bool)])]
    static class HotRoomsUnsafe
    {
        static void Postfix(Hull hull, Character character, ref float __result)
        {
            if (hull == null || character == null || __result <= 0f) { return; }
            var centre = new Vector2(hull.WorldRect.Center.X, hull.WorldRect.Y - hull.WorldRect.Height / 2f);
            float rate = sources.Where(s => s.item.GetRootInventoryOwner() != character).Sum(s => RateAt(s, centre)) + Contamination.GetValueOrDefault(hull);  // not what it carries to the cask
            float limit = Suit(character)?.Prefab.Identifier == Heavy ? 5000f : Suit(character) != null ? 500f : 50f;
            if (rate > limit) { __result = Math.Min(__result, 30f); }
        }
    }

    static void SuitUp(Character bot)
    {
        if (bot.CurrentHull == null || bot.Inventory == null) { return; }
        float rate = RateAt(bot.WorldPosition) + Contamination.GetValueOrDefault(bot.CurrentHull);
        if (rate < 0.1f) { return; }
        Item? Carried(string tag) => bot.Inventory.AllItems.FirstOrDefault(i => i.HasTag(tag.ToIdentifier()) && !Worn(bot, i) && i.Condition > 0f);
        bool wet = bot.CurrentHull.WaterPercentage > 30f;
        if (rate > 20f && !wet && Suit(bot) == null && bot.Inventory.GetItemInLimbSlot(InvSlotType.OuterClothes) == null)
        {
            if ((bot.Inventory.AllItems.FirstOrDefault(i => i.Prefab.Identifier == Heavy && !Worn(bot, i)) ?? Carried("nuc_hazmat")) is Item suit)
            {
                bot.Inventory.TryPutItem(suit, bot, [InvSlotType.OuterClothes]);
            }
            else if (bot.Info?.Job?.Prefab.Identifier.Value is "engineer" or "mechanic" && bot.AIController is HumanAIController ai)
            {
                if (!fetching.TryGetValue(bot, out var f) || f.Job.Abandon && Timing.TotalTime - f.At > 60 || f.Job.IsCompleted)
                {
                    var job = new AIObjectiveGetItem(bot, "nuc_hazmat".ToIdentifier(), ai.ObjectiveManager, equip: false) { Wear = true, AllowToFindDivingGear = false };
                    ai.ObjectiveManager.AddObjective(job);
                    fetching[bot] = (job, Timing.TotalTime);
                }
                else if (!f.Job.Abandon) { f.Job.ForceHighestPriority = true; }
            }
        }
        if (Suit(bot) != null || bot.Inventory.GetItemInLimbSlot(InvSlotType.Head) is Item worn && (worn.HasTag("diving".ToIdentifier()) || rate <= 2f && worn.HasTag("nuc_dustmask".ToIdentifier())) ||
            bot.Inventory.AllItems.Any(i => Worn(bot, i) && i.HasTag("deepdiving".ToIdentifier())))
        {
            return;
        }
        if ((rate > 2f ? Carried("lightdiving") ?? Carried("nuc_dustmask") : Carried("nuc_dustmask")) is Item mask)
        {
            bot.Inventory.TryPutItem(mask, bot, [InvSlotType.Head]);
        }
    }

    // Contamination rubs off on whoever stands in it (towards half the room's level in about a minute), stays on them,
    // leaves a little in every room they walk through and wears off on its own over half an hour. Returns what they carry.
    // A suit takes it instead of the skin; the heavy suit's rubber holds more (towards 80 % of the room).
    static float PickUp(Character character, Item? suit, float room, float dt)
    {
        if (suit != null)
        {
            float dirt = SuitDirt.GetValueOrDefault(suit), target = room * (suit.Prefab.Identifier == Heavy ? 0.8f : 0.5f);
            if (target > dirt) { SuitDirt[suit] = dirt + (target - dirt) * dt / 60f; }
            room = 0f;
        }
        var prefab = AfflictionPrefab.Prefabs["nuc_contaminated"];
        float carried = Carried(character);
        float change = room * 0.5f > carried ? (room * 0.5f - carried) * dt / 60f : 0f;
        change -= carried * (1f - MathF.Pow(0.5f, dt / 1800f));
        if (carried > 0.001f) { Contaminate(character.CurrentHull!, carried * 0.002f * dt); }
        if (change > 0f) { character.CharacterHealth.ApplyAffliction(null, prefab.Instantiate(change)); }
        else if (change < 0f) { Wash(character, -change); }
        return Carried(character);
    }

    public static float Carried(Character character) => character.CharacterHealth.GetAfflictionStrengthByIdentifier("nuc_contaminated".ToIdentifier());

    public static void Wash(Character character, float amount) =>
        character.CharacterHealth.ReduceAfflictionOnAllLimbs("nuc_contaminated".ToIdentifier(), amount);

    public static void Contaminate(Hull hull, float mSvPerHour) => Contamination[hull] = Contamination.GetValueOrDefault(hull) + mSvPerHour;

    public static Item? Suit(Character character) =>
        character.Inventory?.AllItems.FirstOrDefault(i => i.HasTag("nuc_hazmat".ToIdentifier()) && Worn(character, i));

    // On the body, not just held in a hand.
    public static bool Worn(Character c, Item i) => c.Inventory is CharacterInventory inv &&
        (inv.IsInLimbSlot(i, InvSlotType.OuterClothes) || inv.IsInLimbSlot(i, InvSlotType.Head) || inv.IsInLimbSlot(i, InvSlotType.InnerClothes));

    public static bool IsHeavy(Item suit) => suit.Prefab.Identifier == Heavy;

    public static float OnSuit(Character character) => Suit(character) is Item suit ? SuitDirt.GetValueOrDefault(suit) : 0f;

    static bool OnAir(Item suit) => suit.OwnInventory?.AllItems.Any(i => i.HasTag("nuc_oxygentank".ToIdentifier()) && i.Condition > 0f) == true;

    // What gets through. Coverall: 5 % sealed on its own air. Liquidator suit: 2 % on air. Either: 30 % off air.
    public static float SuitFactor(Character character)
    {
        if (Suit(character) is not Item suit) { return 1f; }
        if (OnAir(suit)) { return IsHeavy(suit) ? 0.02f : 0.05f; }
        return 0.3f;
    }

    // The decon shower and the sprayer clean a suit the same way they clean skin.
    public static void WashSuit(Character character, float keep)
    {
        if (Suit(character) is Item suit && SuitDirt.TryGetValue(suit, out float dirt)) { SuitDirt[suit] = dirt * keep; }
    }

    // Saved with the sub (NucReactor.RadiationSave): each dirty room and each dirty suit lying in the sub, by its place in ID
    // order, since a loaded sub's IDs are shifted but keep their order. Suits people are wearing aren't kept.
    static List<Hull> RoomsOf(Submarine sub) => Hull.HullList.Where(h => h.Submarine == sub).OrderBy(h => h.ID).ToList();

    static List<Item> SuitsIn(Submarine sub) => Item.ItemList
        .Where(i => i.Submarine == sub && i.HasTag("nuc_hazmat".ToIdentifier()) && i.GetRootInventoryOwner() is not Character).OrderBy(i => i.ID).ToList();

    public static string Save(Submarine? sub)
    {
        if (sub == null) { return ""; }
        var c = System.Globalization.CultureInfo.InvariantCulture;
        var list = RoomsOf(sub);
        var rooms = list.Select((h, n) => (n, Contamination.GetValueOrDefault(h))).Where(r => r.Item2 > 1e-4f).Select(r => $"r{r.n}={r.Item2.ToString(c)}");
        var alpha = list.Select((h, n) => (n, Alpha.GetValueOrDefault(h))).Where(r => r.Item2 > 1e-4f).Select(r => $"a{r.n}={r.Item2.ToString(c)}");
        var suits = SuitsIn(sub).Select((s, n) => (n, SuitDirt.GetValueOrDefault(s))).Where(r => r.Item2 > 1e-3f).Select(r => $"s{r.n}={r.Item2.ToString(c)}");
        return string.Join(";", rooms.Concat(alpha).Concat(suits));
    }

    public static void Load(Submarine? sub, string saved)
    {
        if (sub == null || saved == "") { return; }
        var rooms = RoomsOf(sub);
        var suits = SuitsIn(sub);
        foreach (string entry in saved.Split(';'))
        {
            string[] kv = entry.Split('=');
            if (kv.Length != 2 || kv[0].Length < 2 || !int.TryParse(kv[0][1..], out int n) ||
                !float.TryParse(kv[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float value)) { continue; }
            if (kv[0][0] == 'r' && n < rooms.Count) { Contamination[rooms[n]] = value; }
            if (kv[0][0] == 'a' && n < rooms.Count) { Alpha[rooms[n]] = value; }
            if (kv[0][0] == 's' && n < suits.Count) { SuitDirt[suits[n]] = value; }
        }
    }

    // A new round: forget the people, rooms and suits of the last one (they are new objects now).
    public static void Forget()
    {
        Prune();
        wallCache.Clear();
        Alpha.Clear();
        badged.Clear();
    }

    // Things that are gone must not stay held here: every few seconds of a round, and at the start of the next.
    static void Prune()
    {
        foreach (Character c in Dose.Keys.Where(c => c.Removed).ToList()) { Dose.Remove(c); }
        foreach (Character c in Recent.Keys.Where(c => c.Removed).ToList()) { Recent.Remove(c); nauseaAt.Remove(c); }
        foreach (Hull h in Contamination.Keys.Where(h => h.Removed).ToList()) { Contamination.Remove(h); }
        foreach (Item i in SuitDirt.Keys.Where(i => i.Removed).ToList()) { SuitDirt.Remove(i); }
        badged.RemoveWhere(c => c.Removed);
        foreach (Character c in fetching.Keys.Where(c => c.Removed).ToList()) { fetching.Remove(c); }
    }

    public static void ComputeField()
    {
        var watch = Stopwatch.StartNew();
        HullRates.Clear();
        wallCache.Clear();
        tritium.Clear();
        sources = FindSources().ToList();
        if (sources.Count > 0 || Contamination.Count > 0)
        {
            foreach (Hull hull in Hull.HullList)
            {
                Rectangle r = hull.WorldRect;
                HullRates[hull] = sources.Sum(s => RateAt(s, new Vector2(
                    MathHelper.Clamp(s.position.X, r.X, r.Right), MathHelper.Clamp(s.position.Y, r.Y - r.Height, r.Y))))
                    + Contamination.GetValueOrDefault(hull);
            }
        }
        LastComputeMs = watch.Elapsed.TotalMilliseconds;
    }

    public static float RateAt(Vector2 position) => sources.Sum(s => RateAt(s, position));

    // What a Geiger counter in that spot reads: gamma plus the room's contamination.
    public static float AmbientAt(Vector2 position, Hull? hull) => RateAt(position) + (hull == null ? 0f : Contamination.GetValueOrDefault(hull));

    static IEnumerable<(Item item, Vector2 position, float strength)> FindSources()
    {
        foreach (Item i in Item.ItemList)
        {
            NucReactor? plant = i.GetComponent<NucReactor>();
            if (plant?.Plant is { Tritium: > 0.05 } p && i.CurrentHull is Hull room) { tritium[room] = Math.Max(tritium.GetValueOrDefault(room), (float)p.Tritium); }
            if (plant is { FullMode: true } r && r.RadiationStrength > 0f)
            {
                yield return (i, i.WorldPosition, RateAtOneMeter * Boost * r.RadiationStrength * MathF.Pow(0.5f, r.LeadShielding));
            }
            else if (i.GetComponent<NucFuel>() is NucFuel fuel && fuel.RadiationStrength > 0f)
            {
                yield return (i, fuel.RadiationPosition, RateAtOneMeter * Boost * fuel.RadiationStrength);
            }
        }
    }

    // A damaged core leaks into its room; contamination flows through open gaps and shared ducts, and slowly settles.
    static void SpreadContamination(float dt)
    {
        foreach (Item i in Item.ItemList)
        {
            if (i.GetComponent<NucReactor>() is not { FullMode: true, Plant: ReactorSim.Plant p } r || i.CurrentHull is not Hull hull) { continue; }
            float leak = (p.FailedFuel ? 40f : 0f) + (p.Melted ? 1500f : 0f) + (r.Wrecked && !p.Melted ? 10f : 0f)
                + (i.Condition < i.MaxCondition * 0.25f && p.Power > 0.01 ? 5f : 0f);
            if (leak > 0f) { Contaminate(hull, leak * dt / 60f); }
            if (leak > 0f && r.Rods().Any(f => f.Prefab.Identifier.Value.Contains("mox"))) { Dust(hull, leak * 0.02f * dt / 60f); }
        }
        foreach (Hull h in Alpha.Keys.ToList())
        {
            if (h.Removed || (Alpha[h] *= MathF.Pow(0.5f, dt / 3600f)) < 1e-4f) { Alpha.Remove(h); }
        }
        if (Contamination.Count == 0) { return; }

        foreach (Gap gap in Gap.GapList)
        {
            if (gap.Open <= 0f || gap.linkedTo.Count != 2 || gap.linkedTo[0] is not Hull a || gap.linkedTo[1] is not Hull b) { continue; }
            float ca = Contamination.GetValueOrDefault(a), cb = Contamination.GetValueOrDefault(b);
            float move = (ca - cb) * Math.Min(0.5f, 0.05f * gap.Open * dt);
            if (Math.Abs(move) < 1e-6f) { continue; }
            Contamination[a] = ca - move;
            Contamination[b] = cb + move;
        }

        // The ducts: every room with a vent shares air with the others in its sub, unless the boat is at Circle William.
        // With the Air Vent Radiation Dust Filter upgrade, HEPA filters trap 65 % of dust entering cleaner rooms through the ducts.
        foreach (var group in Item.ItemList.Where(i => i.GetComponent<Vent>() != null && i.CurrentHull != null).GroupBy(i => i.Submarine))
        {
            if (Item.ItemList.Any(i => i.Submarine == group.Key && i.GetComponent<NucReactor>() is { CircleWilliam: true })) { continue; }
            bool filtered = Item.ItemList.Any(i => i.Submarine == group.Key && i.GetComponent<NucReactor>() is { VentFilter: > 0 });
            var hulls = group.Select(i => i.CurrentHull!).Distinct().ToList();
            float average = hulls.Average(h => Contamination.GetValueOrDefault(h));
            foreach (Hull h in hulls)
            {
                float c = Contamination.GetValueOrDefault(h);
                float delta = (average - c) * Math.Min(1f, 0.01f * dt);
                if (filtered && delta > 0f) { delta *= 0.35f; }
                Contamination[h] = c + delta;
            }
        }

        foreach (Hull h in Contamination.Keys.ToList())
        {
            float c = Contamination[h] * MathF.Pow(0.5f, dt / 1200f);  // settles with a 20 minute half-life
            if (c < 1e-4f || h.Removed) { Contamination.Remove(h); }
            else { Contamination[h] = c; }
        }
    }

    static float RateAt((Item item, Vector2 position, float strength) source, Vector2 to)
    {
        Vector2 from = source.position;
        float meters = Math.Max(1f, Vector2.Distance(from, to) / PxPerMeter);
        int walls = 0;
        foreach (Structure w in WallsOf(source.item.Submarine))
        {
            if (Crosses(from, to, w.WorldRect)) { walls++; }
        }
        return source.strength / (meters * meters) * MathF.Pow(0.5f, walls);
    }

    // The solid walls of each sub, listed once per field update instead of every time somebody asks (the game's list holds
    // every wall of every sub and wreck). Keyed by ID; -1 is the walls that belong to no sub.
    static readonly Dictionary<int, Structure[]> wallCache = [];

    static Structure[] WallsOf(Submarine? sub)
    {
        int key = sub?.ID ?? -1;
        if (!wallCache.TryGetValue(key, out Structure[]? walls))
        {
            wallCache[key] = walls = Structure.WallList.Where(w => w.Submarine == sub && w.HasBody && !w.IsPlatform).ToArray();
        }
        return walls;
    }

    // Does the line from a to b pass through the box? (Rect Y is the top, Y grows upwards.)
    static bool Crosses(Vector2 a, Vector2 b, Rectangle r)
    {
        float enter = 0f, exit = 1f;
        return Slab(b.X - a.X, a.X, r.X, r.Right, ref enter, ref exit) && Slab(b.Y - a.Y, a.Y, r.Y - r.Height, r.Y, ref enter, ref exit) && enter < exit;
    }

    // One axis of that test: false if the line can't be inside the box on this axis.
    static bool Slab(float delta, float start, float min, float max, ref float enter, ref float exit)
    {
        if (Math.Abs(delta) < 0.001f) { return start >= min && start <= max; }
        float t1 = (min - start) / delta, t2 = (max - start) / delta;
        enter = Math.Max(enter, Math.Min(t1, t2));
        exit = Math.Min(exit, Math.Max(t1, t2));
        return true;
    }

    // Adds the dose and the sickness it brings; returns the mSv/h that got through the suit. Vanilla takes the character's own
    // resistance off afterwards (the PUCS has one), so we hand it the amount divided by what it will keep.
    public static float Expose(Character character, float mSvPerHour, float seconds, bool uncapped = false)
    {
        if (mSvPerHour <= 0f) { return 0f; }
        float stopped = character.Inventory?.AllItems.Where(i => Worn(character, i)).Select(i => GammaStop.GetValueOrDefault(i.Prefab.Identifier)).DefaultIfEmpty(0f).Max() ?? 0f;
        float received = mSvPerHour * (1f - stopped), mSv = received * seconds / 3600f;
        Dose[character] = Dose.GetValueOrDefault(character) + mSv;
        Recent[character] = Recent.GetValueOrDefault(character) + mSv;
        float gain = mSv / 1000f * SicknessPerSievert * (character.CharacterHealth.GetAfflictionStrengthByIdentifier("nuc_radioprotect".ToIdentifier()) > 0f ? 0.5f : 1f);
        gain = character.IsHuman ? (uncapped ? gain : Math.Min(gain, CapPerMinute / 60f * seconds)) : gain * 3f;
        var sickness = AfflictionPrefab.Prefabs["radiationsickness"];
        float resistance = character.CharacterHealth.GetResistance(sickness, LimbType.None);
        character.CharacterHealth.ApplyAffliction(null, sickness.Instantiate(gain / Math.Max(0.05f, 1f - resistance)));
        return received;
    }

    public static void Command(string[] args)
    {
        if (args.Length > 0 && float.TryParse(args[0], System.Globalization.CultureInfo.InvariantCulture, out float boost)) { Boost = boost; }

        ComputeField();
        Plugin.DebugConsole.NewMessage($"[NUC] radiation x{Boost}, field took {LastComputeMs:0.000} ms for {HullRates.Count} rooms", Color.LightGreen);
        foreach (var (hull, rate) in HullRates.OrderByDescending(h => h.Value).Take(12))
        {
            Plugin.DebugConsole.NewMessage($"  {hull.DisplayName,-20} {rate * 1000f,10:0.00} µSv/h", Color.White);
        }
        if (Character.Controlled is Character me)
        {
            Plugin.DebugConsole.NewMessage($"  you: {RateAt(me.WorldPosition) * 1000f:0.00} µSv/h, radiation sickness {me.CharacterHealth.GetAfflictionStrengthByType("radiationsickness".ToIdentifier()):0.0}, " +
                $"resistance {me.CharacterHealth.GetResistance(AfflictionPrefab.Prefabs["radiationsickness"], LimbType.None):P0}", Color.White);
        }
    }
}
