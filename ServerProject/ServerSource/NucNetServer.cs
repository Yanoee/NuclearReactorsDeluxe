using Barotrauma;
using Barotrauma.Networking;
using Barotrauma.Plugins;

namespace NuclearReactorsDeluxe;

// The server's half of design/15: run what players ask for, send the plant and the world back.
public static partial class Net
{
    static float tick, worldTimer;

    static partial void InitSide()
    {
        Game.RegisterHandler<NucHeader, ActMsg>(NucHeader.Act, OnAct);
        Game.RegisterHandler<NucHeader, TestMsg>(NucHeader.Test, (msg, client) => ServerTest.Run(msg.Text, client));
        PluginServiceProvider.GetService<ISimpleHookService>().RegisterHook<PluginOnPostUpdateDelegate>(Update);
    }

    static void OnAct(ActMsg msg, Client client)
    {
        if (Entity.FindEntityByID(msg.Item) is not Item item) { return; }
        bool byRadio = NucReactor.Remote(msg.Action) && item.GetComponent<NucReactor>() is NucReactor r && NucPda.CarriedLink(client.Character) == r;
        if (!CanReach(client.Character, item) && !byRadio) { return; }
        foreach (var actor in item.Components.OfType<INucActor>()) { actor.Act(client.Character!, msg.Action, msg.Value); }
    }

    static partial void Broadcast(Item item, byte kind) => Game.Broadcast(NucHeader.Fx, new FxMsg(item.ID, kind));

    static void Update(float deltaTime)
    {
        if (GameMain.Server == null || GameMain.GameSession is not { IsRunning: true }) { return; }
        tick += deltaTime;
        if (tick < 0.1f) { return; }
        float elapsed = tick;
        tick = 0f;

        foreach (Item i in Item.ItemList)
        {
            if (i.GetComponent<NucReactor>() is not { FullMode: true, Plant: not null } reactor) { continue; }
            reactor.SyncTimer -= elapsed;
            if (reactor.SyncTimer > 0f) { continue; }
            reactor.SyncTimer = 1f;
            Game.Broadcast(NucHeader.Plant, reactor.ToMsg());
        }

        if ((worldTimer -= elapsed) > 0f) { return; }
        worldTimer = 1f;
        Game.Broadcast(NucHeader.World, World());
    }

    public static WorldMsg World()
    {
        var dirt = Radiation.Contamination.Where(d => !d.Key.Removed).ToList();
        var fuels = Item.ItemList.Select(i => i.GetComponent<NucFuel>()).OfType<NucFuel>().ToList();
        var doses = Radiation.Dose.Where(d => !d.Key.Removed).ToList();
        var fires = MetalFire.Blazes.Where(b => !b.Hull.Removed).ToList();
        var suits = Radiation.SuitDirt.Where(d => !d.Key.Removed).ToList();
        return new WorldMsg(
            dirt.Select(d => d.Key.ID).ToArray(), dirt.Select(d => d.Value).ToArray(),
            fuels.Select(f => f.Item.ID).ToArray(), fuels.Select(f => f.Heat).ToArray(), fuels.Select(f => f.Activity).ToArray(),
            doses.Select(d => d.Key.ID).ToArray(), doses.Select(d => d.Value).ToArray(),
            fires.Select(b => b.Hull.ID).ToArray(), fires.Select(b => b.Offset).ToArray(), fires.Select(b => b.Fuel).ToArray(),
            suits.Select(d => d.Key.ID).ToArray(), suits.Select(d => d.Value).ToArray());
    }
}
