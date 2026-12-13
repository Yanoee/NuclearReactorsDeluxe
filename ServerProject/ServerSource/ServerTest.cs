using Barotrauma;
using Barotrauma.Networking;
using Microsoft.Xna.Framework;

namespace NuclearReactorsDeluxe;

// The server's side of the multiplayer self-test (test-in-game.ps1 -Multiplayer). The test client asks, the server
// sets things up or says what it sees, so the client can compare that with what reached it.
public static class ServerTest
{
    public static void Run(string text, Client client)
    {
        var reactor = Item.ItemList.Select(i => i.GetComponent<NucReactor>()).FirstOrDefault(r => r is { FullMode: true });
        if (reactor == null || client.Character is not Character me)
        {
            Reply(client, $"{text}: no full-mode reactor or no character");
            return;
        }
        Item item = reactor.Item;
        Hull? hull = item.CurrentHull;
        if (text == "setup" && hull != null)
        {
            me.TeleportTo(item.WorldPosition + new Vector2(-150, 0));
            Radiation.Contamination[hull] = 5f;
            MetalFire.Start(hull, item.WorldPosition + new Vector2(200, 0), 0.5f);
            Net.Fx(item, (byte)NucReactor.Show.GenCrank);
        }
        if (text == "near") { me.TeleportTo(item.WorldPosition); }
        var p = reactor.Plant;
        Reply(client, $"{text}: reactor #{item.ID} power {reactor.PowerOn}, flow {p?.FlowValve:0.00}, tripped {p?.ReactorTripped}, " +
            $"room dirt {(hull != null ? Radiation.Contamination.GetValueOrDefault(hull) : 0):0.0}, blazes {MetalFire.Blazes.Count}, " +
            $"fires {hull?.FireSources.Count}, log {reactor.EventLog.Count}, last user {reactor.LastUser?.Name}, " +
            $"general alarm {reactor.GeneralAlarm}");
    }

    static void Reply(Client client, string text) => Net.Game.SendToClient(client, NucHeader.Test, new TestMsg(text));
}
