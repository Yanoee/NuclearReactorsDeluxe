using Barotrauma;
using Microsoft.Xna.Framework;
#if SERVER
using Barotrauma.Networking;
#endif

namespace NuclearReactorsDeluxe;

// "nuctest": a test bench for every item in the mod (design/46). Spawns crates of gear in the room you stand in and sets up
// the situations worth practising: hot fuel on the floor, a flooded room, fires, dirt, dose, a sick buddy, reactor faults.
// Runs on the server (a hosted game sends the command there) or in singleplayer.
public static class TestBench
{
    static readonly List<Item> spawned = [];
    static readonly List<Character> buddies = [];

    // Crate contents, then what stands on the floor beside the crate.
    static readonly (string Name, string[] Crate, string[] Floor)[] Stations =
    [
        ("fuel", ["nuc_fuel_leu", "nuc_fuel_leu", "nuc_fuel_haleu", "nuc_fuel_heu", "nuc_fuel_mox", "nuc_fuel_thmox", "nuc_fuel_fumox", "nuc_wgu",
            "nuc_fuel_spent", "nuc_blanket_du", "nuc_blanket_bred", "nuc_plutonium", "nuc_tongs", "nuc_tongs",
            "nuc_moxblueprint", "nuc_thmoxblueprint", "nuc_fumoxblueprint"], ["nuc_cask", "nuc_coolchamber", "nuc_fuelbox"]),
        ("rad", ["nuc_geiger", "nuc_geiger", "nuc_radmonitor", "nuc_pda", "nuc_pdachip", "nuc_dosimeter", "nuc_dosimeter", "nuc_alphaprobe",
            "nuc_samplekit", "batterycell", "batterycell", "batterycell", "batterycell"], []),
        ("med", ["nuc_ki", "nuc_ki", "nuc_ki", "nuc_pblue", "nuc_pblue", "nuc_zndtpa", "nuc_zndtpa", "nuc_radioprotector", "nuc_radioprotector",
            "antirad", "antirad", "stabilozine", "healthscanner"], []),
        ("suits", ["nuc_oxygentank", "nuc_oxygentank", "nuc_oxygentank", "nuc_dustmask", "nuc_dustmask",
            "divingmask", "nuc_hazmatheavyblueprint"], ["nuc_hazmat", "nuc_hazmat_heavy", "nuc_suitlocker", "nuc_hazmatshelf"]),
        ("decon", ["nuc_wipes", "nuc_wipes", "nuc_wipes", "nuc_spraybottle", "nuc_spraybottle", "nuc_soapwater", "nuc_soapwater", "nuc_soapwater",
            "nuc_soapwater", "nuc_sprayer", "nuc_wastebag", "nuc_wastebag"], ["nuc_sprayerpack", "nuc_decon"]),
        ("fire", ["nuc_classd", "nuc_classd", "nuc_agent_co2", "nuc_agent_fm200", "nuc_agent_novec", "nuc_agent_halon", "extinguisher"], []),
        ("reactor", ["nuc_part_bearing", "nuc_part_impeller", "nuc_part_sealant", "nuc_part_descaler", "nuc_part_servo", "nuc_part_sensorhead",
            "screwdriver", "wrench", "nuc_cleaner", "nuc_cartridge", "nuc_cartridge_spent", "nuc_handbook"], []),
        ("power", ["nuc_diesel", "nuc_diesel", "nuc_diesel", "nuc_rtg", "nuc_heavywater", "nuc_heavywater"], ["nuc_d2ostill"]),
    ];

    // Each fitting mini-game and the fault that calls for it.
    static readonly Dictionary<string, string> Repairs = new()
    {
        ["bearing"] = "P1", ["impeller"] = "P2", ["sealant"] = "T4", ["descaler"] = "G1", ["servo"] = "T1", ["sensorhead"] = "S3",
    };

    // What goes inside a container once it's spawned.
    static readonly Dictionary<string, string[]> Fill = new()
    {
        ["nuc_geiger"] = ["batterycell"],
        ["nuc_pda"] = ["batterycell", "nuc_pdachip"],
        ["nuc_hazmat"] = ["nuc_oxygentank"],
        ["nuc_hazmat_heavy"] = ["nuc_oxygentank"],
        ["nuc_sprayerpack"] = ["nuc_soapwater", "nuc_soapwater", "oxygentank"],
        ["nuc_decon"] = ["nuc_soapwater"],
    };

