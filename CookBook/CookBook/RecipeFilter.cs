using CookBook;
using RoR2;
using System.Collections.Generic;
using static CookBook.CraftPlanner;

internal static class RecipeFilter
{
    public enum RecipeFilterCategory { All, Damage, Healing, Utility }

    private static readonly Dictionary<RecipeFilterCategory, ItemTag> CategoryToTag = new()
    {
        { RecipeFilterCategory.Damage,  ItemTag.Damage  },
        { RecipeFilterCategory.Healing, ItemTag.Healing },
        { RecipeFilterCategory.Utility, ItemTag.Utility }
    };

    // the entries that pass search and category, in list order
    public static void FilterEntries(IReadOnlyList<CraftableEntry> entries, string searchTerm, RecipeFilterCategory category, List<CraftableEntry> shown, bool pinnedFirst)
    {
        shown.Clear();
        if (entries == null) return;

        string term = searchTerm?.Trim().ToLowerInvariant();

        foreach (var entry in entries)
        {
            if (entry == null) continue;

            bool searchMatch = string.IsNullOrEmpty(term) || EntryMatchesSearch(entry, term);
            bool filterMatch = EntryMatchesFilter(entry, category);

            if (searchMatch && filterMatch) shown.Add(entry);
        }

        // pinned recipes lead, the rest keep their order
        if (!pinnedFirst) return;
        int pinned = 0;
        for (int i = 0; i < shown.Count; i++)
        {
            if (!ObjectiveTracker.IsPinned(shown[i].ResultIndex)) continue;
            var entry = shown[i];
            shown.RemoveAt(i);
            shown.Insert(pinned++, entry);
        }
    }

    public static RecipeFilterCategory Next(RecipeFilterCategory category)
    {
        int next = (int)category + 1;
        return next > (int)RecipeFilterCategory.Utility ? RecipeFilterCategory.All : (RecipeFilterCategory)next;
    }

    public static string GetLabel(RecipeFilterCategory category)
    {
        return category switch
        {
            RecipeFilterCategory.Damage => "<size=150%><sprite name=\"icon\"></size> DMG",
            RecipeFilterCategory.Healing => "<size=150%><sprite name=\"icon\"></size> HEAL",
            RecipeFilterCategory.Utility => "<size=150%><sprite name=\"icon\"></size> UTIL",
            _ => "ALL"
        };
    }

    private static bool EntryMatchesFilter(CraftableEntry entry, RecipeFilterCategory category)
    {
        if (entry == null) return false;
        if (category == RecipeFilterCategory.All) return true;

        int idx = entry.ResultIndex;
        if (idx < 0) return false;

        if (idx >= ItemCatalog.itemCount) return true;

        ItemDef def = ItemCatalog.GetItemDef((ItemIndex)idx);
        return def != null && def.ContainsTag(CategoryToTag[category]);
    }

    private static bool EntryMatchesSearch(CraftableEntry entry, string term)
    {
        if (string.IsNullOrEmpty(term)) return true;
        if (entry == null) return false;

        string name = CraftUI.GetEntryDisplayName(entry);
        return !string.IsNullOrEmpty(name) && name.IndexOf(term, System.StringComparison.OrdinalIgnoreCase) >= 0;
    }

    public static void PatchVanillaNRE(On.RoR2.CraftingController.orig_FilterAvailableOptions orig, CraftingController self)
    {
        var prompt = self.GetComponent<NetworkUIPromptController>();
        if (prompt == null || prompt.currentParticipantMaster == null)
        {
            return;
        }
        orig(self);
    }
}
