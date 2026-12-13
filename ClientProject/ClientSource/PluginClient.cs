using Barotrauma;
using Barotrauma.Plugins;

namespace NuclearReactorsDeluxe;

public partial class Plugin
{
    public partial void InitProjectSpecific()
    {
        PluginServiceProvider.GetService<ISimpleHookService>().RegisterHook<PluginOnPreUpdateDelegate>(AutoTest.Update);
        PluginServiceProvider.GetService<ISimpleHookService>().RegisterHook<PluginOnPreUpdateDelegate>(ShipAlarms.Update);
        PluginServiceProvider.GetService<ISimpleHookService>().RegisterHook<PluginOnPreUpdateDelegate>(MachineNoise.Update);
        PluginServiceProvider.GetService<ISimpleHookService>().RegisterHook<PluginHandleEscapeKeyDelegate>(NucHandbook.CloseOnEscape);
    }
}

// Vanilla's "more than one fuel rod is dangerous" hint is wrong for our core, where two or three canisters are normal.
[HarmonyLib.HarmonyPatch(typeof(HintManager), "DisplayHint")]
static class NoExtraRodsHint
{
    static bool Prefix(Identifier hintIdentifier) => hintIdentifier != "onisinteracting.reactorwithextrarods";
}
