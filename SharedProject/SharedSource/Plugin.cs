using System;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Plugins;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace NuclearReactorsDeluxe;

public partial class Plugin : IBarotraumaPlugin
{
    public static readonly IDebugConsole DebugConsole = PluginServiceProvider.GetService<IDebugConsole>();

    static readonly Action<string, Color?, bool>? RawConsoleMessage =
        AccessTools.Method(typeof(GameMain).Assembly.GetType("Barotrauma.DebugConsole"), "NewMessage", [typeof(string), typeof(Color?), typeof(bool)]) is { } m
            ? AccessTools.MethodDelegate<Action<string, Color?, bool>>(m)
            : null;

    static void LogRaw(string msg, Color color)
    {
        if (RawConsoleMessage != null) { RawConsoleMessage(msg, color, false); }
        else { DebugConsole.NewMessage(msg, color); }
    }

    public void Init()
    {
        PluginServiceProvider.GetService<IItemComponentRegistrar>().RegisterItemComponent<NucReactor>();
        PluginServiceProvider.GetService<IItemComponentRegistrar>().RegisterItemComponent<NucPda>();
        PluginServiceProvider.GetService<IItemComponentRegistrar>().RegisterItemComponent<NucFuel>();
        PluginServiceProvider.GetService<IItemComponentRegistrar>().RegisterItemComponent<NucRadMonitor>();
        PluginServiceProvider.GetService<IItemComponentRegistrar>().RegisterItemComponent<NucGeiger>();
        PluginServiceProvider.GetService<IItemComponentRegistrar>().RegisterItemComponent<NucDecon>();
        PluginServiceProvider.GetService<IItemComponentRegistrar>().RegisterItemComponent<NucSprayer>();
        PluginServiceProvider.GetService<IItemComponentRegistrar>().RegisterItemComponent<NucCoolChamber>();
        PluginServiceProvider.GetService<IItemComponentRegistrar>().RegisterItemComponent<NucPowder>();
        PluginServiceProvider.GetService<IItemComponentRegistrar>().RegisterItemComponent<NucHandbook>();
        PluginServiceProvider.GetService<IItemComponentRegistrar>().RegisterItemComponent<NucCleaner>();
        PluginServiceProvider.GetService<IItemComponentRegistrar>().RegisterItemComponent<NucPart>();
        PluginServiceProvider.GetService<IItemComponentRegistrar>().RegisterItemComponent<NucDosimeter>();
        PluginServiceProvider.GetService<IItemComponentRegistrar>().RegisterItemComponent<NucAlphaProbe>();
        PluginServiceProvider.GetService<IItemComponentRegistrar>().RegisterItemComponent<NucSampleKit>();
        PluginServiceProvider.GetService<IItemComponentRegistrar>().RegisterItemComponent<NucRtg>();
        PluginServiceProvider.GetService<IItemComponentRegistrar>().RegisterItemComponent<NucStill>();
        PluginServiceProvider.GetService<IItemComponentRegistrar>().RegisterItemComponent<NucTongs>();
        PluginServiceProvider.GetService<IItemComponentRegistrar>().RegisterItemComponent<NucSuitLocker>();
        PluginServiceProvider.GetService<IItemComponentRegistrar>().RegisterItemComponent<NucSprayBottle>();
        PluginServiceProvider.GetService<IItemComponentRegistrar>().RegisterItemComponent<NucWaste>();
        PluginServiceProvider.GetService<IHarmonyProvider>().PatchAll();
        var hooks = PluginServiceProvider.GetService<ISimpleHookService>();
        hooks.RegisterHook<PluginRoundStartedDelegate>(_ => { MetalFire.Clear(); Radiation.Forget(); PrintReactors(); });
        hooks.RegisterHook<PluginOnPreUpdateDelegate>(Radiation.Update);
        hooks.RegisterHook<PluginOnPreUpdateDelegate>(MetalFire.Update);
        Net.Init();
#if DEBUG
        // Helper commands for testing only: the release build has none in the F3 console.
        DebugConsole.RegisterCommand("nuc_reactors", "Lists every reactor in the round.", CommandFlags.None, _ => PrintReactors());
        DebugConsole.RegisterCommand("nuc_radiation", "nuc_radiation [strength multiplier]: shows the radiation per room. A number scales every reactor's radiation.",
            CommandFlags.None, Radiation.Command);
        TestBench.Register();
#endif
        InitProjectSpecific();
        PrintBanner();
    }

