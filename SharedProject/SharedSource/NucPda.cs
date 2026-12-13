using Barotrauma;
using Barotrauma.Items.Components;

namespace NuclearReactorsDeluxe;

// The reactor PDA (design/07, design/14): a dosimeter and handbook that, with a reactor link chip in its second slot, also
// reads the sub's plant by radio. Read-only: no rods, no turbine. It runs on a battery cell, drained while held.
public partial class NucPda : ItemComponent
{
    public NucPda(Item item, ContentXElement element) : base(item, element)
    {
        IsActive = true;
        InitProjSpecific();
    }

    partial void InitProjSpecific();

    IEnumerable<Item> Batteries => item.OwnInventory?.AllItems.Where(i => i.HasTag("mobilebattery".ToIdentifier())) ?? [];

    public bool HasPower => Batteries.Any(i => i.Condition > 0f);

    public float BatteryLeft => Batteries.Select(i => i.Condition / i.MaxCondition).DefaultIfEmpty(0f).Max();

    public bool HasChip => item.OwnInventory?.AllItems.Any(i => i.HasTag("nuc_pdachip".ToIdentifier())) == true;

    // The reactor a character's own powered PDA links to, if any.
    public static NucReactor? CarriedLink(Character? who) =>
        who?.Inventory?.AllItems.Select(i => i.GetComponent<NucPda>()).OfType<NucPda>().Where(p => p.HasPower).Select(p => p.Linked).FirstOrDefault(r => r != null);

    // Any full-mode reactor in this sub or one docked to it (needs the link chip).
    public NucReactor? Linked
    {
        get
        {
            if (!HasChip) { return null; }
            Submarine? sub = item.Submarine ?? item.ParentInventory?.Owner switch { Character c => c.Submarine, Item i => i.Submarine, _ => null };
            if (sub == null) { return null; }
            var subs = sub.GetConnectedSubs();
            return Item.ItemList.Where(i => i.Submarine != null && subs.Contains(i.Submarine))
                .Select(i => i.GetComponent<NucReactor>())
                .FirstOrDefault(r => r is { FullMode: true, Plant: not null });
        }
    }
}