    const string Help =
        "nuctest [station]: crates of every item here (stations: fuel rad med suits decon fire reactor power other)\n" +
        "nuctest hot [leu|haleu|heu|mox|thmox|fumox|spent]: a hot used canister at your cursor\n" +
        "nuctest warm [kind] / used [kind]: warm, or cool but used (tongs only)\n" +
        "nuctest flood [percent] / drain: water in this room\n" +
        "nuctest fire / fire metal: a fire at your cursor\n" +
        "nuctest dirty [mSv/h] / dirty alpha: contaminate this room\n" +
        "nuctest dose [mSv] / intake: dose you, or dust inside you and on you\n" +
        "nuctest buddy: a sick, dirty crewmate to treat and wash\n" +
        "nuctest cask: an overfull cask (criticality flash, stand back)\n" +
        "nuctest licence 0|1|2: the reactor's fuel licence\n" +
        "nuctest fault <code> [id]: break a system (id: skip the SKALA ID step)\n" +
        "nuctest repair <bearing|impeller|sealant|descaler|servo|sensorhead|all>: fault identified, part in your hands, use it at the reactor\n" +
        "nuctest leak 7|8: a steam leak, identified: shut its valve, wrench the flange\n" +
        "nuctest worn [percent]: reactor condition, for screwdriver repair / faults clear\n" +
        "nuctest clear: removes what it spawned, the fire, water and dirt here, and your dose";

    public static void Register()
    {
#if SERVER
        Plugin.DebugConsole.RegisterCommand("nuctest", Help, Barotrauma.Plugins.CommandFlags.None,
            args => Plugin.DebugConsole.NewMessage("nuctest needs a player: type it in your game's console"),
            (client, cursor, args) => Run(client.Character, cursor, args, text => GameMain.Server?.SendConsoleMessage(text, client, Color.LightGreen)));
#else
        Plugin.DebugConsole.RegisterCommand("nuctest", Help, Barotrauma.Plugins.CommandFlags.None,
            args => Run(Character.Controlled, Character.Controlled?.CursorWorldPosition ?? Vector2.Zero, args, text => Plugin.DebugConsole.NewMessage(text, Color.LightGreen)));
#endif
    }

    public static void Deregister() => Plugin.DebugConsole.DeregisterCommand("nuctest");

