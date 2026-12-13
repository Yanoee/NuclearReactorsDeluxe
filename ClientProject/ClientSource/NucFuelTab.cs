using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ReactorSim;

namespace NuclearReactorsDeluxe;

// The reactor's slots (design/41). The core and the breeder blanket sit in the fuel strip under the plant picture, each slot
// beside its own digital display; the generator's tanks and the agent cylinders sit on the SWITCHBOARD's door C. Fuel goes in and
// out only here (design/30). The game still draws and handles the slots; a patch on its slot layout puts each one where
// its socket is painted, and hides it on the other pages.
public partial class NucReactor
{
    GUICustomComponent? fuelStrip;
    (bool, int, Rectangle, int) slotLayout;

    static readonly AccessTools.FieldRef<Inventory, VisualSlot[]> VisualSlots = AccessTools.FieldRefAccess<Inventory, VisualSlot[]>("visualSlots");

    // The strip's canvas is 160 high and as wide as the strip is: the four core cards share most of it; the rest holds the two
    // blanket slots over the two heavy water slots.
    static Ink StripInk(SpriteBatch? sb, Rectangle r) => new Ink(sb!, r, 160f * r.Width / Math.Max(1, r.Height), 160).Scaled(0.85f, 1.3f);
    static float StripW(Ink ink) => ink.Area.Width / ink.Scale;

    // Where each card starts and how wide it is, and where the slot sits in its socket.
    static float CardW(float w, int i) => i < FuelSlots ? (w * 0.74f - 14) / 4 : (w * 0.26f - 14) / 2;
    static float CardX(float w, int i) => i < FuelSlots ? 14 + i * CardW(w, i) : w * 0.74f + (i - BlanketSlot) % 2 * CardW(w, i);
    static float CardY(int i) => i < HeavyWaterSlot ? 30 : 96;
    static (float x, float y, float size) StripSlot(float w, int i) => i < FuelSlots ? (CardX(w, i) + 8, 38, 104) : (CardX(w, i) + 8, CardY(i) + 6, 52);

    // A generator slot past the upgrade level, or a blanket slot without the Breeder upgrade, shows a lock while it's empty.
    bool Locked(int i) => item.OwnInventory?.GetItemAt(i) == null && SlotLocked(i);

    Rectangle? SlotRect(int i)
    {
        if (i < FuelSlots || i >= BlanketSlot)
        {
            if (page != ReactorPage || fuelStrip == null) { return null; }
            var strip = StripInk(null, fuelStrip.Rect);
            var (x, y, s) = StripSlot(StripW(strip), i);
            return strip.R(x, y, x + s, y + s);
        }
        return BoardSlotRect(i);
    }

    void PlaceSlots(VisualSlot[] slots)
    {
        for (int i = 0; i < slots.Length; i++)
        {
            Rectangle? r = Locked(i) ? null : SlotRect(i);
            slots[i].Disabled = r == null;
            slots[i].Rect = r ?? Rectangle.Empty;
            Rectangle interact = slots[i].Rect;
            if (r != null) { interact.Inflate(3, 3); }
            slots[i].InteractRect = interact;
        }
    }

    // With the console up the slots belong to it; without it, vanilla's column left of the panel.
    void MoveSlots(bool intoConsole)
    {
        if (item.GetComponent<ItemContainer>()?.Inventory is not Inventory inventory || console == null || fuelStrip == null) { return; }
        var window = Traverse.Create(this).Field("inventoryWindow").GetValue<GUIFrame>();
        var column = Traverse.Create(this).Field("inventoryContainer").GetValue<GUIFrame>();
        if (window == null || column == null) { return; }
        window.Visible = !intoConsole;
        RectTransform target = intoConsole ? console.RectTransform : column.RectTransform;
        if (inventory.RectTransform != target) { inventory.RectTransform = target; }
        int locks = Enumerable.Range(0, inventory.Capacity).Sum(i => Locked(i) ? 1 << i : 0);
        Rectangle shown = page == ReactorPage ? fuelStrip.Rect : page == SwitchboardPage ? board?.Rect ?? default : default;
        var layout = (intoConsole, page, shown, locks);
        if (layout != slotLayout)
        {
            slotLayout = layout;
            inventory.CreateSlots();
        }
    }

    [HarmonyPatch(typeof(Inventory), nameof(Inventory.CreateSlots))]
    static class SlotsWhereTheSocketsAre
    {
        static void Postfix(Inventory __instance)
        {
            if (__instance is ItemInventory { Owner: Item owner } && owner.GetComponent<NucReactor>() is { console.Visible: true } reactor)
            {
                reactor.PlaceSlots(VisualSlots(__instance));
            }
        }
    }

