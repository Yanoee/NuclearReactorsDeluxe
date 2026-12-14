using System.IO;
using System.Runtime.CompilerServices;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace NuclearReactorsDeluxe;

// Adds a dedicated "Nuclear / Reactor" category filter button to Barotrauma's merchant Store UI
// with a 1:1 Barotrauma-style monochrome icon, filtering all nuc_* items in Buy / Sell / Submarine tabs.
static class StoreReactorTab
{
    static readonly AccessTools.FieldRef<Store, GUILayoutGroup> CategoryContainer = AccessTools.FieldRefAccess<Store, GUILayoutGroup>("categoryButtonContainer");
    static readonly AccessTools.FieldRef<Store, List<GUIButton>> CategoryButtons = AccessTools.FieldRefAccess<Store, List<GUIButton>>("itemCategoryButtons");
    static readonly AccessTools.FieldRef<Store, MapEntityCategory?> SelectedCategory = AccessTools.FieldRefAccess<Store, MapEntityCategory?>("selectedItemCategory");
    static readonly AccessTools.FieldRef<Store, GUITextBox> SearchBox = AccessTools.FieldRefAccess<Store, GUITextBox>("searchBox");
    static readonly AccessTools.FieldRef<Store, GUIListBox> BuyList = AccessTools.FieldRefAccess<Store, GUIListBox>("storeBuyList");
    static readonly AccessTools.FieldRef<Store, GUIListBox> SellList = AccessTools.FieldRefAccess<Store, GUIListBox>("storeSellList");
    static readonly AccessTools.FieldRef<Store, GUIListBox> SellSubList = AccessTools.FieldRefAccess<Store, GUIListBox>("storeSellFromSubList");
    static readonly AccessTools.FieldRef<Store, Store.StoreTab> ActiveTab = AccessTools.FieldRefAccess<Store, Store.StoreTab>("activeTab");
    static readonly Action<Store, MapEntityCategory?, string> CallFilter =
        AccessTools.MethodDelegate<Action<Store, MapEntityCategory?, string>>(AccessTools.Method(typeof(Store), "FilterStoreItems", [typeof(MapEntityCategory?), typeof(string)]));