    static void Run(Character? me, Vector2 cursor, string[] args, Action<string> say)
    {
        if (Net.IsClient) { return; }
        if (me is not { IsDead: false } || me.CurrentHull is not Hull hull) { say("nuctest: stand inside a room with a living character first"); return; }
        string what = args.Length > 0 ? args[0].ToLowerInvariant() : "";
        string arg = args.Length > 1 ? args[1].ToLowerInvariant() : "";
        float Number(float fallback) => float.TryParse(arg, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float n) ? n : fallback;
        Vector2 spot = Hull.FindHull(cursor, hull) == hull ? cursor : me.WorldPosition + new Vector2(80f * (int)me.AnimController.Direction, 0f);
        NucReactor? reactor = Item.ItemList.Select(i => i.GetComponent<NucReactor>()).FirstOrDefault(r => r != null && r.Item.Submarine == me.Submarine);

        switch (what)
        {
            case "help" or "?":
                say(Help);
                break;
            case "hot" or "warm" or "used":
                string kind = arg == "" ? (what == "used" ? "leu" : "spent") : arg;
                string id = kind == "spent" ? "nuc_fuel_spent" : kind == "wgu" ? "nuc_wgu" : "nuc_fuel_" + kind;
                if (ItemPrefab.FindByIdentifier(id.ToIdentifier()) is not ItemPrefab fuel) { say($"nuctest: no fuel called {kind}"); return; }
                float heat = what == "hot" ? 1f : what == "warm" ? 0.35f : 0.05f;
                Spawn(fuel, spot, kind == "spent" ? null : fuel.Health * 0.4f, item =>
                {
                    if (item.GetComponent<NucFuel>() is NucFuel f) { f.Heat = heat; f.Activity = what == "used" ? 0.05f : 0.3f; }
                });
                say($"{what} {kind} canister at your cursor" + (what == "hot" ? ". It starts burning on the floor after a few seconds" : ""));
                break;
            case "flood":
                hull.WaterVolume = hull.Volume * Math.Clamp(Number(100f), 0f, 100f) / 100f;
                say($"room flooded to {Number(100f):0} %");
                break;
            case "drain":
                hull.WaterVolume = 0f;
                say("room drained");
                break;
            case "fire":
                if (arg == "metal") { MetalFire.Start(hull, spot, 1f); } else { new FireSource(spot, hull); }
                say(arg == "metal" ? "metal fire lit: only Class D puts it out" : "fire lit");
                break;
            case "dirty":
                if (arg == "alpha") { Radiation.Dust(hull, 10f); say("plutonium dust on the floor: only the alpha probe sees it"); break; }
                Radiation.Contaminate(hull, Number(100f));
                say($"room contaminated by {Number(100f):0} mSv/h");
                break;
            case "dose":
                Dose(me, Number(300f));
                say($"you took {Number(300f):0} mSv");
                break;
            case "intake":
                Intake(me);
                say("iodine, caesium, plutonium and tritium inside you; dirt on you and your suit");
                break;
            case "buddy":
                Entity.Spawner.AddCharacterToSpawnQueue(CharacterPrefab.HumanSpeciesName, me.WorldPosition + new Vector2(60f, 0f), buddy =>
                {
                    buddies.Add(buddy);
                    buddy.TeamID = me.TeamID;
                    Dose(buddy, 1500f);
                    Intake(buddy);
                });
                say("a sick, dirty crewmate next to you");
                break;
            case "cask":
                Spawn(ItemPrefab.Prefabs["nuc_cask"], spot, null, cask =>
                {
                    for (int i = 0; i < 2; i++) { Entity.Spawner.AddItemToSpawnQueue(ItemPrefab.Prefabs["nuc_fuel_heu"], cask.OwnInventory); }
                });
                say("cask with two HEU at your cursor: it flashes. Stand back");
                break;
            case "licence" or "license":
                if (reactor == null) { say("nuctest: no reactor on this sub"); return; }
                reactor.FuelLicence = (int)Math.Clamp(Number(0f), 0f, 2f);
                say($"fuel licence {reactor.FuelLicence} (server only: your console's advice may still show the old level)");
                break;
            case "fault" or "faults" or "repair" or "leak" or "worn":
                if (reactor == null) { say("nuctest: no reactor on this sub"); return; }
                if (!reactor.FullMode) { say("note: the reactor is in vanilla mode. Faults and repairs need full mode (the console's mode switch)"); }
                if (what == "worn") { reactor.Item.Condition = reactor.Item.MaxCondition * Math.Clamp(Number(40f), 1f, 100f) / 100f; say($"reactor at {Number(40f):0} %"); break; }
                if (what == "faults" || arg == "clear") { reactor.Faults = ""; say("all faults cleared"); break; }
                string[] codes = what switch
                {
                    "leak" => [arg == "8" ? "T8" : "T7"],
                    "repair" when arg == "all" => [.. Repairs.Values],
                    "repair" => Repairs.TryGetValue(arg, out string? c) ? [c] : [],
                    _ => [arg.ToUpperInvariant()],
                };
                if (codes.Length == 0 || !codes.All(c => NucReactor.FaultInfo.Any(f => f.Code == c)))
                {
                    say("nuctest: fault codes are " + string.Join(" ", NucReactor.FaultInfo.Select(f => f.Code)) + "; parts are " + string.Join(" ", Repairs.Keys));
                    return;
                }
                bool identify = what != "fault" || args.Skip(2).Any(a => a.Equals("id", StringComparison.OrdinalIgnoreCase)) || arg == "id";
                foreach (string code in codes)
                {
                    reactor.Faults = string.Join(",", reactor.Faults.Split(',').Where(f => f != "" && !f.StartsWith(code)).Append(code + ":D"));
                    if (identify) { reactor.Identify(code); }
                    if (what == "repair" && ItemPrefab.FindByIdentifier($"nuc_part_{NucReactor.Orders[code].Part}".ToIdentifier()) is ItemPrefab part)
                    {
                        Entity.Spawner.AddItemToSpawnQueue(part, me.Inventory);
                    }
                }
                say(what switch
                {
                    "repair" => $"{string.Join(" ", codes)} identified, part in your inventory. Stand by the reactor, hold the part and use it (mechanics and engineers with 50 skill get hints)",
                    "leak" => $"{codes[0]} leaking and identified: shut its valve on the switchboard, bolt the flange with a wrench, open it, TEST T",
                    _ => $"fault {codes[0]} set" + (identify ? " and identified: screwdriver on the reactor, or the part" : ": PLANT FAULT, then FAULTS, TEST and ID at SKALA"),
                });
                break;
            case "clear":
                Clear(me, hull);
                say("cleared");
                break;
            default:
                var stations = what == "" ? Stations.Append(Other()).ToArray() : Stations.Append(Other()).Where(s => s.Name == what).ToArray();
                if (stations.Length == 0) { say(Help); return; }
                var rect = hull.WorldRect;
                for (int i = 0; i < stations.Length; i++)
                {
                    float x = stations.Length == 1 ? me.WorldPosition.X : rect.X + rect.Width * (i + 0.5f) / stations.Length;
                    SpawnStation(stations[i], new Vector2(x, me.WorldPosition.Y));
                }
                say("crates, left to right: " + string.Join(", ", stations.Select(s => s.Name)) + ". nuctest help for the rest");
                break;
        }
    }

