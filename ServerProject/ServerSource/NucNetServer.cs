using Barotrauma;
using Barotrauma.Items.Components;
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
#if DEBUG
        Game.RegisterHandler<NucHeader, TestMsg>(NucHeader.Test, (msg, client) => ServerTest.Run(msg.Text, client));
#endif
        PluginServiceProvider.GetService<ISimpleHookService>().RegisterHook<PluginOnPostUpdateDelegate>(Update);
    }

    static void OnAct(ActMsg msg, Client client)
    {
        if (!Net.InRound || client.Character is not { IsDead: false, IsIncapacitated: false } who) { return; }
        if (Entity.FindEntityByID(msg.Item) is not Item item) { return; }
        bool byRadio = NucReactor.Remote(msg.Action) && item.GetComponent<NucReactor>() is NucReactor r && NucPda.CarriedLink(who) == r;
        bool fromBridge = NucReactor.FromBridge(msg.Action) && NucReactor.IsCaptain(who) &&
            who.SelectedItem?.GetComponent<Steering>() is { } helm && helm.Item.Submarine == item.Submarine;
        if (!CanReach(who, item) && !byRadio && !fromBridge) { return; }
        foreach (var actor in item.Components.OfType<INucActor>()) { actor.Act(who, msg.Action, msg.Value); }
    }

    static partial void Broadcast(Item item, byte kind) => Game.Broadcast(NucHeader.Fx, new FxMsg(item.ID, kind));

    static partial void BroadcastNote(ushort characterId, string text, bool bad) => Game.Broadcast(NucHeader.Note, new NoteMsg(characterId, text, bad));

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
        var alpha = Radiation.Alpha.Where(a => !a.Key.Removed).ToList();
        var fuels = Item.ItemList.Select(i => i.GetComponent<NucFuel>()).OfType<NucFuel>().ToList();
        var doses = Radiation.Dose.Where(d => !d.Key.Removed).ToList();
        var fires = MetalFire.Blazes.Where(b => !b.Hull.Removed).ToList();
        var suits = Radiation.SuitDirt.Where(d => !d.Key.Removed).ToList();
        var dosimeters = Item.ItemList.Select(i => i.GetComponent<NucDosimeter>()).OfType<NucDosimeter>().ToList();
        return new WorldMsg(
            dirt.Select(d => d.Key.ID).ToArray(), dirt.Select(d => d.Value).ToArray(),
            alpha.Select(a => a.Key.ID).ToArray(), alpha.Select(a => a.Value).ToArray(),
            fuels.Select(f => f.Item.ID).ToArray(), fuels.Select(f => f.Heat).ToArray(), fuels.Select(f => f.Activity).ToArray(),
            fuels.Select(f => f.Xenon).ToArray(), fuels.Select(f => f.Iodine).ToArray(),
            doses.Select(d => d.Key.ID).ToArray(), doses.Select(d => d.Value).ToArray(),
            fires.Select(b => b.Hull.ID).ToArray(), fires.Select(b => b.Offset).ToArray(), fires.Select(b => b.Fuel).ToArray(),
            suits.Select(d => d.Key.ID).ToArray(), suits.Select(d => d.Value).ToArray(),
            dosimeters.Select(d => d.Item.ID).ToArray(), dosimeters.Select(d => d.Reading).ToArray());
    }
}