    static readonly string IconFile = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(StoreReactorTab).Assembly.Location)!, "..", "..", "Content", "UI", "store_reactor_icon.png"));
    static Sprite? iconSprite;

    sealed class State
    {
        public GUIButton? Button;
        public bool Active;
    }

    static readonly ConditionalWeakTable<Store, State> states = new();

    static State GetState(Store s) => states.GetOrCreateValue(s);

    static bool IsNuc(GUIComponent child) =>
        child.UserData is PurchasedItem pi && pi.ItemPrefab.Identifier.Value.StartsWith("nuc_", StringComparison.OrdinalIgnoreCase);

    static GUIListBox? CurrentList(Store s) => ActiveTab(s) switch
    {
        Store.StoreTab.Buy => BuyList(s),
        Store.StoreTab.Sell => SellList(s),
        var t when t.ToString().Contains("Sub", StringComparison.OrdinalIgnoreCase) => SellSubList(s),
        _ => BuyList(s),
    };

    public static void DisposeResources()
    {
        iconSprite?.Remove();
        iconSprite = null;
    }

    [HarmonyPatch(typeof(Store), "CreateUI")]
    static class AddReactorCategoryButton
    {
        static void Postfix(Store __instance)
        {
            var container = CategoryContainer(__instance);
            var buttons = CategoryButtons(__instance);
            if (container == null || buttons == null || buttons.Count == 0) { return; }

            if (iconSprite == null && File.Exists(IconFile))
            {
                iconSprite = new Sprite(IconFile, new Rectangle(0, 0, 64, 64), new Vector2(0.5f, 0.5f));
            }
            if (iconSprite == null) { return; }

            var st = GetState(__instance);
            st.Active = false;

            // Match Barotrauma's exact Point(width, width) sizing and CategoryButton tint colors.
            GUIButton sample = buttons.Count > 1 ? buttons[1] : buttons[0];
            container.RelativeSpacing = 0.01f;
            int side = Math.Max(24, container.Rect.Width);
            var btn = new GUIButton(new RectTransform(new Point(side, side), container.RectTransform), style: null)
            {
                ToolTip = "Nuclear / Reactor",
                Color = Color.Transparent,
                HoverColor = Color.Transparent,
                PressedColor = Color.Transparent,
                SelectedColor = Color.Transparent,
            };
            container.RectTransform.ScaleChanged += () =>
            {
                int s = Math.Max(24, container.Rect.Width);
                btn.RectTransform.NonScaledSize = new Point(s, s);
            };

            var img = new GUIImage(new RectTransform(Vector2.One, btn.RectTransform, Anchor.Center), iconSprite, scaleToFit: true)
            {
                CanBeFocused = false,
                Color = sample.Color,
                HoverColor = sample.HoverColor,
                PressedColor = sample.PressedColor,
                SelectedColor = sample.SelectedColor,
                DisabledColor = sample.DisabledColor,
            };

            btn.OnClicked = (_, _) =>
            {
                if (!btn.Enabled) { return false; }
                bool next = !st.Active;
                st.Active = next;
                SelectedCategory(__instance) = null;
                foreach (var b in buttons) { b.Selected = !next && b.UserData == null; }
                btn.Selected = next;
                img.Selected = next;
                CallFilter(__instance, null, SearchBox(__instance)?.Text ?? "");
                return true;
            };

            // Clicking any vanilla category button turns off our Nuclear/Reactor filter cleanly.
            foreach (var vanillaBtn in buttons)
            {
                var orig = vanillaBtn.OnClicked;
                vanillaBtn.OnClicked = (b, data) =>
                {
                    st.Active = false;
                    btn.Selected = false;
                    img.Selected = false;
                    return orig?.Invoke(b, data) ?? true;
                };
            }

            st.Button = btn;
            container.Recalculate();
        }
    }

    [HarmonyPatch(typeof(Store), "UpdateCategoryButtons")]
    static class SyncReactorCategoryButton
    {
        static void Postfix(Store __instance)
        {
            var st = GetState(__instance);
            if (st.Button == null) { return; }
            var list = CurrentList(__instance);
            bool any = list?.Content?.Children.Any(IsNuc) == true;
            st.Button.Enabled = any;
            if (!any && st.Active) { st.Active = false; }
            st.Button.Selected = st.Active;
            if (st.Button.Children.FirstOrDefault() is GUIImage img)
            {
                img.Enabled = any;
                img.Selected = st.Active;
            }
        }
    }

    [HarmonyPatch(typeof(Store), "FilterStoreItems", [typeof(MapEntityCategory?), typeof(string)])]
    static class ApplyReactorCategoryFilter
    {
        static void Postfix(Store __instance, MapEntityCategory? category)
        {
            var st = GetState(__instance);
            if (category != null)
            {
                st.Active = false;
                if (st.Button != null)
                {
                    st.Button.Selected = false;
                    if (st.Button.Children.FirstOrDefault() is GUIImage img) { img.Selected = false; }
                }
                return;
            }
            if (!st.Active) { return; }

            var list = CurrentList(__instance);
            if (list?.Content == null) { return; }
            foreach (var child in list.Content.Children)
            {
                if (child.UserData is PurchasedItem)
                {
                    if (!IsNuc(child))
                    {
                        child.Visible = false;
                        child.IgnoreLayoutGroups = true;
                    }
                }
                else
                {
                    // Hide Daily Specials / Requested Goods headers while viewing the dedicated Nuclear category.
                    child.Visible = false;
                    child.IgnoreLayoutGroups = true;
                }
            }
            list.RecalculateChildren();
            list.UpdateScrollBarSize();
            if (st.Button != null)
            {
                st.Button.Selected = true;
                if (st.Button.Children.FirstOrDefault() is GUIImage img) { img.Selected = true; }
            }
        }
    }
}
