using Barotrauma;
using Barotrauma.Plugins;

namespace NuclearReactorsDeluxe;

public partial class Plugin
{
    public partial void InitProjectSpecific()
    {
        var hooks = PluginServiceProvider.GetService<ISimpleHookService>();
        hooks.RegisterHook<PluginRoundStartedDelegate>(_ => { NucPart.ResetGame(); NavBridge.Reset(); NucHandbook.ResetOpen(); });
        hooks.RegisterHook<PluginOnPreUpdateDelegate>(AutoTest.Update);
        hooks.RegisterHook<PluginOnPreUpdateDelegate>(ShipAlarms.Update);
        hooks.RegisterHook<PluginOnPreUpdateDelegate>(MachineNoise.Update);
        hooks.RegisterHook<PluginHandleEscapeKeyDelegate>(NucHandbook.CloseOnEscape);
        hooks.RegisterHook<PluginHandleEscapeKeyDelegate>(NavBridge.CloseOnEscape);
        hooks.RegisterHook<PluginHandleEscapeKeyDelegate>(NucReactor.CloseFlangeOnEscape);
    }

    partial void DisposeProjectSpecific()
    {
        ShipAlarms.DisposeAll();
        MachineNoise.DisposeAll();
        RadDust.DisposeResources();
        NucReactor.DisposeClientResources();
        NucTongs.DisposeKit();
        NucSprayer.DisposeIcon();
        StoreReactorTab.DisposeResources();
        NucHandbook.DisposeResources();
        NucPart.ResetGame();
        NavBridge.Reset();
    }
}

// Vanilla's "more than one fuel rod is dangerous" hint is wrong for our core, where two or three canisters are normal.
[HarmonyLib.HarmonyPatch(typeof(HintManager), "DisplayHint")]
static class NoExtraRodsHint
{
    static bool Prefix(Identifier hintIdentifier) => hintIdentifier != "onisinteracting.reactorwithextrarods";
}