    // Anything in the mod the stations forgot.
    static (string Name, string[] Crate, string[] Floor) Other()
    {
        var listed = Stations.SelectMany(s => s.Crate.Concat(s.Floor)).ToHashSet();
        var rest = ItemPrefab.Prefabs.Where(p => p.Identifier.Value.StartsWith("nuc_") && !listed.Contains(p.Identifier.Value)).ToList();
        bool Small(ItemPrefab p) => p.Tags.Contains("smallitem") || p.Tags.Contains("mediumitem");
        return ("other", rest.Where(Small).Select(p => p.Identifier.Value).ToArray(), rest.Where(p => !Small(p)).Select(p => p.Identifier.Value).ToArray());
    }

    static void SpawnStation((string Name, string[] Crate, string[] Floor) station, Vector2 at)
    {
        if (station.Crate.Length > 0)
        {
            Spawn(ItemPrefab.Prefabs["metalcrate"], at, null, crate =>
            {
                foreach (string id in station.Crate)
                {
                    if (ItemPrefab.FindByIdentifier(id.ToIdentifier()) is ItemPrefab p) { Entity.Spawner.AddItemToSpawnQueue(p, crate.OwnInventory, onSpawned: Filled); }
                }
            });
        }
        for (int i = 0; i < station.Floor.Length; i++)
        {
            if (ItemPrefab.FindByIdentifier(station.Floor[i].ToIdentifier()) is ItemPrefab p) { Spawn(p, at + new Vector2(50f * (i + 1), 0f), null, Filled); }
        }
    }

    static void Filled(Item item)
    {
        foreach (string id in Fill.GetValueOrDefault(item.Prefab.Identifier.Value, []))
        {
            if (item.OwnInventory != null && ItemPrefab.FindByIdentifier(id.ToIdentifier()) is ItemPrefab p)
            {
                Entity.Spawner.AddItemToSpawnQueue(p, item.OwnInventory, spawnIfInventoryFull: false);
            }
        }
    }

    static void Spawn(ItemPrefab prefab, Vector2 at, float? condition, Action<Item>? then = null) =>
        Entity.Spawner.AddItemToSpawnQueue(prefab, at, condition, onSpawned: item => { spawned.Add(item); then?.Invoke(item); });

    static void Dose(Character c, float mSv)
    {
        Radiation.Dose[c] = Radiation.Dose.GetValueOrDefault(c) + mSv;
        c.CharacterHealth.ApplyAffliction(null, AfflictionPrefab.Prefabs["radiationsickness"].Instantiate(mSv / 1000f * Radiation.SicknessPerSievert));
    }

    static void Intake(Character c)
    {
        foreach (var (id, strength) in new[] { ("nuc_int_iodine", 40f), ("nuc_int_caesium", 40f), ("nuc_int_plutonium", 30f), ("nuc_int_tritium", 20f), ("nuc_contaminated", 30f) })
        {
            c.CharacterHealth.ApplyAffliction(null, AfflictionPrefab.Prefabs[id].Instantiate(strength));
        }
        if (Radiation.Suit(c) is Item suit) { Radiation.SuitDirt[suit] = Radiation.SuitDirt.GetValueOrDefault(suit) + 50f; }
    }

    static void Clear(Character me, Hull hull)
    {
        foreach (Item item in spawned.Where(i => !i.Removed)) { Entity.Spawner.AddEntityToRemoveQueue(item); }
        foreach (Character buddy in buddies.Where(b => !b.Removed)) { Entity.Spawner.AddEntityToRemoveQueue(buddy); }
        spawned.Clear();
        buddies.Clear();
        MetalFire.Blazes.RemoveAll(b => b.Hull == hull);
        foreach (FireSource fire in hull.FireSources.ToList()) { fire.Remove(); }
        hull.WaterVolume = 0f;
        Radiation.Contamination.Remove(hull);
        Radiation.Alpha.Remove(hull);
        Radiation.Dose.Remove(me);
        foreach (string id in new[] { "radiationsickness", "nuc_int_iodine", "nuc_int_caesium", "nuc_int_plutonium", "nuc_int_tritium", "nuc_contaminated", "nuc_betaburn", "nuc_fatigue" })
        {
            me.CharacterHealth.ReduceAfflictionOnAllLimbs(id.ToIdentifier(), 1000f);
        }
        if (Radiation.Suit(me) is Item suit) { Radiation.SuitDirt.Remove(suit); }
    }
}
