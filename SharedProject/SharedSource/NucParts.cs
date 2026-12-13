using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NuclearReactorsDeluxe;

// A spare part for a work order (design/42). Held at the reactor and used, it goes in by hand (4 s, twice that for the wrong
// trade), then the fitter plays the job's mini-game. Done right the fault is fixed; done wrong the part is ruined. Either way a
// broken part comes out, for the deconstructor.
public partial class NucPart : ItemComponent
{
    [Serialize("", IsPropertySaveable.No)]
    public string Part { get; set; } = "";

    float fitting;
    double lastUse;
#pragma warning disable CS0649
    static NucPart? playing;  // the mini-game open on this screen (set by the client)
#pragma warning restore CS0649

    public NucPart(Item item, ContentXElement element) : base(item, element) { }

    public static (NucReactor Reactor, string Code)? JobFor(Character who, string part)
    {
        foreach (Item i in Item.ItemList)
        {
            if (i.GetComponent<NucReactor>() is not { FullMode: true } r || Vector2.Distance(i.WorldPosition, who.WorldPosition) > 450f) { continue; }
            var job = r.FaultList.FirstOrDefault(f => f.State == 'I' && NucReactor.Orders[f.Code].Part == part);
            if (job.Code != null) { return (r, job.Code); }
        }
        return null;
    }

    public static bool RightTrade(Character who, string code) => who.Info?.Job?.Prefab.Identifier == NucReactor.Orders[code].Trade.ToLowerInvariant();

    public override bool Use(float deltaTime, Character? character = null)
    {
        if (character == null || Part.Length == 0) { return false; }
        if (playing == this) { return true; }
        if (JobFor(character, Part) is not (NucReactor reactor, string code))
        {
            Progress(character, -1f);
            return false;
        }
        float needed = RightTrade(character, code) ? 4f : 8f;
        fitting = Timing.TotalTime - lastUse > 0.3 ? deltaTime : fitting + deltaTime;
        lastUse = Timing.TotalTime;
        Progress(character, fitting / needed);
        if (fitting < needed) { return true; }
        fitting = 0f;
        bool hint = RightTrade(character, code) && character.GetSkillLevel((code[0] == 'S' ? "electrical" : "mechanical").ToIdentifier()) >= 50f;
        if (character == Character.Controlled) { StartGame(reactor, code, hint); }
        return true;
    }

    partial void Progress(Character who, float done);
    partial void StartGame(NucReactor reactor, string code, bool hint);
}

public partial class NucReactor
{
    // Server: the fitter's part comes out of their hands either way; a ruined one leaves the fault open.
    public void FitPart(Character who, string code, bool ok)
    {
        var list = FaultList;
        int at = list.FindIndex(f => f.Code == code);
        string part = Orders.GetValueOrDefault(code).Part ?? "";
        if (at < 0 || list[at].State != 'I' || part.Length == 0 ||
            who.Inventory?.FindItem(i => i.GetComponent<NucPart>()?.Part == part, recursive: true) is not Item spare) { return; }
        Entity.Spawner?.AddItemToRemoveQueue(spare);
        if (ItemPrefab.FindByIdentifier($"nuc_part_{part}_broken".ToIdentifier()) is ItemPrefab broken) { Entity.Spawner?.AddItemToSpawnQueue(broken, who.Inventory); }
        string name = who.Name.ToUpperInvariant();
        if (!ok)
        {
            Log($"{code}: {PartNames[part]} RUINED BY {name}");
            Tell(who, "PART RUINED. FIT A NEW ONE");
            return;
        }
        list[at] = (code, 'R');
        SetFaults(list);
        if (!list.Any(f => f.State == 'I' && !AtPipe(f.Code) && !NeedsPart(f.Code))) { item.Condition = Math.Max(item.Condition, item.MaxCondition * 0.9f); }
        Log($"{code} {PartNames[part]} FITTED BY {name}: RUN TEST {code[0]}");
        Tell(who, $"PART FITTED. TEST {code[0]} AT SKALA");
    }
}
