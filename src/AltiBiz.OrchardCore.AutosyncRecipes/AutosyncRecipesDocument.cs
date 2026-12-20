using OrchardCore.Data.Documents;

namespace AltiBiz.OrchardCore.AutosyncRecipes;

/// <summary>
/// Per-tenant record of which <c>*.autosync.recipe.json</c> files have been applied.
/// </summary>
public class AutosyncRecipesDocument : Document
{
    /// <summary>Keyed by recipe file name, e.g. "pages.autosync.recipe.json".</summary>
    public Dictionary<string, AppliedRecipe> Recipes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>An autosync recipe as it was last applied to a tenant.</summary>
public class AppliedRecipe
{
    /// <summary>SHA-256 of the recipe file contents when it was last applied.</summary>
    public string Hash { get; set; } = string.Empty;

    /// <summary>When the recipe was last applied.</summary>
    public DateTime AppliedUtc { get; set; }

    /// <summary>
    /// State of every content item the recipe imports, captured right after it was applied.
    /// If an item no longer matches, it was edited outside the recipe (e.g. in the admin).
    /// </summary>
    public Dictionary<string, AppliedContentItem> ContentItems { get; set; } = new();
}

/// <summary>The latest version of a content item right after an autosync recipe imported it.</summary>
public class AppliedContentItem
{
    /// <summary>The latest version id after the recipe was applied.</summary>
    public string ContentItemVersionId { get; set; } = string.Empty;

    /// <summary>
    /// The latest version's modified date after the recipe was applied, in ticks: the document
    /// store drops a <see cref="DateTime"/>'s sub-second precision, and an unversioned content item
    /// edited within the same second would otherwise look unchanged.
    /// </summary>
    public long? ModifiedUtcTicks { get; set; }
}