    // A socket: a dark recess the slot sits in, with a lock over it when the slot needs an upgrade.
    void Socket(Ink ink, int i, float x, float y, float size)
    {
        ink.Art(ConsoleArt.Well, x - 6, y - 6, x + size + 6, y + size + 6);
        if (!Locked(i)) { return; }
        float s = size * 0.3f;
        ink.Art(ConsoleArt.IconPiece(ConsoleArt.Icon.Lock), x + size / 2 - s / 2, y + size / 2 - s / 2, x + size / 2 + s / 2, y + size / 2 + s / 2, Ink.Dim);
    }

    // A vacuum-fluorescent display: dark glass, teal letters with a faint glow.
    void Vfd(Ink ink, float x0, float y0, float x1, float y1, (string text, Color colour)[] lines)
    {
        ink.Art(ConsoleArt.Bezel, x0, y0, x1, y1);
        if (blackout) { return; }
        float step = (y1 - y0 - 12) / Math.Max(1, lines.Length);
        for (int k = 0; k < lines.Length; k++)
        {
            float y = y0 + 6 + step * (k + 0.5f);
            ink.Write(lines[k].text, x0 + 11, y + 0.6f, lines[k].colour * 0.35f, GUIStyle.MonospacedFont, maxWidth: x1 - x0 - 20);
            ink.Write(lines[k].text, x0 + 10, y, lines[k].colour, GUIStyle.MonospacedFont, maxWidth: x1 - x0 - 20);
        }
    }

    // Seven-segment digits, right-aligned, with the unlit segments faintly showing behind.
    void Segments(Ink ink, float x0, float y0, float x1, float y1, string value, Color colour, int digits = 3, string unit = "%")
    {
        ink.Art(ConsoleArt.Bezel, x0, y0, x1, y1);
        float small = ink.TextScale;
        float right = x1 - (unit == "" ? 10 : 30), mid = (y0 + y1) / 2;
        // Sized from the font's real size so the digits stay inside the window at every resolution.
        Vector2 eights = GUIStyle.DigitalFont.MeasureString(new string('8', Math.Max(digits, value.Length)));
        ink.TextScale = Math.Min((y1 - y0) * 0.9f / eights.Y, (right - x0 - 8) / eights.X) * ink.Scale;
        ink.Write(new string('8', digits), right, mid, colour * 0.07f, GUIStyle.DigitalFont, 1);
        if (!blackout) { ink.Write(value, right, mid, colour, GUIStyle.DigitalFont, 1); }  // no power: only the unlit segments
        ink.TextScale = small;
        if (blackout) { return; }
        if (unit != "") { ink.Write(unit, x1 - 12, mid + 4, colour * 0.8f, GUIStyle.MonospacedFont, 0); }
    }

    // How much of the rods' hold the load takes: OK up to the rods' limit, OVER past it (the core runs hot and wears).
    public static (string Word, Color Colour) MarginWord(Plant p) =>
        p.MarginUsed > 1.01 ? ("OVER", Ink.Red) : ("OK", Ink.Green);

    static Color HeatTint(float heat) => heat > 0.5f ? Ink.Red : heat >= NucFuel.SafeHeat ? Ink.Amber : Ink.Teal;

