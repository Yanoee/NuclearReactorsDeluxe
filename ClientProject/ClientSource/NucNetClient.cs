using Barotrauma;

namespace NuclearReactorsDeluxe;

// The client's half of design/15: send what the player did, take the server's plant and world.
public static partial class Net
{
    public static int PlantMessages, WorldMessages, FxMessages;  // counted for the multiplayer self-test

    static partial void InitSide()
    {
        Game.RegisterHandler<NucHeader, PlantMsg>(NucHeader.Plant, msg =>
        {
            if (!InRound) { return; }
            PlantMessages++;
            if (Entity.FindEntityByID(msg.Item) is Item item && item.GetComponent<NucReactor>() is NucReactor reactor) { reactor.Read(msg); }
        });
        Game.RegisterHandler<NucHeader, WorldMsg>(NucHeader.World, ReadWorld);
        Game.RegisterHandler<NucHeader, FxMsg>(NucHeader.Fx, msg =>
        {
            if (!InRound) { return; }
            FxMessages++;
            if (Entity.FindEntityByID(msg.Item) is not Item item) { return; }
            foreach (var fx in item.Components.OfType<INucFx>()) { fx.Fx(msg.Kind); }
        });
        Game.RegisterHandler<NucHeader, TestMsg>(NucHeader.Test, msg => AutoTest.ServerSaid(msg.Text));
        Game.RegisterHandler<NucHeader, NoteMsg>(NucHeader.Note, msg =>
        {
            if (InRound && Character.Controlled?.ID == msg.Character) { GUI.AddMessage(msg.Text, msg.Bad ? GUIStyle.Orange : GUIStyle.Green); }
        });
    }

    static partial void SendAct(Item item, byte action, float value)
    {
        if (IsClient) { Game.Send(NucHeader.Act, new ActMsg(item.ID, action, value)); }
    }

    public static void SendTest(string text) => Game.Send(NucHeader.Test, new TestMsg(text));

    static void ReadWorld(WorldMsg m)
    {
        if (!InRound) { return; }
        WorldMessages++;
        Radiation.Contamination.Clear();
        for (int i = 0; i < m.Hulls.Length; i++)
        {
            if (Entity.FindEntityByID(m.Hulls[i]) is Hull hull) { Radiation.Contamination[hull] = m.Dirt[i]; }
        }
        Radiation.Alpha.Clear();
        for (int i = 0; i < m.AlphaHulls.Length; i++)
        {
            if (Entity.FindEntityByID(m.AlphaHulls[i]) is Hull hull) { Radiation.Alpha[hull] = m.Alpha[i]; }
        }
        for (int i = 0; i < m.Fuels.Length; i++)
        {
            if (Entity.FindEntityByID(m.Fuels[i]) is Item item && item.GetComponent<NucFuel>() is NucFuel fuel)
            {
                fuel.Heat = m.Heat[i];
                fuel.Activity = m.Activity[i];
                fuel.Xenon = m.FuelXenon[i];
                fuel.Iodine = m.FuelIodine[i];
            }
        }
        Radiation.Dose.Clear();
        for (int i = 0; i < m.People.Length; i++)
        {
            if (Entity.FindEntityByID(m.People[i]) is Character c) { Radiation.Dose[c] = m.Dose[i]; }
        }
        Radiation.SuitDirt.Clear();
        for (int i = 0; i < m.Suits.Length; i++)
        {
            if (Entity.FindEntityByID(m.Suits[i]) is Item suit) { Radiation.SuitDirt[suit] = m.SuitDirt[i]; }
        }
        MetalFire.Blazes.Clear();
        for (int i = 0; i < m.FireHulls.Length; i++)
        {
            if (Entity.FindEntityByID(m.FireHulls[i]) is Hull hull) { MetalFire.Blazes.Add(new MetalFire.Blaze(hull, m.FireSpots[i], m.FireFuel[i])); }
        }
        for (int i = 0; i < m.Dosimeters.Length; i++)
        {
            if (Entity.FindEntityByID(m.Dosimeters[i]) is Item item && item.GetComponent<NucDosimeter>() is NucDosimeter dosi)
            {
                dosi.SyncReading(m.DosimeterReading[i]);
            }
        }
    }
}
