using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;

namespace NuclearReactorsDeluxe;

// The crew books (design/32, split into five for design/52): ring binders you read in your hands. Reading is the client's
// business (NucHandbookGui.cs); the server only knows they are items. Each job starts with its books, so no store buys them back.
public partial class NucHandbook : ItemComponent
{
    // Which text it opens: Texts/<book>.txt.
    [Serialize("reactor", IsPropertySaveable.No)]
    public string Book { get; set; } = "reactor";

    public NucHandbook(Item item, ContentXElement element) : base(item, element)
    {
        IsActive = true;
        item.DisallowSelling = true;
    }

    // Who starts with which book. Bots too, so a book can be taken off one.
    static readonly Dictionary<string, string[]> JobBooks = new()
    {
        ["engineer"] = ["nuc_handbook", "nuc_book_repair", "nuc_book_crew"],
        ["mechanic"] = ["nuc_book_repair", "nuc_book_crew"],
        ["medicaldoctor"] = ["nuc_book_medicine", "nuc_book_decon", "nuc_book_crew"],
        ["securityofficer"] = ["nuc_book_decon", "nuc_book_crew"],
        ["captain"] = ["nuc_book_decon", "nuc_book_crew"],
        ["assistant"] = ["nuc_book_decon", "nuc_book_crew"],
    };

    static void GiveBooks(Character character)
    {
        if (Net.IsClient || Entity.Spawner == null || character.Inventory == null || character.Info?.Job is not Job job ||
            !JobBooks.TryGetValue(job.Prefab.Identifier.Value, out var books)) { return; }
        foreach (string id in books)
        {
            if (character.Inventory.FindItemByIdentifier(id.ToIdentifier(), recursive: true) == null && ItemPrefab.FindByIdentifier(id.ToIdentifier()) is ItemPrefab prefab)
            {
                Entity.Spawner.AddItemToSpawnQueue(prefab, character.Inventory);
            }
        }
    }

    [HarmonyPatch(typeof(Job), nameof(Job.GiveJobItems))]
    static class StartBooks
    {
        static void Postfix(Character character) => GiveBooks(character);
    }

    // A crew already out in a campaign when the books came gets them once, the next time they join a round (design/52 Q11).
    // Only characters coming back with their saved kit: new ones got theirs with their start items just before.
    [HarmonyPatch(typeof(CrewManager), nameof(CrewManager.InitializeCharacter))]
    static class TopUp
    {
        static void Prefix(Character character, out bool __state) => __state = character.Info?.InventoryData != null;

        static void Postfix(Character character, bool __state)
        {
            if (Net.IsClient || GameMain.GameSession?.Campaign is not CampaignMode campaign || character.Info == null) { return; }
            var key = $"nuc_books_{character.Info.GetIdentifierUsingOriginalName()}".ToIdentifier();
            if (campaign.CampaignMetadata.GetBoolean(key, false)) { return; }
            if (__state) { GiveBooks(character); }
            campaign.CampaignMetadata.SetValue(key, true);
        }
    }
}
