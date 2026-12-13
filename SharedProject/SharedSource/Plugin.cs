using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Plugins;
using Microsoft.Xna.Framework;

namespace NuclearReactorsDeluxe;

public partial class Plugin : IBarotraumaPlugin
{
    public static readonly IDebugConsole DebugConsole = PluginServiceProvider.GetService<IDebugConsole>();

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
            bool ours = r is NucReactor;
            bool orderOk = order.GetTargetItemComponent(item) == r;
            DebugConsole.NewMessage(
                $"[NUC] {item.Prefab.Identifier} in {item.Submarine?.Info?.Name ?? "-"}: {r.GetType().Name} \"{r.Name}\" order {(orderOk ? "ok" : "MISSING")}, " +
                $"max {r.MaxPowerOutput:0} kW, meltdown {r.MeltdownDelay:0}s, fire {r.FireDelay:0}s, fuel rate {r.FuelConsumptionRate}, temp {r.Temperature:0}, " +
                (r is NucReactor nuc ? $"{(nuc.FullMode ? "FULL" : "vanilla")} mode, placed {nuc.Placement}, upgrades {string.Join(" ", item.GetUpgrades().Select(u => $"{u.Identifier}:{u.Level}"))}" : "not ours"),
                ours ? Color.LightGreen : Color.Orange);
        }
    }
}