    static void PrintBanner()
    {
        string ver = ContentPackageManager.EnabledPackages.All
            .FirstOrDefault(p => p.Name.Equals("NuclearReactors Deluxe", StringComparison.OrdinalIgnoreCase))?.ModVersion ?? "1.0.0_b";
#if DEBUG
        string build = "‖color:#F5A524‖DEBUG‖color:end‖";
#else
        string build = "‖color:#3CCF7F‖RELEASE‖color:end‖";
#endif
#if CLIENT
        string side = "‖color:#5EC8FF‖CLIENT‖color:end‖";
#else
        string side = "‖color:#5EC8FF‖SERVER‖color:end‖";
#endif
        const string bar = "‖color:#3D6B5E‖============================================================‖color:end‖";
        LogRaw(bar, Color.White);
        LogRaw($"  ‖color:#F5B82E‖NuclearReactors Deluxe‖color:end‖  ‖color:#F3F8F6‖v{ver}‖color:end‖  [{build} | {side}]", Color.White);
        LogRaw("  ‖color:#9BB2A8‖Components:‖color:end‖ ‖color:#70D6AE‖21‖color:end‖  |  ‖color:#9BB2A8‖Harmony:‖color:end‖ ‖color:#70D6AE‖OK‖color:end‖  |  ‖color:#9BB2A8‖Net:‖color:end‖ ‖color:#70D6AE‖Ready‖color:end‖", Color.White);
#if DEBUG
        LogRaw("  ‖color:#88A499‖Dev commands: nuc_reactors, nuc_radiation, nuc_test‖color:end‖", Color.White);
#endif
        LogRaw(bar, Color.White);
    }

    public partial void InitProjectSpecific();
    partial void DisposeProjectSpecific();

    public void Dispose()
    {
        DisposeProjectSpecific();
#if DEBUG
        DebugConsole.DeregisterCommand("nuc_reactors");
        DebugConsole.DeregisterCommand("nuc_radiation");
        TestBench.Deregister();
#endif
    }

    public void OnContentLoaded() { }

    static void PrintReactors()
    {
        var order = OrderPrefab.Prefabs["operatereactor"];
        foreach (Item item in Item.ItemList.ToList())
        {
            if (item.GetComponent<Reactor>() is not Reactor r) { continue; }
            if (r is NucReactor check) { check.CheckMode(); }
            bool ours = r is NucReactor;
            bool orderOk = order.GetTargetItemComponent(item) == r;
            string sub = item.Submarine?.Info?.Name ?? "-";
            if (r is NucReactor nuc)
            {
                string mode = nuc.FullMode ? "‖color:#3CCF7F‖FULL‖color:end‖" : "‖color:#9BB2A8‖VANILLA‖color:end‖";
                string ord = orderOk ? "‖color:#70D6AE‖ok‖color:end‖" : "‖color:#F0564A‖MISSING‖color:end‖";
                var upgs = item.GetUpgrades().Select(u => $"{u.Identifier}:{u.Level}").ToList();
                string upgStr = upgs.Count > 0 ? string.Join(", ", upgs) : "none";
                LogRaw(
                    $"‖color:#F5B82E‖[NUC]‖color:end‖ ‖color:#5EC8FF‖{sub}‖color:end‖ ({item.Prefab.Identifier}) | {mode} | ‖color:#F3F8F6‖{r.MaxPowerOutput:0} kW‖color:end‖ | order {ord} | placed: {nuc.Placement} | upgrades: {upgStr}",
                    Color.White);
            }
            else
            {
                LogRaw(
                    $"‖color:#9BB2A8‖[NUC] {sub} ({item.Prefab.Identifier}) | vanilla | {r.MaxPowerOutput:0} kW‖color:end‖",
                    Color.Orange);
            }
        }
    }
}
