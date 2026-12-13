using System.IO;
using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace NuclearReactorsDeluxe;

// Only runs if the mod folder has a nuc_autotest.txt (test-in-game.ps1 makes one).
// At the main menu it loads every vanilla sub, one per frame, and for each reactor checks placement, vanilla/full mode,
// the plant refuelled and started on AUTO, the radiation field, upgrades (numbers and layers) and the save format.
// It saves pictures, then quits.
static class AutoTest
{
    static readonly string ModDir = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(AutoTest).Assembly.Location)!, "..", ".."));
    static readonly string OutDir = Path.Combine(ModDir, "autotest");
    static readonly string[] Upgrades = ["nuc_coolantpumps", "nuc_leadshielding", "nuc_breeder", "nuc_generator", "increasereactoroutput", "decreasefuelconsumption"];
    static Queue<SubmarineInfo>? subs;
    static StreamWriter? log;
    static bool consolesSaved;
    static float triggerCheck;

    public static void Update(float deltaTime)
    {
        if (step >= 0) { Multiplayer(deltaTime); return; }
        if (subs == null)
        {
            if (Screen.Selected != null && Screen.Selected != GameMain.MainMenuScreen) { return; }
            if ((triggerCheck -= deltaTime) > 0f) { return; }
            triggerCheck = 1f;
            string trigger = Path.Combine(ModDir, "nuc_autotest.txt");
            // Skip "press any key" after loading: the game only takes the key while its window is in front.
            if (!File.Exists(trigger)) { return; }
            AccessTools.StaticFieldRefAccess<bool>(typeof(GameMain), "waitForKeyHit") = false;
            if (Screen.Selected != GameMain.MainMenuScreen || GameMain.GameScreen == null) { return; }
            string mode = File.ReadAllText(trigger).Trim();
            clicks = mode == "clicks";
            bool multiplayer = mode is "mp" or "clicks";
            File.Delete(trigger);
            if (Directory.Exists(OutDir)) { Directory.Delete(OutDir, recursive: true); }
            Directory.CreateDirectory(OutDir);
            log = new StreamWriter(Path.Combine(OutDir, "results.txt")) { AutoFlush = true };
            if (multiplayer) { step = 0; return; }
            subs = new(SubmarineInfo.SavedSubmarines
                .Where(s => s.IsVanillaSubmarine() && !s.IsOutpost && s.Type != SubmarineType.Ruin)
                .OrderBy(s => s.Type).ThenBy(s => s.Name));
            log.WriteLine($"{subs.Count} subs to test");
            foreach (string ogg in Directory.GetFiles(Path.Combine(ModDir, "Content", "Sounds"), "*.ogg"))
            {
                try { GameMain.SoundManager.LoadSound(ogg).Dispose(); }
                catch (Exception e) { log.WriteLine($"  sound {Path.GetFileName(ogg)} failed: {e.Message}"); }
            }
            log.WriteLine($"  sounds checked: {Directory.GetFiles(Path.Combine(ModDir, "Content", "Sounds"), "*.ogg").Length}");
            return;
        }
        if (log == null) { return; }

        if (subs.Count == 0)
        {
            Submarine.Unload();
            // The game's own console (internal): every red line, so content errors show up in the results.
            var messages = AccessTools.Field(AccessTools.TypeByName("Barotrauma.DebugConsole"), "Messages")?.GetValue(null) as System.Collections.IEnumerable;
            foreach (object m in messages ?? Array.Empty<object>())
            {
                var t = Traverse.Create(m);
                string text = t.Field("Text").GetValue()?.ToString() ?? t.Property("Text").GetValue()?.ToString() ?? "";
                object? colour = t.Field("Color").GetValue() ?? t.Property("Color").GetValue();
                if (colour is Color c && c == Color.Red || text.Contains("rror")) { log.WriteLine("  console: " + text); }
            }
            log.WriteLine("done");
            log.Dispose();
            log = null;
            GameMain.Instance.Exit();
            return;
        }

        SubmarineInfo info = subs.Dequeue();
        log.WriteLine($"loading {info.Type} {info.Name}");
        try
        {
            Submarine.Load(info, unloadPrevious: true);
            foreach (Item item in Item.ItemList.Where(i => i.GetComponent<NucReactor>() != null).ToList())
            {
                Check(info, item, item.GetComponent<NucReactor>());
            }
        }
        catch (Exception e)
        {
            log.WriteLine($"  ERROR {e}");
        }
    }

    // test-in-game.ps1 -Multiplayer: host a server the way the menu does, start a sandbox round, then ask the server to
    // set things up and compare what it says with what reached this client. Every step waits for the one before.
    static int step = -1;
    static float timer;
    static string? reply;

    public static void ServerSaid(string text)
    {
        reply = text;
        log?.WriteLine($"  server says: {text}");
    }

    static void Multiplayer(float deltaTime)
    {
        timer += deltaTime;
        var client = GameMain.Client;
        var reactor = Item.ItemList.Select(i => i.GetComponent<NucReactor>()).FirstOrDefault(r => r is { FullMode: true });
        if (timer > 120f) { Finish($"TIMED OUT at step {step}"); return; }
        switch (step)
        {
            case 0:
                var menu = GameMain.MainMenuScreen;
                AccessTools.FieldRefAccess<MainMenuScreen, GUITextBox>("serverNameBox")(menu).Text = "NUC self-test";
                AccessTools.FieldRefAccess<MainMenuScreen, GUITextBox>("passwordBox")(menu).Text = "";
                AccessTools.FieldRefAccess<MainMenuScreen, GUITickBox>("isPublicBox")(menu).Selected = false;
                AccessTools.Method(typeof(MainMenuScreen), "StartServer").Invoke(menu, null);
                Next("hosting a private server");
                break;
            case 1 when client is { IsServerOwner: true } && Screen.Selected == GameMain.NetLobbyScreen && timer > 5f:
                int sandbox = GameMain.NetLobbyScreen.ModeList.Content.Children.ToList().FindIndex(c => c.UserData == GameModePreset.Sandbox);
                if (sandbox >= 0) { client.RequestSelectMode(sandbox); }
                Next($"in the lobby as owner; sandbox is mode {sandbox}");
                break;
            case 2 when timer > 2f:
                client!.RequestStartRound();
                Next("starting the round");
                break;
            case 3 when GameMain.GameSession is { IsRunning: true } && Character.Controlled != null:
                Next($"round running, playing {Character.Controlled.Name}");
                break;
            case 4 when clicks && timer > 5f:
                Ask("near");
                step = 20;
                break;
            case 20 when reply != null && timer > 2f && reactor != null:
                Select(reactor);
                reactor.ShowPage(1);
                Next("at the reactor, console on SWITCHBOARD");
                break;
            case 21 when timer > 2f && reactor != null:
                Select(reactor);
                probe = reactor.boardHits.Select(h => (h.box, h.tip.Split('\n')[0], h.click != null)).ToList();
                log!.WriteLine($"  {probe.Count} controls; board {reactor.board?.Rect}, selected {Character.Controlled?.SelectedItem == reactor.Item}");
                probeAt = probePhase = 0;
                Next("clicking every control");
                break;
            case 22 when reactor != null:
                timer = 0f;
                Probe(reactor);
                break;
            case 4 when timer > 5f:
                Net.SendTest("setup");
                Next("asked the server to set up");
                break;
            case 5 when reply != null && timer > 4f:
                log!.WriteLine($"  here: {View(reactor)}");
                if (reactor != null)
                {
                    Net.Act(reactor.Item, (byte)NucReactor.Do.Scram);
                    Net.Act(reactor.Item, (byte)NucReactor.Do.Flow, 0.42f);
                }
                Next("pressed SCRAM and set the flow valve to 0.42");
                break;
            case 6 when timer > 4f:
                log!.WriteLine($"  here: {View(reactor)}");
                Ask("report");
                break;
            case 7 when reply != null:
                if (reactor != null) { Net.Act(reactor.Item, (byte)NucReactor.Do.Reset); }
                Next("pressed RESET");
                break;
            case 8 when timer > 4f:
                log!.WriteLine($"  here: {View(reactor)}");
                Ask("report");
                break;
            case 9 when reply != null:
                Finish("done");
                break;
        }
    }

    // -Clicks: the mouse goes onto each control in turn: a few frames of hover, a press, a release. Each line says what
    // the game had under the mouse, then the sound and held control on the press, then the sound on the release.
    static bool clicks;
    static List<(Rectangle box, string tip, bool clickable)> probe = [];
    static int probeAt, probePhase;
    static string hovered = "", pressed = "";
    static Microsoft.Xna.Framework.Input.MouseState? fakeMouse;

    static void FakeAt(Point at, bool down) => fakeMouse = new(at.X, at.Y, 0,
        down ? Microsoft.Xna.Framework.Input.ButtonState.Pressed : Microsoft.Xna.Framework.Input.ButtonState.Released,
        default, default, default, default);

    static void Probe(NucReactor reactor)
    {
        if (probeAt >= probe.Count) { fakeMouse = null; Finish("clicks done"); return; }
        var (box, tip, clickable) = probe[probeAt];
        Select(reactor);
        probePhase++;
        if (probePhase <= 3) { FakeAt(box.Center, false); NucReactor.LastClick = ""; }
        else if (probePhase == 4) { hovered = Seen(reactor); FakeAt(box.Center, true); }
        else if (probePhase == 7) { pressed = $"{NucReactor.LastClick}, holding '{reactor.pressing.Split('\n')[0]}'"; NucReactor.LastClick = ""; FakeAt(box.Center, false); }
        else if (probePhase == 10)
        {
            log!.WriteLine($"  {(clickable ? "" : "(label) ")}{tip} | under mouse: {hovered} | press: {pressed} | release: {NucReactor.LastClick}");
            probeAt++;
            probePhase = 0;
        }
    }

    static void Select(NucReactor r)
    {
        if (Character.Controlled is not Character me || me.SelectedItem == r.Item) { return; }
        if (!r.Item.TryInteract(me, ignoreRequiredItems: true, forceSelectKey: true)) { me.SelectedItem = r.Item; }
        if (me.SelectedItem != r.Item) { log!.WriteLine($"  can't select the reactor: {Vector2.Distance(me.WorldPosition, r.Item.WorldPosition):0} away"); }
    }

    static string Seen(NucReactor r) => (GUI.MouseOn == r.board ? "board" : GUI.MouseOn?.GetType().Name ?? "nothing") +
        (Inventory.IsMouseOnInventory ? " + INVENTORY" : "") + (Character.Controlled?.SelectedItem == r.Item ? "" : ", reactor NOT selected");

    [HarmonyPatch(typeof(PlayerInput), nameof(PlayerInput.Update))]
    static class FakeMouse
    {
        static void Postfix()
        {
            if (fakeMouse is not Microsoft.Xna.Framework.Input.MouseState m) { return; }
            AccessTools.StaticFieldRefAccess<Microsoft.Xna.Framework.Input.MouseState>(typeof(PlayerInput), "mouseState") = m;
            AccessTools.StaticFieldRefAccess<bool>(typeof(PlayerInput), "allowInput") = true;
        }
    }

    // The test runs with the game window behind others; the game ignores input then.
    [HarmonyPatch(typeof(GameMain), nameof(GameMain.WindowActive), MethodType.Getter)]
    static class ActiveWindow
    {
        static void Postfix(ref bool __result) { if (fakeMouse != null) { __result = true; } }
    }

    static void Next(string what)
    {
        log?.WriteLine($"step {step}: {what}");
        step++;
        timer = 0f;
    }

    static void Ask(string what)
    {
        reply = null;
        Net.SendTest(what);
        Next($"asked the server for a {what}");
    }

    static string View(NucReactor? r) => r?.Plant is not ReactorSim.Plant p ? "no full-mode reactor with a plant here" :
        $"reactor #{r.Item.ID} power {r.PowerOn}, flow {p.FlowValve:0.00}, tripped {p.ReactorTripped}, " +
        $"room dirt {(r.Item.CurrentHull is Hull h ? Radiation.Contamination.GetValueOrDefault(h) : 0):0.0}, blazes {MetalFire.Blazes.Count}, " +
        $"log {r.EventLog.Count}; messages: plant {Net.PlantMessages}, world {Net.WorldMessages}, fx {Net.FxMessages}";

    static void Finish(string what)
    {
        log?.WriteLine(what);
        log?.Dispose();
        log = null;
        step = -1;
        GameMain.Client?.Quit();
        GameMain.Instance.Exit();
    }

    static void Check(SubmarineInfo info, Item item, NucReactor reactor)
    {
        string name = $"{info.Type}_{info.Name}_{item.ID}";
        log!.WriteLine($"  {item.Prefab.Identifier} #{item.ID}: {reactor.Placement}");
        Try("picture", () => SavePicture(item, name));

        // A round gives the player's sub team 1; pirates, beacons and wrecks stay team "none".
        if (info.Type == SubmarineType.Player) { item.Submarine.TeamID = CharacterTeamType.Team1; }
        reactor.CheckMode();
        log.WriteLine($"    mode: {(reactor.FullMode ? "FULL" : "vanilla")}");

        bool fullMode = reactor.FullMode;
        if (info.Type != SubmarineType.Player) { Try("save", () => SaveCheck(item)); return; }

        Try("rooms", () => log.WriteLine("    1MC rooms: " + string.Join(", ", Hull.HullList.Where(h => h.Submarine == item.Submarine && h.RoomName != "")
            .Select(h => $"{h.RoomName}={ShipAlarms.Place(h)}").Distinct())));
        Try("plant", () => RunPlant(item, reactor, name));
        Try("licence", () => Licence(item, reactor));
        Try("radiation", () => log.WriteLine($"    radiation: {Field(item)}"));
        if (!consolesSaved) { Try("systems", () => Systems(item, reactor)); }
        {
            Try("upgrades", () =>
            {
                string before = $"output {reactor.MaxPowerOutput:0} kW, fuel rate {reactor.FuelConsumptionRate:0.###}, meltdown {reactor.MeltdownDelay:0} s";
                foreach (string id in Upgrades) { item.AddUpgrade(new Upgrade(item, UpgradePrefab.Find(id.ToIdentifier())!, 3)); }
                reactor.ReadUpgrades();
                log.WriteLine($"    all upgrades at 3: {before} -> output {reactor.MaxPowerOutput:0} kW, fuel rate {reactor.FuelConsumptionRate:0.###}, " +
                    $"meltdown {reactor.MeltdownDelay:0} s; pumps {reactor.CoolantPumps}, lead {reactor.LeadShielding}, regulator {reactor.Regulator}, " +
                    $"breeder {reactor.Breeder}, generator {reactor.GeneratorLevel}");
                log.WriteLine($"    radiation with lead 3: {Field(item)}");
                SavePicture(item, name + "_upgraded");
            });
        }

        Try("save", () => SaveCheck(item));
        Try("cabinets", () => Cabinets(item));
        Try("bridge", () =>
        {
            // design/59: the captain's controls are on the nav terminal. Is there one, and is it on this reactor's boat?
            var helm = Item.ItemList.FirstOrDefault(i => i.Submarine == item.Submarine && i.GetComponent<Barotrauma.Items.Components.Steering>() != null);
            log.WriteLine($"    nav terminal ({item.Submarine.Info.Name}): {(helm == null ? "NONE" : $"{helm.Prefab.Identifier.Value} in {helm.CurrentHull?.RoomName ?? "no room"}")}, " +
                $"old wall panels {Item.ItemList.Count(i => i.Submarine == item.Submarine && i.Prefab.Identifier == "nuc_bridgepanel")}");
            // Any REACTOR SHUTDOWN button left in a helm's button box after hiding?
            var helms = Item.ItemList.Where(i => i.Submarine == item.Submarine && i.GetComponent<Barotrauma.Items.Components.Steering>() != null).ToList();
            int Shutdowns() => helms.Sum(h => NavBridge.OnTheNavTerminal.ShutdownButtons(h).Count());
            int before = Shutdowns();
            foreach (Item h in helms) { NavBridge.OnTheNavTerminal.HideShutdownButtons(h); }
            log.WriteLine($"      shutdown buttons on the helm's box: {before} before, {Shutdowns()} left visible");
            if (!consolesSaved)
            {
                int W = GameMain.GraphicsWidth, H = GameMain.GraphicsHeight;
                float sh = H * 0.19f, ph = H * 0.7f;
                Render("bridge_panel", W, H, batch =>
                {
                    batch.Begin(SpriteSortMode.Deferred, samplerState: SamplerState.LinearClamp, rasterizerState: GameMain.ScissorTestEnable);
                    NavBridge.DrawForTest(batch, reactor, new Rectangle((int)(W * 0.2135f), (int)(H * 0.693f), (int)(sh * 300 / 210), (int)sh),
                        new Rectangle((int)((W - ph * 600 / 440) / 2), (int)((H - ph) / 2), (int)(ph * 600 / 440), (int)ph));
                });
                log.WriteLine("    bridge_panel.png: nav strip and full panel");
            }
        });

        if (!consolesSaved)
        {
            consolesSaved = true;
            reactor.FullMode = false;
            Try("console", () => SaveConsole(reactor, "console_vanilla"));
            reactor.FullMode = true;
            Try("console", () => SaveConsole(reactor, "console_running"));
            Try("console", () =>
            {
                reactor.PowerOn = false;
                Run(reactor, 20f, 0.6f);
                SaveConsole(reactor, "console_tripped");
                log.WriteLine($"    after SCRAM: {Alarms.Advice(reactor, reactor.Plant!)}; tiles lit: {string.Join(", ", Alarms.Tiles.Where(t => t.On(reactor.Plant!)).Select(t => t.Name))}");
                // The user's report: RESET, then START TURBINE straight away on a core that makes no heat.
                var sp = reactor.Plant!;
                reactor.Act(null!, (byte)NucReactor.Do.Reset, 1f);
                Run(reactor, 2f, 0.6f);
                reactor.Act(null!, (byte)NucReactor.Do.StartTurbine, 1f);
                Run(reactor, 2f, 0.6f);
                log.WriteLine($"    RESET then START TURBINE at once: tripped {sp.ReactorTripped}, turbine {(sp.TurbineTripped ? "refused" : "started")}, " +
                    $"power {sp.Power * 100:0.###} %, xenon wait {sp.XenonWait() / 60:0.0} min, advice: {Alarms.Advice(reactor, sp)}");
                // In manual a scram drops the central rod switch to IN, so RESET alone never pulls rods.
                reactor.Act(null!, (byte)NucReactor.Do.Auto, 0f);
                reactor.Act(null!, (byte)NucReactor.Do.CentralRod, 1f);
                reactor.Act(null!, (byte)NucReactor.Do.Scram, 1f);
                Run(reactor, 5f, 0.6f);
                reactor.Act(null!, (byte)NucReactor.Do.Reset, 1f);
                Run(reactor, 20f, 0.6f);
                log.WriteLine($"    manual SCRAM then RESET: central rod switch {(sp.ShutdownBankOut ? "OUT" : "IN")}, central rod {sp.ShutdownBank * 100:0} %, " +
                    $"bank {sp.ControlBank * 100:0} %, falling {sp.StartupRate < 0}, advice: {Alarms.Advice(reactor, sp)}");
                // A manual start-up by the book: central rod out first (RODS locked meanwhile), then rods up until the turbine can start.
                reactor.Act(null!, (byte)NucReactor.Do.PumpA, 2f);
                reactor.Act(null!, (byte)NucReactor.Do.PumpB, 2f);
                reactor.Act(null!, (byte)NucReactor.Do.Flow, 1f);
                reactor.Act(null!, (byte)NucReactor.Do.CentralRod, 1f);
                reactor.Act(null!, (byte)NucReactor.Do.Rods, 1f);
                Run(reactor, 5f, 0.6f);
                string early = $"5 s in: central rod {sp.ShutdownBank * 100:0} %, bank {sp.ControlBank * 100:0} %, lever locked {reactor.LeverLocked(sp, 0)}";
                double outAt = -1, criticalAt = -1, turbineAt = -1, peakRate = 0;
                for (int s = 5; s < 600 && turbineAt < 0 && !sp.ReactorTripped; s++)
                {
                    reactor.Act(null!, (byte)NucReactor.Do.Rods, sp.Power < 0.03 ? 1f : (float)sp.ControlBank);
                    Run(reactor, 1f, 0.6f);
                    peakRate = Math.Max(peakRate, sp.StartupRate);
                    if (outAt < 0 && sp.ShutdownBank >= 1) { outAt = s; }
                    if (criticalAt < 0 && sp.Power > 1e-3 && sp.StartupRate > 0.2) { criticalAt = s; }
                    if (sp.CanStartTurbine) { reactor.Act(null!, (byte)NucReactor.Do.StartTurbine, 1f); turbineAt = s; }
                }
                log.WriteLine($"    manual start-up, {sp.Canisters} x {sp.Fuel}: {early}; central rod out at {outAt:0} s, critical at {criticalAt:0} s, " +
                    $"turbine at {turbineAt:0} s, peak rate {peakRate:0.00} DPM, {(sp.ReactorTripped ? "TRIPPED: " + sp.TripCause : "running")}, advice: {Alarms.Advice(reactor, sp)}");
                SaveConsole(reactor, "console_manual_start");
                reactor.Act(null!, (byte)NucReactor.Do.Auto, 1f);
            });
            Try("radiation save", () =>
            {
                var rooms = Hull.HullList.Where(h => h.Submarine == item.Submarine).OrderBy(h => h.ID).ToList();
                Radiation.Contamination[rooms[^1]] = 3.5f;
                string saved = reactor.RadiationSave;
                Radiation.Contamination.Clear();
                reactor.RadiationSave = saved;
                reactor.OnMapLoaded();
                log.WriteLine($"    radiation save: \"{saved}\" -> last room back at {Radiation.Contamination.GetValueOrDefault(rooms[^1]):0.00} mSv/h");
                Radiation.Contamination.Clear();
            });
            Try("pda", () => SavePda(item));
            Try("books", () => SaveBooks(item));
            string[] pageNames = ["reactor", "switchboard", "terminal", "coremap", "alarms"];
            for (int i = 0; i < pageNames.Length; i++)
            {
                int index = i;
                Try("console page", () =>
                {
                    reactor.ShowPage(index);
                    if (index == 2) { AccessTools.FieldRefAccess<NucReactor, double>("bootStart")(reactor) = -99; }
                    SaveConsole(reactor, "console_" + pageNames[index]);
                });
            }
            reactor.ShowPage(0);
        }
        reactor.FullMode = fullMode;
    }

    // design/45: an HEU canister in a core with no fuel licence runs away; SCRAM in time and only that canister fails.
    static void Licence(Item item, NucReactor reactor)
    {
        int licence = reactor.FuelLicence;
        reactor.FuelLicence = 0;
        var p = reactor.Plant!;
        reactor.PowerOn = false;
        Run(reactor, 5f, 0.6f);
        Item old = reactor.Rods().First();
        old.Drop(null);
        var heu = new Item(ItemPrefab.Prefabs["nuc_fuel_heu"], item.WorldPosition, item.Submarine);
        item.OwnInventory.TryPutItem(heu, null);
        reactor.PowerOn = true;
        p.ResetTrip();
        double peak = 0;
        for (int second = 0; second < 240 && !p.ReactorTripped && peak < 1.2; second++) { Run(reactor, 1f, 0.6f); peak = Math.Max(peak, p.Power); }  // until it runs away
        string running = $"unlicensed {reactor.UnlicensedFuel}, extra {p.Unlicensed:0} pcm, peak power {peak * 100:0} %, {(p.ReactorTripped ? "tripped " + p.TripCause : "no trip")}";
        reactor.PowerOn = false;
        Run(reactor, 5f, 0.6f);
        log!.WriteLine($"    HEU with no licence, loaded scrammed, started, scrammed once it ran away: {running}; after SCRAM: HEU condition {heu.Condition:0}, failed fuel {p.FailedFuel}, log: {reactor.EventLog.LastOrDefault()}");
        heu.Remove();
        item.OwnInventory.TryPutItem(old, null);
        p.FailedFuel = false;
        reactor.FuelLicence = licence;
        reactor.PowerOn = true;
        p.ResetTrip();
    }

    static void SaveCheck(Item item)
    {
        XElement saved = item.Save(new XElement("Submarine"));
        var component = saved.Element("Reactor");
        log!.WriteLine($"    saved as: {(component != null && saved.Element("NucReactor") == null ? "<Reactor>" : "WRONG")}, " +
            $"{saved.Elements("Upgrade").Count()} upgrades, " +
            $"plant state {component?.Attribute("PlantState")?.Value.Length ?? 0} characters");
    }

    // Stage 2: scram, our fuel in, reset, AUTO on, 12 minutes of game time at 60 % of the sub's maximum load.
    static void RunPlant(Item item, NucReactor reactor, string name)
    {
        var inventory = item.OwnInventory;
        string before = string.Join(" ", inventory.AllItems.Select(i => i.Prefab.Identifier));
        reactor.FullMode = true;
        Run(reactor, 4f, 0f);
        var start = reactor.Plant!;
        string Where(string tag) => string.Join(" ", Item.ItemList.Where(i => i.Submarine == item.Submarine && (i.HasTag(tag.ToIdentifier()) || i.Prefab.Identifier.Value.Contains("fuelrod")))
            .Select(i => $"{i.Prefab.Identifier}@{i.Container?.Prefab.Identifier.Value ?? "floor"}"));
        log!.WriteLine($"    new game: {(start.ReactorTripped ? "TRIPPED: " + start.TripCause : "not tripped")}, power {reactor.PowerOn}, core [{string.Join(" ", inventory.AllItems.Select(i => i.Prefab.Identifier))}], " +
            $"pumps {string.Join("/", start.Pumps)}, central rod {start.ShutdownBank * 100:0} %, bank {start.ControlBank * 100:0} %; fuel now: {Where("nuc_fuel")}");
        before = string.Join(" ", inventory.AllItems.Select(i => i.Prefab.Identifier));
        reactor.PowerOn = reactor.AutoTemp = true;
        // AUTO needs the regulator upgrade now (or a bot at the console).
        item.AddUpgrade(new Upgrade(item, UpgradePrefab.Find("nuc_regulator".ToIdentifier())!, 1));
        reactor.ReadUpgrades();
        Run(reactor, 0.1f, 0f);
        // Refuel the way you should: scram first, then load. With every rod in, the core must stay subcritical.
        reactor.PowerOn = false;
        Run(reactor, 5f, 0f);
        // The fuel a new boat gets (LEU, HALEU from tier 2), as much as the rating needs but no more than the rods hold (design/42 margin).
        var fuel = (item.Submarine?.Info.Tier ?? 1) >= 2 ? ReactorSim.Fuel.HALEU : ReactorSim.Fuel.LEU;
        int load = Math.Clamp((int)MathF.Ceiling(reactor.Scale * 5000f / NucReactor.Specs[fuel].KW), 1, NucReactor.Specs[fuel].Margin);
        while (inventory.AllItems.Count(i => i.HasTag("nuc_fuel".ToIdentifier())) < load)
        {
            var rod = new Item(ItemPrefab.Prefabs[$"nuc_fuel_{fuel.ToString().ToLowerInvariant()}"], item.WorldPosition, item.Submarine);
            if (!inventory.TryPutItem(rod, null)) { rod.Remove(); break; }
        }
        log!.WriteLine($"    fuel: [{before}] -> [{string.Join(" ", inventory.AllItems.Select(i => i.Prefab.Identifier))}]");
        Run(reactor, 30f, 0f);
        log.WriteLine($"    refuelled while scrammed: power {reactor.Plant!.Power * 100:0.####} %, reactivity {reactor.Plant.ReactivityWith(reactor.Plant.ControlBank, reactor.Plant.ShutdownBank):0} pcm");
        reactor.PowerOn = true;
        reactor.Plant.ResetTrip();
        // AUTO waits for plant power: diesel in, the generator started.
        if (!reactor.GeneratorTanks.Any()) { inventory.TryPutItem(new Item(ItemPrefab.Prefabs["nuc_diesel"], item.WorldPosition, item.Submarine), NucReactor.GeneratorSlot, false, false, null); }
        if (!reactor.GeneratorRunning) { reactor.CrankGenerator(); }
        string FuelLeft() => string.Join(" ", reactor.Rods().Select(r => $"{r.Condition / r.MaxCondition * 100:0.00}"));
        string fuelBefore = FuelLeft();
        double online = -1;
        for (int second = 0; second < 720; second++)
        {
            Run(reactor, 1f, 0.6f);
            if (online < 0 && !reactor.Plant!.TurbineTripped) { online = second; }
        }
        var p = reactor.Plant!;
        log.WriteLine($"    plant on AUTO: turbine online at {online:0} s, power {p.Power * 100:0} %, T-avg {p.TAvg:0.0} °C, " +
            $"grid {p.GridOutput * reactor.Scale:0} kW for a {reactor.Load:0} kW load, voltage {p.Voltage:0.00}, " +
            $"battery {p.Battery * 100:0} %, {(p.ReactorTripped ? "TRIPPED " + p.TripCause : "running")}, fission rate shown {reactor.FissionRate:0}, temperature {reactor.Temperature:0}");
        string fuelAfter = FuelLeft();
        Run(reactor, 120f, 0.05f);
        log.WriteLine($"    fuel left: [{fuelBefore}] -> [{fuelAfter}] after 12 min -> [{FuelLeft()}] after 2 more min at {p.Power * 100:0.0} % power");
    }

    // design/59: the kit put into this sub's own cabinets the way the round does it, the reactor cabinet sorted, then every mod
    // item in every container listed and anything out of place flagged. The test items go again afterwards.
    static void Cabinets(Item reactorItem)
    {
        var sub = reactorItem.Submarine;
        Item? Cabinet(string tag) => Item.ItemList.FirstOrDefault(i => i.Submarine == sub && i.HasTag(tag.ToIdentifier()) && i.OwnInventory != null);
        Item? reactorCab = Cabinet("reactorcab"), medCab = Cabinet("medcab"), engCab = NucReactor.MechanicCabinet(sub, reactorCab);
        int brackets = Item.ItemList.Count(i => i.Submarine == sub && i.CurrentHull != null && i.CurrentHull == reactorItem.CurrentHull && i.HasTag("extinguisherholder".ToIdentifier()));
        log!.WriteLine($"    cabinets ({sub.Info.Name}): reactor {reactorCab?.Prefab.Identifier.Value ?? "NONE"}, medical {(medCab == null ? "NONE" : "yes")}, " +
            $"mechanic {engCab?.Prefab.Identifier.Value ?? "NONE"}; reactor room extinguisher brackets {brackets}");
        var added = new List<Item>();
        var full = new List<string>();
        foreach (var (id, amount, tag) in NucReactor.Kit)
        {
            Item? cab = tag switch { "medcab" => medCab, "engcab" => engCab ?? reactorCab, "nobracket" => brackets > 0 ? null : reactorCab, _ => reactorCab };
            if (tag == "nobracket" && cab == null) { continue; }
            // As the kit does it: fuel counts the fuel already there and tops up with the same kind.
            var fuelThere = id == "nuc_fuel_leu" ? cab?.OwnInventory.AllItems.Distinct().Where(i => i.HasTag("nuc_fuel".ToIdentifier())).ToList() ?? [] : [];
            var prefab = fuelThere.Count > 0 ? fuelThere[^1].Prefab : ItemPrefab.Prefabs[id];
            for (int k = fuelThere.Count; k < amount; k++)
            {
                var it = new Item(prefab, reactorItem.WorldPosition, sub);
                added.Add(it);
                if (cab == null || !cab.OwnInventory.TryPutItem(it, null)) { full.Add(id); }
            }
        }
        if (reactorCab != null) { NucReactor.SortCabinet(reactorCab, engCab, brackets > 0); }
        string Slot(int s) => reactorCab?.OwnInventory.GetItemsAt(s) is { } items && items.Any() ? $"{items.First().Prefab.Identifier.Value}x{items.Count()}" : "-";
        string[] want = ["nuc_pda", "nuc_geiger", "nuc_fuel_", "nuc_tongs", "nuc_dustmask"];
        bool ordered = Enumerable.Range(0, 5).All(s => Slot(s).StartsWith(want[s])) && Slot(2).EndsWith("x2");
        log.WriteLine($"      reactor cab: {(ordered ? "order OK" : "ORDER WRONG")} [{string.Join(" ", Enumerable.Range(0, reactorCab?.OwnInventory.Capacity ?? 0).Select(Slot))}]" +
            (full.Count > 0 ? $"; DID NOT FIT: {string.Join(", ", full)}" : ""));
        // Everything of ours on the boat, by where it is: radioactive things belong in the reactor cabinet or the cask only.
        string[] hot = ["nuc_fuel", "nuc_spent", "nuc_blanket", "nuc_wastebag"];
        foreach (var group in Item.ItemList.Where(i => i.Submarine == sub && i.Prefab.Identifier.Value.StartsWith("nuc_") && i.Container != null && i.Container != reactorItem)
            .GroupBy(i => i.Container))
        {
            Item box = group.Key;
            bool reactorPlace = box == reactorCab || box.HasTag("nuc_cask".ToIdentifier()) || box.HasTag("nuc_fuelbox".ToIdentifier()) || box.HasTag("nuc_coolchamber".ToIdentifier());
            var wrong = group.Where(i => !reactorPlace && hot.Any(h => i.HasTag(h.ToIdentifier())) || box == reactorCab && !NucReactor.InReactorCabinet(i, engCab, brackets > 0) ||
                i.Prefab.Identifier.Value.StartsWith("nuc_part_") && box != (engCab ?? reactorCab) ||
                box == Cabinet("medcab") && i.Prefab.Category.HasFlag(MapEntityCategory.Equipment) || i.HasTag("nuc_handbook".ToIdentifier()) && box == reactorCab).ToList();
            log.WriteLine($"      in {box.Prefab.Identifier.Value}: {string.Join(", ", group.GroupBy(i => i.Prefab.Identifier.Value).Select(g => $"{g.Key}x{g.Count()}"))}" +
                (wrong.Count > 0 ? $"  OUT OF PLACE: {string.Join(", ", wrong.Select(i => i.Prefab.Identifier.Value).Distinct())}" : ""));
        }
        foreach (Item it in added) { it.Remove(); }
    }

    // The design/13 systems on the first player sub: kit, Circle William, suppression, generator, a hot canister pulled out.
    static void Systems(Item item, NucReactor reactor)
    {
        var p = reactor.Plant!;
        log!.WriteLine($"    kit: spawner {(Entity.Spawner != null ? "yes" : "none at the menu")}, given {reactor.KitGiven}; slots [{string.Join(" ", Enumerable.Range(0, item.OwnInventory.Capacity).Select(i => item.OwnInventory.GetItemAt(i)?.Prefab.Identifier.Value ?? "-"))}]");
        foreach (var (id, slot) in new[] { ("nuc_agent_novec", NucReactor.AgentSlot), ("nuc_agent_co2", NucReactor.AgentSlot + 1), ("nuc_diesel", NucReactor.GeneratorSlot) })
        {
            var added = new Item(ItemPrefab.Prefabs[id], item.WorldPosition, item.Submarine);
            if (!item.OwnInventory.TryPutItem(added, slot, false, false, null)) { log.WriteLine($"    could not put {id} in slot {slot}"); added.Remove(); }
        }

        reactor.CircleWilliam = true;
        Run(reactor, 0.5f, 0.6f);
        var vents = Item.ItemList.Where(i => i.Submarine == item.Submarine).Select(i => i.GetComponent<Vent>()).OfType<Vent>().ToList();
        log.WriteLine($"    circle william: {vents.Count(v => v.OxygenFlowBlockedTime > 0)} of {vents.Count} vents blocked");
        reactor.CircleWilliam = false;

        if (item.CurrentHull is Hull hull)
        {
            new FireSource(item.WorldPosition, hull);
            Run(reactor, 12f, 0.6f);
            log.WriteLine($"    fire: {hull.FireSources.Count} fires, suppression countdown {reactor.SuppressionCountdown:0} s");
            Run(reactor, 31f, 0.6f);
            log.WriteLine($"    after discharge: {hull.FireSources.Count} fires, oxygen {hull.OxygenPercentage:0} %, cylinders " +
                string.Join(" ", reactor.Slots(NucReactor.AgentSlot, 2).Select(c => $"{c.Prefab.Identifier}={c.Condition:0}")) + $"; log: {reactor.EventLog.LastOrDefault()}");
            hull.Oxygen = hull.Volume;
        }

        Try("blanket", () =>
        {
            item.AddUpgrade(new Upgrade(item, UpgradePrefab.Find("nuc_breeder".ToIdentifier())!, 1));
            reactor.ReadUpgrades();
            var blanket = new Item(ItemPrefab.Prefabs["nuc_blanket_du"], item.WorldPosition, item.Submarine);
            bool placed = item.OwnInventory.TryPutItem(blanket, NucReactor.BlanketSlot, false, false, null);
            for (int second = 0; second < 300 && p.Power < 0.3; second++) { Run(reactor, 1f, 0.6f); }  // it breeds only at power: let AUTO get back up
            Run(reactor, 60f, 0.6f);
            log.WriteLine($"    DU blanket: in its slot {placed}, after 60 s at {p.Power * 100:0} %: bred {(1 - blanket.Condition / blanket.MaxCondition) * 100:0.0} %, costs {p.Blanket:0} pcm");
            blanket.Condition = 0.01f;
            Run(reactor, 2f, 0.6f);
            log.WriteLine($"    blanket done: slot holds {item.OwnInventory.GetItemAt(NucReactor.BlanketSlot)?.Prefab.Identifier.Value ?? "nothing"}; log: {reactor.EventLog.LastOrDefault()}");
            item.OwnInventory.GetItemAt(NucReactor.BlanketSlot)?.Remove();
        });

        int pulls = 0;
        while (!reactor.GeneratorRunning && pulls < 10) { reactor.CrankGenerator(); pulls++; }
        reactor.AutoTemp = false;
        p.TurbineTripped = true;
        Run(reactor, 2f, 0.6f);
        log.WriteLine($"    generator: running after {pulls} pulls; turbine tripped, pumps on {reactor.PowerSource}");
        reactor.CrankGenerator();
        reactor.AutoTemp = true;
        p.ResetTrip();
        Run(reactor, 60f, 0.6f);

        Item rod = reactor.Rods().First();
        var fuel = rod.GetComponent<NucFuel>();
        log.WriteLine($"    canister in the core: heat {fuel?.Heat:0.00}, activity {fuel?.Activity:0.00}, quality {rod.Quality}");
        rod.Drop(null);
        Run(reactor, 1f, 0.6f);
        Radiation.ComputeField();
        log.WriteLine($"    canister pulled at power: strength {fuel?.RadiationStrength:0}, ambient at it {Radiation.AmbientAt(rod.WorldPosition, rod.CurrentHull) * 1000:0} µSv/h, " +
            $"reactor {(p.ReactorTripped ? "tripped: " + p.TripCause : "running")}, canisters {p.Canisters}");
        item.OwnInventory.TryPutItem(rod, 0, false, false, null);
        p.ResetTrip();

        string[] gear = ["nuc_tongs", "nuc_ki", "nuc_hazmat", "nuc_cask", "nuc_radmonitor", "nuc_agent_fm200", "nuc_agent_novec", "nuc_agent_co2", "nuc_agent_halon"];
        ShowItems(item, "gear", gear);
        ShowItems(item, "gear2", ["nuc_geiger", "nuc_pdachip", "nuc_fuelbox", "nuc_soapwater", "nuc_sprayer", "nuc_fuel_leu", "nuc_fuel_heu", "nuc_coolchamber"]);
        ShowItems(item, "gear3", ["nuc_decon", "nuc_sprayerpack", "nuc_classd", "nuc_pblue", "nuc_fuel_leu"]);
        ShowItems(item, "rebalance1", ["nuc_plutonium", "nuc_heavywater", "nuc_cleaner", "nuc_cartridge", "nuc_part_bearing", "nuc_part_impeller", "nuc_zndtpa", "nuc_dosimeter"]);
        ShowItems(item, "rebalance2", ["nuc_wipes", "nuc_wastebag", "nuc_alphaprobe", "nuc_samplekit", "nuc_rtg", "nuc_fuel_mox", "nuc_wgu", "nuc_part_servo_broken"]);
        ShowItems(item, "rebalance3", ["nuc_d2ostill", "nuc_part_sensorhead", "nuc_part_sealant", "nuc_part_descaler", "nuc_fuel_thmox", "nuc_fuel_fumox", "nuc_blanket_bred"]);
        Try("clean-up gear", () => CleanUp(item, reactor));
        var trace = new List<string>();
        for (int i = 0; i < 12; i++)
        {
            trace.Add($"P{p.Power * 100:0.0} T{p.TAvg:0} SB{p.ShutdownBank:0.000} CB{p.ControlBank:0.00} SR{p.StartupRate:0.0} {(p.Automation ? "AUTO" : "man")} {(p.AutoRods ? "A" : "-")}{(p.TurbineTripped ? "off" : "on")}");
            Run(reactor, 10f, 0.6f);
        }
        log.WriteLine("    the 2 minutes: " + string.Join(" | ", trace));
        log.WriteLine("    hot canisters in water now: " + string.Join(", ", Item.ItemList.Where(i => i.Submarine == item.Submarine && i.GetComponent<NucFuel>() is { UnderWater: true })
            .Select(i => $"{i.Prefab.Identifier}#{i.ID} heat {i.GetComponent<NucFuel>().Heat:0.00} in {i.Container?.Prefab.Identifier.Value ?? "the open"} at {i.CurrentHull?.DisplayName.Value} water {i.CurrentHull?.WaterPercentage:0} %")) + ".");
        log.WriteLine($"    back in: {(p.ReactorTripped ? "tripped: " + p.TripCause : $"running at {p.Power * 100:0} %")}, turbine {(p.TurbineTripped ? "off (" + p.TurbineTripCause + ")" : "on")}, T-avg {p.TAvg:0} °C, AUTO {p.Automation}" +
            $" (rods {p.ShutdownBank:0.00}/{p.ControlBank:0.00}, canisters {p.Canisters}, burnup {p.Burnup:0.00}, xenon {p.XenonReactivity:0}, boron {p.Boron:0}, " +
            $"spare {p.SpareReactivity:0} pcm, throttle {p.Throttle:0.00}, load {p.GridLoad:0} kW, advice: {Alarms.Advice(reactor, p)})");
    }

    // Items in a row in front of the reactor; the two fuel canisters in the row are warm and hot, to show the glow.
    static void ShowItems(Item reactorItem, string name, string[] ids)
    {
        var shown = ids.Select((id, i) => new Item(ItemPrefab.Prefabs[id], reactorItem.WorldPosition + new Vector2(-360 + i * 90, -60), reactorItem.Submarine)).ToList();
        float heat = 0.3f;
        foreach (Item g in shown)
        {
            g.body?.SetTransform(g.SimPosition, 0f);
            g.body?.ResetDynamics();
            if (g.GetComponent<NucFuel>() is NucFuel f) { f.Heat = heat; heat = 0.9f; }
            g.UpdateSpriteStates(0f);
        }
        SavePicture(reactorItem, name);
        foreach (Item g in shown) { g.Remove(); }
    }

    // design/14 on the first player sub: spent fuel cooling and leaking, contamination on a person, the shower, the sprayer, the suit.
    static void CleanUp(Item reactorItem, NucReactor reactor)
    {
        Hull hull = reactorItem.CurrentHull!;
        Radiation.Contamination.Clear();
        var rod = new Item(ItemPrefab.Prefabs["nuc_fuel_leu"], reactorItem.WorldPosition + new Vector2(150, 0), reactorItem.Submarine);
        var fuel = rod.GetComponent<NucFuel>();
        fuel.Heat = 1f;
        for (int i = 0; i < 600; i++) { fuel.Update(1f / 60, null!); }
        log!.WriteLine($"    hot canister 10 s in air: heat {fuel.Heat:0.00} ({fuel.HeatState}), leaking {fuel.Leaking}, room contamination {Radiation.Contamination.GetValueOrDefault(hull) * 1000:0} uSv/h");
        var chamber = new Item(ItemPrefab.Prefabs["nuc_coolchamber"], reactorItem.WorldPosition + new Vector2(150, 0), reactorItem.Submarine);
        chamber.OwnInventory.TryPutItem(rod, null);
        for (int i = 0; i < 60 * 110; i++) { fuel.Update(1f / 60, null!); }
        chamber.GetComponent<NucCoolChamber>().Update(0.1f, null!);
        log.WriteLine($"    110 s in the cooling chamber: heat {fuel.Heat:0.00} ({fuel.HeatState}), shielded {fuel.Shielded}, chamber hot {chamber.GetComponent<NucCoolChamber>().Hot} safe {chamber.GetComponent<NucCoolChamber>().Safe}");
        chamber.Remove();
        rod.Remove();

        var person = Character.Create(CharacterPrefab.HumanSpeciesName, reactorItem.WorldPosition + new Vector2(-150, 0), "nuc",
            new CharacterInfo(CharacterPrefab.HumanSpeciesName), hasAi: false, spawnInitialItems: false);
        person.CurrentHull = Hull.FindHull(person.WorldPosition, hull) ?? hull;
        Radiation.Contamination.Clear();
        Radiation.Contamination[person.CurrentHull!] = 10f;
        for (int i = 0; i < 240; i++) { Radiation.Step(0.25f); }
        log.WriteLine($"    a minute in a 10 mSv/h room: carries {Radiation.Carried(person):0.00} mSv/h, room now {Radiation.Contamination.GetValueOrDefault(person.CurrentHull!):0.00}, dose {Radiation.Dose.GetValueOrDefault(person):0.00} mSv");

        var booth = new Item(ItemPrefab.Prefabs["nuc_decon"], person.WorldPosition, person.Submarine);
        var decon = booth.GetComponent<NucDecon>();
        decon.Update(0.1f, null!);
        log.WriteLine($"    decon booth: {decon.Under().Count()} inside, monitor {decon.Frisk} (2 = contaminated)");
        decon.Select(person);
        log.WriteLine($"    without soap: washing {decon.Washing}");
        booth.OwnInventory.TryPutItem(new Item(ItemPrefab.Prefabs["nuc_soapwater"], person.WorldPosition, person.Submarine), null);
        float before = Radiation.Carried(person);
        decon.Select(person);
        for (int i = 0; i < 60 * 9; i++) { decon.Update(1f / 60, null!); }
        log.WriteLine($"    after a wash: carries {Radiation.Carried(person):0.000} (was {before:0.00}), monitor {decon.Frisk}, soap left {booth.OwnInventory.AllItems.First().Condition:0} %");
        booth.Remove();

        var pack = new Item(ItemPrefab.Prefabs["nuc_sprayerpack"], person.WorldPosition, person.Submarine);
        foreach (string id in new[] { "nuc_soapwater", "oxygentank", "nuc_soapwater" })
        {
            pack.OwnInventory.TryPutItem(new Item(ItemPrefab.Prefabs[id], person.WorldPosition, person.Submarine), null);
        }
        person.Inventory.TryPutItem(pack, person, new List<InvSlotType> { InvSlotType.Bag });
        var wand = new Item(ItemPrefab.Prefabs["nuc_sprayer"], person.WorldPosition, person.Submarine);
        person.Inventory.TryPutItem(wand, person, new List<InvSlotType> { InvSlotType.RightHand, InvSlotType.LeftHand });
        var sprayer = wand.GetComponent<NucSprayer>();
        var buddy = Character.Create(CharacterPrefab.HumanSpeciesName, person.WorldPosition + new Vector2(150, 0), "nuc2",
            new CharacterInfo(CharacterPrefab.HumanSpeciesName), hasAi: false, spawnInitialItems: false);
        buddy.CharacterHealth.ApplyAffliction(null, AfflictionPrefab.Prefabs["nuc_contaminated"].Instantiate(3f));
        Radiation.Contamination[person.CurrentHull!] = 10f;
        person.CursorPosition = person.Position + new Vector2(300, 0);
        for (int i = 0; i < 60 * 3; i++) { person.SetInput(InputType.Aim, false, true); sprayer.Use(1f / 60, person); }
        log.WriteLine($"    sprayer pack: worn {person.HasEquippedItem(pack)}, holds [{string.Join(" ", pack.OwnInventory.AllItems.Select(i => $"{i.Prefab.Identifier}={i.Condition:0}"))}] after 3 s; " +
            $"room 10 -> {Radiation.Contamination.GetValueOrDefault(person.CurrentHull!):0.00} mSv/h, buddy 3 -> {Radiation.Carried(buddy):0.00}");
        Try("pack picture", () => SaveCharacter(person, "sprayerpack_worn"));
        wand.Remove();
        pack.Remove();
        buddy.Remove();

        Try("metal fire", () => MetalFires(person, hull));

        var suit = new Item(ItemPrefab.Prefabs["nuc_hazmat"], person.WorldPosition, person.Submarine);
        person.Inventory.TryPutItem(suit, person, new List<InvSlotType> { InvSlotType.OuterClothes });
        float offAir = Radiation.SuitFactor(person);
        suit.OwnInventory.TryPutItem(new Item(ItemPrefab.Prefabs["nuc_oxygentank"], person.WorldPosition, person.Submarine), null);
        log.WriteLine($"    hazmat: worn {person.HasEquippedItem(suit)}, contamination factor {offAir} off air, {Radiation.SuitFactor(person)} with a tank");
        Try("wearing picture", () => SaveCharacter(person, "hazmat_worn"));
        var geiger = new Item(ItemPrefab.Prefabs["nuc_geiger"], person.WorldPosition, person.Submarine);
        geiger.OwnInventory.TryPutItem(new Item(ItemPrefab.Prefabs["batterycell"], person.WorldPosition, person.Submarine), null);
        person.Inventory.TryPutItem(geiger, person, new List<InvSlotType> { InvSlotType.RightHand });
        geiger.GetComponent<NucGeiger>().Update(1f, null!);
        log.WriteLine($"    radiometer in hand: {geiger.GetComponent<NucGeiger>().MilliRoentgen:0.0} mR/h, over on range {NucGeiger.Ranges[geiger.GetComponent<NucGeiger>().Range].Name}: {geiger.GetComponent<NucGeiger>().Over}");
        Try("radiometer picture", () => SaveGui(geiger.GetComponent<NucGeiger>(), "radiometer", person));
        Try("heavy suit", () => HeavySuit(person));
        Try("design/42", () => Rebalance(reactorItem, reactor, person));
        Try("design/44", () => Kit44(reactorItem, reactor, person));
        Radiation.Contamination.Clear();
        person.Remove();
    }

    // design/43-44: a used canister jumps into held tongs and the rod slides out; without tongs it burns and drops; diesel in the
    // generator slot; the locker refills a suit's bottle; how fast sickness builds at the worst spot.
    static void Kit44(Item reactorItem, NucReactor reactor, Character person)
    {
        ShowItems(reactorItem, "kit44", ["nuc_tongs", "nuc_suitlocker", "nuc_oxygentank", "nuc_diesel", "nuc_spraybottle", "nuc_dustmask", "nuc_radioprotector"]);
        foreach (Item held in person.HeldItems.ToList()) { held.Drop(null); }
        var tongs = new Item(ItemPrefab.Prefabs["nuc_tongs"], person.WorldPosition, person.Submarine);
        person.Inventory.TryPutItem(tongs, person, new List<InvSlotType> { InvSlotType.RightHand });
        Item Used()
        {
            var can = new Item(ItemPrefab.Prefabs["nuc_fuel_leu"], person.WorldPosition, person.Submarine);
            can.GetComponent<NucFuel>().Irradiate(1f, 0.05f, 30f);
            person.Inventory.TryPutItem(can, person, new List<InvSlotType> { InvSlotType.Any });
            can.GetComponent<NucFuel>().Update(0.1f, null!);
            return can;
        }
        var first = Used();
        var jaws = tongs.GetComponent<NucTongs>();
        for (int i = 0; i < 10; i++) { jaws.Update(0.1f, null!); }
        log!.WriteLine($"    tongs held {person.HeldItems.Contains(tongs)}, fissioned {first.GetComponent<NucFuel>().Fissioned}, in the jaws {jaws.Held == first}, extend {jaws.Extend:0.00}, jaws at {tongs.GetComponent<ItemContainer>().ItemPos}");
        Try("tongs picture", () => SaveCharacter(person, "tongs_held"));
        first.Remove();
        tongs.Drop(null);
        float burn = person.CharacterHealth.GetAfflictionStrengthByType("burn".ToIdentifier());
        var second = Used();
        log.WriteLine($"    no tongs: still on them {second.ParentInventory == person.Inventory}, burn {burn:0.0} -> {person.CharacterHealth.GetAfflictionStrengthByType("burn".ToIdentifier()):0.0}");
        second.Remove();
        tongs.Remove();

        // design/54: fresh fuel stays in the pocket with empty tongs in hand; a core that never started leaves fuel clean;
        // active canisters don't stack; tongs dropped with a hot canister burn like a loose one.
        person.Inventory.TryPutItem(tongs = new Item(ItemPrefab.Prefabs["nuc_tongs"], person.WorldPosition, person.Submarine), person, new List<InvSlotType> { InvSlotType.RightHand });
        var fresh = new Item(ItemPrefab.Prefabs["nuc_fuel_leu"], person.WorldPosition, person.Submarine);
        person.Inventory.TryPutItem(fresh, person, new List<InvSlotType> { InvSlotType.Any });
        fresh.GetComponent<NucFuel>().Update(0.1f, null!);
        log.WriteLine($"    fresh canister with empty tongs in hand: still in the pocket {fresh.ParentInventory == person.Inventory}, in the jaws {tongs.GetComponent<NucTongs>().Held == fresh}");
        fresh.GetComponent<NucFuel>().Irradiate(0.0005f, 0f, 120f);
        log.WriteLine($"    2 min in a core that never started: activity {fresh.GetComponent<NucFuel>().Activity:0.000000}, used {fresh.GetComponent<NucFuel>().Fissioned}");
        var hot = Used();
        hot.Drop(null);
        var pile = new Item(ItemPrefab.Prefabs["nuc_fuel_leu"], person.WorldPosition, person.Submarine);
        person.Inventory.TryPutItem(pile, person, new List<InvSlotType> { InvSlotType.Any });
        int at = person.Inventory.FindIndex(pile);
        log.WriteLine($"    stacking in a pocket: fresh on fresh {person.Inventory.CanBePutInSlot(fresh, at)}, used on fresh {person.Inventory.CanBePutInSlot(hot, at)}");
        pile.Remove();
        fresh.Remove();
        tongs.Drop(null);
        tongs.GetComponent<NucTongs>().Held?.Remove();
        tongs.OwnInventory.TryPutItem(hot, null);
        Hull deck = Hull.FindHull(tongs.WorldPosition, person.CurrentHull) ?? person.CurrentHull!;
        Radiation.Contamination.Clear();
        MetalFire.Blazes.Clear();
        for (int i = 0; i < 60 * 10; i++) { hot.GetComponent<NucFuel>().Heat = 1f; hot.GetComponent<NucFuel>().Update(1f / 60, null!); }
        for (int i = 0; i < 60 * 2; i++) { MetalFire.Step(1f / 60); }
        log.WriteLine($"    tongs on the deck with a hot canister, 10 s: metal fires {MetalFire.Blazes.Count}, flames {deck.FireSources.Count}, room {Radiation.Contamination.GetValueOrDefault(deck):0.0} mSv/h");
        MetalFire.Blazes.Clear();
        foreach (FireSource fs in deck.FireSources.ToList()) { fs.Remove(); }
        hot.Remove();
        tongs.Remove();

        var diesel = new Item(ItemPrefab.Prefabs["nuc_diesel"], reactorItem.WorldPosition, reactorItem.Submarine);
        var oldTank = reactorItem.OwnInventory.GetItemAt(NucReactor.GeneratorSlot);
        oldTank?.Drop(null);
        bool fits = reactorItem.OwnInventory.TryPutItem(diesel, NucReactor.GeneratorSlot, false, false, null);
        var welding = new Item(ItemPrefab.Prefabs["weldingfueltank"], reactorItem.WorldPosition, reactorItem.Submarine);
        log.WriteLine($"    generator slot: diesel fits {fits}, welding fuel fits {reactorItem.OwnInventory.CanBePutInSlot(welding, NucReactor.GeneratorSlot + 1)}, tanks {reactor.GeneratorTanks.Count()}");
        var spareCan = new Item(ItemPrefab.Prefabs["nuc_diesel"], reactorItem.WorldPosition, reactorItem.Submarine);
        var spareRod = new Item(ItemPrefab.Prefabs["nuc_fuel_leu"], reactorItem.WorldPosition, reactorItem.Submarine);
        log.WriteLine($"    locked slots (generator level {reactor.GeneratorLevel}, hafnium {reactor.Hafnium}): 2nd diesel fits {reactorItem.OwnInventory.CanBePutInSlot(spareCan, NucReactor.GeneratorSlot + 1)}, " +
            $"4th canister fits {reactorItem.OwnInventory.CanBePutInSlot(spareRod, NucReactor.FuelSlots - 1)}");
        spareCan.Remove();
        spareRod.Remove();
        welding.Remove();

        var locker = new Item(ItemPrefab.Prefabs["nuc_suitlocker"], person.WorldPosition, person.Submarine);
        var suit = new Item(ItemPrefab.Prefabs["nuc_hazmat"], person.WorldPosition, person.Submarine);
        var bottle = new Item(ItemPrefab.Prefabs["nuc_oxygentank"], person.WorldPosition, person.Submarine) { Condition = 0f };
        bool bottleFits = suit.OwnInventory.TryPutItem(bottle, null);
        var green = new Item(ItemPrefab.Prefabs["oxygentank"], person.WorldPosition, person.Submarine);
        bool greenFits = suit.OwnInventory.CanBePut(green);
        locker.OwnInventory.TryPutItem(suit, null);
        for (int i = 0; i < 100; i++) { locker.GetComponent<NucSuitLocker>().Update(0.1f, null!); }
        log.WriteLine($"    locker: suit in {suit.ParentInventory == locker.OwnInventory}, yellow bottle fits {bottleFits}, green fits {greenFits}, bottle after 10 s {bottle.Condition:0}");
        green.Remove();
        locker.Remove();

        var victim = Character.Create(CharacterPrefab.HumanSpeciesName, person.WorldPosition, ToolBox.RandomSeed(8), new CharacterInfo(CharacterPrefab.HumanSpeciesName), isRemotePlayer: false, hasAi: true);
        string Sick() => $"{victim.CharacterHealth.GetAfflictionStrengthByIdentifier("radiationsickness".ToIdentifier()):0}";
        var marks = new List<string>();
        for (int s = 1; s <= 600; s++)
        {
            Radiation.Expose(victim, 100000f, 1f);
            if (s is 90 or 240 or 360 or 600) { marks.Add($"{s / 60f:0.0} min: {Sick()}"); }
        }
        log.WriteLine($"    bare at 1 m from a hot canister (100 Sv/h): sickness {string.Join(", ", marks)}");
        victim.Remove();
    }

    // design/42: a work order and its part, the cask's fissile limit, the RTG in a dock, the dosimeter, breathing a dirty room.
    static void Rebalance(Item reactorItem, NucReactor reactor, Character person)
    {
        reactor.Faults = "P1:D";
        string order = reactor.Identify("P1");
        var part = new Item(ItemPrefab.Prefabs["nuc_part_bearing"], person.WorldPosition, person.Submarine);
        bool held = person.Inventory.TryPutItem(part, person, new List<InvSlotType> { InvSlotType.Any });
        var job = NucPart.JobFor(person, "bearing");
        reactor.FitPart(person, "P1", true);
        log!.WriteLine($"    work order: {order}; part in pocket {held} ({part.GetComponent<NucPart>()?.Part}); job found {job?.Code}; after fitting: faults {reactor.Faults}, {reactor.TestSystem('P')}");
        reactor.Faults = "";

        var cask = new Item(ItemPrefab.Prefabs["nuc_cask"], person.WorldPosition + new Vector2(60, 0), person.Submarine);
        for (int i = 0; i < 2; i++) { cask.OwnInventory.TryPutItem(new Item(ItemPrefab.Prefabs["nuc_fuel_heu"], cask.WorldPosition, cask.Submarine), null); }
        float dose = Radiation.Dose.GetValueOrDefault(person);
        cask.OwnInventory.AllItems.First().GetComponent<NucFuel>().Update(0.1f, null!);
        log.WriteLine($"    cask with 2 HEU: fissile {NucFuel.Fissile(cask)} (limit {NucFuel.CaskLimit}), dose beside it {dose:0} -> {Radiation.Dose.GetValueOrDefault(person):0} mSv, " +
            $"canister heat {cask.OwnInventory.AllItems.First().GetComponent<NucFuel>().Heat:0.0}");
        foreach (Item i in cask.OwnInventory.AllItems.ToList()) { i.Remove(); }
        cask.Remove();

        var dock = new Item(ItemPrefab.Prefabs["chargingdock"], person.WorldPosition, person.Submarine);
        var powered = dock.GetComponent<Powered>();
        var input = dock.Connections.First(c => c.Name == "power_in");
        string Draw() => $"{powered.GetCurrentPowerConsumption(input):0} kW";
        string empty = Draw();
        for (int i = 0; i < 4; i++) { dock.OwnInventory.TryPutItem(new Item(ItemPrefab.Prefabs["nuc_rtg"], dock.WorldPosition, dock.Submarine), null); }
        log.WriteLine($"    charging dock draw: empty {empty}, with 4 RTG {Draw()}, gives {powered.GetConnectionPowerOut(input, 0, powered.MinMaxPowerOut(input), 0):0} kW");
        foreach (Item i in dock.OwnInventory.AllItems.ToList()) { i.Remove(); }
        dock.Remove();

        var badge = new Item(ItemPrefab.Prefabs["nuc_dosimeter"], person.WorldPosition, person.Submarine);
        person.Inventory.TryPutItem(badge, person, new List<InvSlotType> { InvSlotType.Any });
        var meter = badge.GetComponent<NucDosimeter>();
        meter.Update(0.1f, null!);
        Radiation.Dose[person] = Radiation.Dose.GetValueOrDefault(person) + 500f;
        meter.Update(0.1f, null!);
        log.WriteLine($"    dosimeter after 500 mSv more: reads {meter.Reading:0} mSv, condition {badge.Condition:0}");

        if (person.Inventory.GetItemInLimbSlot(InvSlotType.OuterClothes) is Item worn) { worn.Drop(null); }
        Radiation.Contamination[person.CurrentHull!] = 100f;
        Radiation.Alpha[person.CurrentHull!] = 5f;
        for (int i = 0; i < 240; i++) { Radiation.Step(0.25f); }
        string A(string id) => $"{person.CharacterHealth.GetAfflictionStrengthByIdentifier(id.ToIdentifier()):0.0}";
        log.WriteLine($"    a minute unmasked in a 100 mSv/h room with Pu dust: iodine {A("nuc_int_iodine")}, caesium {A("nuc_int_caesium")}, plutonium {A("nuc_int_plutonium")}, " +
            $"beta burn {person.CharacterHealth.GetAllAfflictions().Where(a => a.Prefab.Identifier == "nuc_betaburn").Sum(a => a.Strength):0.0}, fatigue {A("nuc_fatigue")}, dose {Radiation.Dose.GetValueOrDefault(person):0} mSv");
    }

    // The liquidator suit (design/22): protection off air and on air; gamma; dirt on the suit and heat building in a dirty
    // room; two washes; a bot putting a suit on.
    static void HeavySuit(Character person)
    {
        Radiation.Suit(person)?.Remove();
        var suit = new Item(ItemPrefab.Prefabs["nuc_hazmat_heavy"], person.WorldPosition, person.Submarine);
        person.Inventory.TryPutItem(suit, person, new List<InvSlotType> { InvSlotType.OuterClothes });
        float bare = Radiation.SuitFactor(person);
        log!.WriteLine($"    heavy suit: worn {person.HasEquippedItem(suit)}, factor {bare} off air");

        Radiation.Contamination[person.CurrentHull!] = 10f;
        float skin = Radiation.Carried(person);
        for (int i = 0; i < 240; i++) { Radiation.Step(0.25f); }
        log.WriteLine($"    a minute in a 10 mSv/h room: on the suit {Radiation.OnSuit(person):0.00}, skin {Radiation.Carried(person):0.000} (was {skin:0.000}), " +
            $"heat stress {person.CharacterHealth.GetAfflictionStrengthByIdentifier("nuc_heatstress".ToIdentifier()):0.0}");
        suit.OwnInventory.TryPutItem(new Item(ItemPrefab.Prefabs["nuc_oxygentank"], person.WorldPosition, person.Submarine), null);
        float dose = Radiation.Dose.GetValueOrDefault(person);
        Radiation.Expose(person, 1f, 3600f);
        log.WriteLine($"    with air: factor {Radiation.SuitFactor(person)}; 1 mSv of gamma gives {Radiation.Dose[person] - dose:0.00} mSv");
        Try("heavy wearing picture", () => SaveCharacter(person, "hazmat_heavy_worn"));

        Radiation.Contamination.Clear();
        var booth = new Item(ItemPrefab.Prefabs["nuc_decon"], person.WorldPosition, person.Submarine);
        booth.OwnInventory.TryPutItem(new Item(ItemPrefab.Prefabs["nuc_soapwater"], person.WorldPosition, person.Submarine), null);
        var decon = booth.GetComponent<NucDecon>();
        var washes = new List<string>();
        Radiation.Contamination[person.CurrentHull!] = 2f;
        for (int wash = 0; wash < 2; wash++)
        {
            if (wash == 1) { decon.Select(person); }  // the first wash starts by itself: a dirty suit walked in
            for (int i = 0; i < 60 * 9; i++) { decon.Update(1f / 60, null!); }
            washes.Add($"{Radiation.OnSuit(person):0.000} (monitor {decon.Frisk})");
        }
        log.WriteLine($"    decon: suit after the walk-in wash {washes[0]}, after a second {washes[1]}; floor 2 -> {Radiation.Contamination.GetValueOrDefault(person.CurrentHull!):0.00} mSv/h; " +
            $"soap {decon.WashesLeft} washes left, dirt in it {Radiation.SuitDirt.GetValueOrDefault(booth.OwnInventory.AllItems.First()):0.000}; " +
            $"heat stress {person.CharacterHealth.GetAfflictionStrengthByIdentifier("nuc_heatstress".ToIdentifier()):0.0}");
        booth.Remove();

        var bot = Character.Create(CharacterPrefab.HumanSpeciesName, person.WorldPosition, "nucbot",
            new CharacterInfo(CharacterPrefab.HumanSpeciesName), hasAi: true, spawnInitialItems: false);
        bot.CurrentHull = person.CurrentHull;
        bot.Inventory.TryPutItem(new Item(ItemPrefab.Prefabs["nuc_hazmat"], bot.WorldPosition, bot.Submarine), bot, CharacterInventory.AnySlot);
        Radiation.Contamination[person.CurrentHull!] = 30f;  // bots suit up over 20 mSv/h
        for (int i = 0; i < 4; i++) { Radiation.Step(0.25f); }
        log.WriteLine($"    bot in a 30 mSv/h room: is a bot {bot.IsBot}, put on {Radiation.Suit(bot)?.Prefab.Identifier.Value ?? "nothing"}");
        bot.Remove();
    }

    // A hot canister left in the open catches fire; an ordinary extinguisher only knocks it down; Class D powder puts it out.
    static void MetalFires(Character person, Hull hull)
    {
        Radiation.Contamination.Clear();
        MetalFire.Blazes.Clear();
        var rod = new Item(ItemPrefab.Prefabs["nuc_fuel_leu"], person.WorldPosition + new Vector2(250, 0), person.Submarine);
        var fuel = rod.GetComponent<NucFuel>();
        for (int i = 0; i < 60 * 16; i++) { fuel.Heat = 1f; fuel.Update(1f / 60, null!); }
        for (int i = 0; i < 60 * 2; i++) { MetalFire.Step(1f / 60); }
        log!.WriteLine($"    loose canister at full heat for 16 s (5 s grace): {MetalFire.Blazes.Count} metal fire(s), {hull.FireSources.Count} flames, fuel {MetalFire.Blazes.FirstOrDefault()?.Fuel:0.00}");
        rod.Remove();

        foreach (FireSource fs in hull.FireSources.ToList()) { fs.Remove(); }
        for (int i = 0; i < 60 * 5; i++) { MetalFire.Step(1f / 60); }
        log.WriteLine($"    flames removed like an extinguisher would: {hull.FireSources.Count} flames again 5 s later");

        var classD = new Item(ItemPrefab.Prefabs["nuc_classd"], person.WorldPosition, person.Submarine);
        person.Inventory.TryPutItem(classD, person, new List<InvSlotType> { InvSlotType.RightHand, InvSlotType.LeftHand });
        var powder = classD.GetComponent<NucPowder>();
        person.CursorPosition = person.Position + new Vector2(250, 0);
        float seconds = 0f;
        while (MetalFire.Blazes.Count > 0 && seconds < 20f)
        {
            person.SetInput(InputType.Aim, false, true);
            powder.Use(1f / 60, person);
            MetalFire.Step(1f / 60);
            seconds += 1f / 60;
        }
        log.WriteLine($"    class D powder: metal fires out after {seconds:0.0} s ({MetalFire.Blazes.Count} left), extinguisher at {classD.Condition:0} %");
        classD.Remove();
        foreach (FireSource fs in hull.FireSources.ToList()) { fs.Remove(); }

        // Hot fuel dropped in a flooded room: a few seconds of fizz, then a steam explosion and a metal fire.
        float water = hull.WaterVolume;
        hull.WaterVolume = hull.Volume;
        var surface = AccessTools.Field(typeof(Hull), "surface");
        surface.SetValue(hull, (float)hull.Rect.Y);  // the water's top only moves when the hull updates, which it doesn't at the menu
        var wet = new Item(ItemPrefab.Prefabs["nuc_fuel_mox"], person.WorldPosition + new Vector2(250, 0), person.Submarine);
        var wetFuel = wet.GetComponent<NucFuel>();
        float before = Radiation.Contamination.GetValueOrDefault(hull);
        bool warned = false;
        ((System.Collections.IDictionary)AccessTools.Field(typeof(NucFuel), "wetChecks").GetValue(null)!).Clear();  // the check waits a real second
        for (int i = 0; i < 60 * 4; i++) { wetFuel.Heat = Math.Max(wetFuel.Heat, 0.9f); warned |= NucFuel.WetIn(person.Submarine); wetFuel.Update(1f / 60, null!); }
        log.WriteLine($"    hot MOX under water 4 s: warned {warned}, room {before:0} -> {Radiation.Contamination.GetValueOrDefault(hull):0} mSv/h, alpha {Radiation.Alpha.GetValueOrDefault(hull):0.0}, " +
            $"metal fires {MetalFire.Blazes.Count}, canister heat now {wetFuel.Heat:0.00}");
        wet.Remove();
        hull.WaterVolume = water;
        surface.SetValue(hull, hull.Rect.Y - hull.Rect.Height + water / hull.Rect.Width);
        ((System.Collections.IDictionary)AccessTools.Field(typeof(NucFuel), "wetChecks").GetValue(null)!).Clear();  // the menu's clock stands still
        MetalFire.Blazes.Clear();
        foreach (FireSource fs in hull.FireSources.ToList()) { fs.Remove(); }
    }

    static void SaveCharacter(Character person, string name)
    {
        Camera cam = GameMain.GameScreen.Cam;
        for (int i = 0; i < 90; i++)
        {
            person.AnimController.UpdateAnimations(1f / 60);
            GameMain.World.Step(1f / 60);
            person.AnimController.UpdateRagdoll(1f / 60, cam);
        }
        Matrix transform = Matrix.CreateTranslation(-person.WorldPosition.X + 200, person.WorldPosition.Y + 160, 0) * Matrix.CreateScale(1.5f);
        Render(name, 600, 480, batch =>
        {
            batch.Begin(SpriteSortMode.BackToFront, BlendState.NonPremultiplied, null, null, null, null, transform);
            person.Draw(batch, cam);
        });
    }

    static void SaveGui(ItemComponent component, string name, Character holder)
    {
        component.UpdateHUDComponentSpecific(holder, 0.5f, GameMain.GameScreen.Cam);
        component.GuiFrame.UpdateManually(0.016f, alsoChildren: true);
        Render(name, GameMain.GraphicsWidth, GameMain.GraphicsHeight, batch =>
        {
            batch.Begin(SpriteSortMode.Deferred, samplerState: SamplerState.LinearClamp, rasterizerState: GameMain.ScissorTestEnable);
            component.GuiFrame.DrawManually(batch, alsoChildren: true);
        });
    }

    static void Run(NucReactor reactor, float seconds, float loadFraction)
    {
        var load = AccessTools.Property(typeof(ReactorBase), nameof(ReactorBase.Load));
        for (float t = 0; t < seconds; t += 1f / 60)
        {
            load.SetValue(reactor, reactor.MaxPowerOutput * loadFraction);
            reactor.Update(1f / 60, null!);
            if ((int)(t * 60) % 30 == 0) { reactor.RefreshConsole(0.5f); }
        }
    }

    static void Try(string what, Action action)
    {
        try { action(); }
        catch (Exception e) { log!.WriteLine($"    {what} failed: {e}"); }
    }

    // Spike 4: how long one field update takes, and what the rooms near the reactor get at full power.
    static string Field(Item item)
    {
        Radiation.ComputeField();
        var rooms = Radiation.HullRates.Where(h => h.Key.Submarine == item.Submarine).Select(h => h.Value * 1000f).OrderByDescending(r => r).ToList();
        return $"{Radiation.LastComputeMs:0.00} ms for {Radiation.HullRates.Count} rooms; top rooms {string.Join(", ", rooms.Take(4).Select(r => r.ToString("0.0")))} µSv/h";
    }

    // 9 x 5 m around the reactor, drawn the way the sub editor saves its preview image.
    // Wires are left out: drawing them needs a camera, and the main menu has none.
    static void SavePicture(Item item, string name)
    {
        foreach (Item i in Item.ItemList) { if (i.GetComponent<Wire>() is Wire wire) { wire.Hidden = true; } }
        item.UpdateSpriteStates(0f);
        Matrix transform = Matrix.CreateTranslation(-item.WorldPosition.X + 450, item.WorldPosition.Y + 250, 0);
        Render(name, 900, 500, batch =>
        {
            batch.Begin(SpriteSortMode.BackToFront, BlendState.NonPremultiplied, null, null, null, null, transform);
            Submarine.DrawBack(batch);
            Submarine.Draw(batch);
            Submarine.DrawFront(batch);
            Submarine.DrawDamageable(batch, null);
        });
    }

    // design/52: each book open at its contents and at a spread in the middle.
    static void SaveBooks(Item reactorItem)
    {
        foreach (string id in new[] { "nuc_handbook", "nuc_book_repair", "nuc_book_decon", "nuc_book_medicine", "nuc_book_crew" })
        {
            var book = new Item(ItemPrefab.Prefabs[id], reactorItem.WorldPosition, reactorItem.Submarine).GetComponent<NucHandbook>();
            // The short books with doodles, blood and burns on their pages: every spread. The rest: the front and one in the middle.
            int count = 0;
            for (int spread = 0; spread < 40; spread++)
            {
                bool every = book.Book is "repair" or "medicine" or "crew";
                if (!every && spread > 1 || spread > 0 && spread * 2 >= count) { break; }
                int at = !every && spread == 1 ? count / 4 : spread;
                Render($"book_{book.Book}_{(every ? spread.ToString("00") : spread == 0 ? "front" : "middle")}", GameMain.GraphicsWidth, GameMain.GraphicsHeight, batch =>
                {
                    batch.Begin(SpriteSortMode.Deferred, samplerState: SamplerState.LinearClamp, rasterizerState: GameMain.ScissorTestEnable);
                    count = book.DrawForTest(batch, at);
                });
            }
            log!.WriteLine($"    book {id}: {book.Book}, {count} pages");
            book.Item.Remove();
        }
    }

    // The PDA in the reactor's sub with a battery in it; one picture per app.
    static void SavePda(Item reactorItem)
    {
        var pdaItem = new Item(ItemPrefab.Prefabs["nuc_pda"], reactorItem.WorldPosition, reactorItem.Submarine);
        var battery = new Item(ItemPrefab.Prefabs["batterycell"], reactorItem.WorldPosition, reactorItem.Submarine);
        pdaItem.OwnInventory.TryPutItem(battery, null);
        var pda = pdaItem.GetComponent<NucPda>();
        pda.ShowApp(0);
        pda.Refresh(null);
        pda.GuiFrame.UpdateManually(0.016f, alsoChildren: true);
        Render("pda_nochip", GameMain.GraphicsWidth, GameMain.GraphicsHeight, batch =>
        {
            batch.Begin(SpriteSortMode.Deferred, samplerState: SamplerState.LinearClamp, rasterizerState: GameMain.ScissorTestEnable);
            pda.GuiFrame.DrawManually(batch, alsoChildren: true);
        });
        log!.WriteLine($"    PDA without a chip: linked to {pda.Linked?.Item.Name ?? "nothing"}");
        pdaItem.OwnInventory.TryPutItem(new Item(ItemPrefab.Prefabs["nuc_pdachip"], reactorItem.WorldPosition, reactorItem.Submarine), 1, false, false, null);
        log!.WriteLine($"    PDA: chip {pda.HasChip}, power {pda.HasPower}, battery {pda.BatteryLeft * 100:0} %, linked to {pda.Linked?.Item.Name ?? "nothing"}, " +
            $"log has {pda.Linked?.EventLog.Count ?? 0} lines, the last ones: {string.Join(" | ", pda.Linked?.EventLog.TakeLast(12) ?? [])}");
        string[] names = ["plant", "diag", "alarms", "dose", "map"];
        for (int i = 0; i < names.Length; i++)
        {
            pda.ShowApp(i);
            pda.Refresh(null);
            pda.GuiFrame.UpdateManually(0.016f, alsoChildren: true);
            pda.GuiFrame.UpdateManually(0.016f, alsoChildren: true);
            Render("pda_" + names[i], GameMain.GraphicsWidth, GameMain.GraphicsHeight, batch =>
            {
                batch.Begin(SpriteSortMode.Deferred, samplerState: SamplerState.LinearClamp, rasterizerState: GameMain.ScissorTestEnable);
                pda.GuiFrame.DrawManually(batch, alsoChildren: true);
            });
        }
        pdaItem.Remove();
    }

    static void SaveConsole(NucReactor reactor, string name)
    {
        reactor.RefreshConsole();
        reactor.GuiFrame.UpdateManually(0.016f, alsoChildren: true);
        // In play the container's own HUD update hangs its slots under the console; do that here too.
        var container = reactor.Item.GetComponent<ItemContainer>();
        if (container.Inventory.RectTransform is RectTransform slots && reactor.FullMode)
        {
            Traverse.Create(container).Field("guiCustomComponent").GetValue<GUIComponent>().RectTransform.Parent = slots;
            container.Inventory.CreateSlots();
        }
        Rectangle frame = reactor.GuiFrame.Rect;
        Render(name, GameMain.GraphicsWidth, GameMain.GraphicsHeight, batch =>
        {
            batch.Begin(SpriteSortMode.Deferred, samplerState: SamplerState.LinearClamp, rasterizerState: GameMain.ScissorTestEnable);
            reactor.GuiFrame.DrawManually(batch, alsoChildren: true);
        });
        log!.WriteLine($"    {name}.png: frame {frame.Width} x {frame.Height} on a {GameMain.GraphicsWidth} x {GameMain.GraphicsHeight} screen");
    }

    // A failed draw must still reset the render target, or the game crashes on the next frame.
    static void Render(string name, int width, int height, Action<SpriteBatch> draw)
    {
        GraphicsDevice device = GameMain.Instance.GraphicsDevice;
        using var target = new RenderTarget2D(device, width, height, false, SurfaceFormat.Color, DepthFormat.None);
        using var batch = new SpriteBatch(device);
        device.SetRenderTarget(target);
        device.Clear(new Color(8, 13, 19));
        try { draw(batch); }
        finally
        {
            batch.End();
            device.SetRenderTarget(null);
            GameMain.Instance.ResetViewPort();
        }
        using var file = File.Create(Path.Combine(OutDir, name + ".png"));
        target.SaveAsPng(file, width, height);
    }
}