    void DrawFuelStrip(SpriteBatch sb, GUICustomComponent c)
    {
        if (Plant is not Plant p) { return; }
        var ink = StripInk(sb, c.Rect);
        float w = StripW(ink);
        var rods = Rods();
        ink.Write("CORE", 16, 15, Color.White, GUIStyle.SubHeadingFont);
        float carries = Live(rods).Sum(r => Specs[FuelOf(r)].KW);
        var (margin, marginColour) = MarginWord(p);
        string coreNote = rods.Count == 0 ? "pull only at SAFE TO PULL, with tongs" : $"sub gets {SubGets(p):0} of {SubFull:0} kW   margin {margin}";
        float noteW = Math.Min(560, ink.Measure(coreNote) + 16);
        ink.Box(86, 4, 86 + noteW, 25, Color.Black * 0.45f);
        ink.Write(coreNote, 94, 15, rods.Count == 0 ? Ink.Dim : marginColour, maxWidth: 544);
        double perMinute = p.Power * GetMaxOutput() / Math.Max(carries, 1f) * 100;
        for (int i = 0; i < FuelSlots; i++)
        {
            float x = CardX(w, i), right = x + CardW(w, i) - 10;
            var (sx, sy, size) = StripSlot(w, i);
            Socket(ink, i, sx, sy, size);
            Item? rod = item.OwnInventory?.GetItemAt(i);
            var fuel = rod?.GetComponent<NucFuel>();
            if (SlotLocked(i))
            {
                Vfd(ink, x + 128, 30, right, 96, [($"{i + 1}  LOCKED", Ink.Amber * (rod != null ? 1f : 0.7f)),
                    (rod != null ? "needs hafnium rods: take it out" : "needs hafnium rods upgrade", Ink.Amber * 0.55f)]);
                Segments(ink, x + 128, 102, right, 150, "", Ink.Green);
                continue;
            }
            if (rod == null || fuel == null || !rods.Contains(rod))
            {
                bool call = AdviceTarget(p) == "fuel" && Timing.TotalTime % 1.0 < 0.6;
                Vfd(ink, x + 128, 30, right, 96, [($"{i + 1}  EMPTY", Ink.Teal * 0.5f), ("put a canister here", call ? Ink.Teal : Ink.Teal * 0.35f)]);
                Segments(ink, x + 128, 102, right, 150, "", Ink.Green);
                continue;
            }
            float left = rod.Condition / rod.MaxCondition;
            bool running = p.Power > 0.01;
            string name = rod.Name.Replace(" Fuel Canister", "").Replace(" Canister", "").ToUpperInvariant();
            Vfd(ink, x + 128, 30, right, 96,
            [
                ($"{i + 1}  {name}{(rod.Quality > 0 ? $"  Q{rod.Quality}" : "")}", Color.Lerp(FuelColour(rod), Ink.Teal, 0.5f)),
                (running ? "IN A RUNNING CORE" : fuel.HeatState, running ? Ink.Teal : HeatTint(fuel.Heat)),
                (running ? $"BURN {perMinute / Specs[FuelOf(rod)].Minutes / (1 + 0.1 * rod.Quality):0.00} %/MIN" : "NOT BURNING", Ink.Teal * 0.7f),
            ]);
            // The heat bar on the second line, after its word.
            for (int k = 0; k < 8; k++)
            {
                float bx = right - 66 + k * 7;
                bool on = fuel.Heat > k / 8f && !blackout;
                ink.Box(bx, 58, bx + 5, 67, on ? HeatTint(fuel.Heat) : blackout ? new Color(20, 22, 22) : HeatTint(fuel.Heat) * 0.12f);
            }
            Segments(ink, x + 128, 102, right, 150, $"{left * 100:0}", left < 0.15f ? Ink.Amber : Ink.Green);
        }

        ink.Write("BLANKET / HEAVY WATER", CardX(w, BlanketSlot) + 2, 15, Breeder + HeavyWaterSlots > 0 ? Color.White : Ink.Dim, GUIStyle.SubHeadingFont, maxWidth: 440);
        for (int i = BlanketSlot; i < HeavyWaterSlot + 2; i++)
        {
            float x = CardX(w, i), y = CardY(i);
            var (sx, sy, size) = StripSlot(w, i);
            Socket(ink, i, sx, sy, size);
            Item? b = item.OwnInventory?.GetItemAt(i);
            (string, Color)[] lines = i >= HeavyWaterSlot
                ? HeavyWaterSlots == 0 ? [("NEEDS THE", Ink.Teal * 0.4f), ("UPGRADE", Ink.Teal * 0.4f)]
                  : b == null ? [("HEAVY WATER", Ink.Teal * 0.5f), ("EMPTY", Ink.Teal * 0.5f)]
                  : [("HEAVY WATER", Ink.Teal), ($"{b.Condition / b.MaxCondition * 100:0} % LEFT", b.Condition < b.MaxCondition * 0.2f ? Ink.Amber : Ink.Teal * 0.7f)]
                : Breeder == 0 ? [("NEEDS THE", Ink.Teal * 0.4f), ("UPGRADE", Ink.Teal * 0.4f)]
                : b == null ? [("BLANKET", Ink.Teal * 0.5f), ("EMPTY", Ink.Teal * 0.5f)]
                : BredInto.ContainsKey(b.Prefab.Identifier.Value)
                    ? [($"DU  BRED {(1 - b.Condition / b.MaxCondition) * 100:0}%", Ink.Amber), (p.Power > 0.1 ? "BREEDING" : "PAUSED", p.Power > 0.1 ? Ink.Teal * 0.7f : Ink.Amber * 0.7f)]
                    : [("BRED: LET IT", Ink.Green), ("COOL", Ink.Teal * 0.7f)];
            Vfd(ink, x + 70, y, x + CardW(w, i) - 8, y + 62, lines);
        }
        if (Breeder > 0 && p.SpareReactivity < BlanketCost)
        {
            ink.Write($"each blanket costs {BlanketCost:0} pcm", CardX(w, BlanketSlot) + 200, 15, Ink.Amber, maxWidth: w - CardX(w, BlanketSlot) - 210);
        }
    }

}
