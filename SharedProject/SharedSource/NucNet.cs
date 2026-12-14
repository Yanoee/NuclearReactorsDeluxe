using Barotrauma;
using Barotrauma.Networking;
using Barotrauma.Plugins;
using Microsoft.Xna.Framework;

namespace NuclearReactorsDeluxe;

// Multiplayer (design/15). The server runs everything that changes the game: the plant, radiation, contamination, fires.
// Clients send what their player did (Act) and get the state back: each reactor's plant about once a second, and one
// "world" message with room contamination, canister heat, doses and metal fires. Sounds and pictures go out as Fx.
// In singleplayer there's no network: Act and Fx just run here.
public enum NucHeader { Plant, World, Act, Fx, Test, Note }

[NetworkSerialize]
public readonly record struct NoteMsg(ushort Character, string Text, bool Bad) : INetSerializableStruct;

[NetworkSerialize]
public readonly record struct PlantMsg(ushort Item, string State, bool FullMode, bool Wrecked, bool LimpMode, bool Generator, bool CircleWilliam,
    bool Armed, float Countdown, string Faults, bool AutoTemp, bool PowerOn, bool Stopping, int LogTotal, string[] LogTail, bool ShipPower, bool GeneralAlarm, string TestLocks, bool ManualOverride) : INetSerializableStruct;

[NetworkSerialize]
public readonly record struct WorldMsg(ushort[] Hulls, float[] Dirt, ushort[] AlphaHulls, float[] Alpha, ushort[] Fuels, float[] Heat, float[] Activity, float[] FuelXenon, float[] FuelIodine,
    ushort[] People, float[] Dose, ushort[] FireHulls, Vector2[] FireSpots, float[] FireFuel, ushort[] Suits, float[] SuitDirt, ushort[] Dosimeters, float[] DosimeterReading) : INetSerializableStruct;

[NetworkSerialize]
public readonly record struct ActMsg(ushort Item, byte Action, float Value) : INetSerializableStruct;

[NetworkSerialize]
public readonly record struct FxMsg(ushort Item, byte Kind) : INetSerializableStruct;

[NetworkSerialize]
public readonly record struct TestMsg(string Text) : INetSerializableStruct;

// A component players can operate: the server runs Act for whoever asked.
public interface INucActor
{
    void Act(Character who, byte action, float value);
}

// A component with sounds or pictures everyone should get.
public interface INucFx
{
    void Fx(byte kind);
}

public static partial class Net
{
    public static readonly IGameNetwork Game = PluginServiceProvider.GetService<IGameNetwork>();
    public static bool IsClient => GameMain.NetworkMember is { IsClient: true };
    public static bool IsServer => GameMain.NetworkMember is { IsServer: true };
    public static bool Authority => !IsClient;

    // A live round we can walk the lists of. Between rounds the game loads the next level on another thread.
#if CLIENT
    public static bool InRound => GameMain.GameSession?.IsRunning == true && Screen.Selected == GameMain.GameScreen;
#else
    public static bool InRound => GameMain.GameSession?.IsRunning == true;
#endif

    public static void Init()
    {
        Game.RegisterNetworkHeaders<NucHeader>();
        InitSide();
    }

    static partial void InitSide();

    // The player at this screen did something. A client also does it here at once so the console answers straight away;
    // the server's next plant message corrects anything it decided differently.
    public static void Act(Item item, byte action, float value = 0f)
    {
        if (item.Components.OfType<INucActor>().FirstOrDefault() is not INucActor actor || Character.Controlled is not Character me) { return; }
        actor.Act(me, action, value);
        SendAct(item, action, value);
    }

    static partial void SendAct(Item item, byte action, float value);

    // Server and singleplayer: play it for everyone.
    public static void Fx(Item item, byte kind)
    {
        if (IsClient) { return; }
        foreach (var fx in item.Components.OfType<INucFx>()) { fx.Fx(kind); }
        Broadcast(item, kind);
    }

    static partial void Broadcast(Item item, byte kind);

    public static void SendNote(Character? who, string text, bool bad = false)
    {
        if (who == null || IsClient) { return; }
        BroadcastNote(who.ID, text, bad);
    }

    static partial void BroadcastNote(ushort characterId, string text, bool bad);

    // Whoever asks must be alive, awake and next to it (or carrying it).
    public static bool CanReach(Character? who, Item item) =>
        who is { IsDead: false, IsIncapacitated: false } &&
        (item.GetRootInventoryOwner() == who || Vector2.Distance(who.WorldPosition, item.WorldPosition) < 600f);
}
