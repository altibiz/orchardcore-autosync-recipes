using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Altibiz.OrchardCore.AutosyncRecipes.Tests;

public sealed class AutosyncRecipesTests : IDisposable
{
    private const string Page1 = "testpage1000000000000000000";
    private const string Page2 = "testpage2000000000000000000";

    // Enabled by the setup recipe / present but never enabled on the tenant.
    private const string EnabledExtension = "OrchardCore.Contents";
    private const string DisabledExtension = "OrchardCore.Workflows";

    private readonly string _root = TestSite.CreateRoot();

    public void Dispose() => TestSite.DeleteRoot(_root);

    [Fact]
    public async Task Setup_AppliesTheRecipe()
    {
        WritePages("v1");

        await using var site = await TestSite.StartAsync(_root);

        Assert.Equal("Page 1 v1", (await site.GetLatestAsync(Page1))?.DisplayText);
        Assert.Equal("Page 2 v1", (await site.GetLatestAsync(Page2))?.DisplayText);
        Assert.Contains(site.Logs, m => m.Contains("1 recipe(s) found, 1 applied, 0 skipped"));
    }

    // Regression: syncing while setup was still running recorded a stale snapshot, so every later
    // change was refused as "edited in the admin".
    [Fact]
    public async Task ChangedRecipe_IsAppliedOnNextStart_AfterSetupImportedTheSameRecipe()
    {
        WritePages("v1");
        await (await TestSite.StartAsync(_root)).DisposeAsync();

        WritePages("v2");
        await using var site = await TestSite.StartAsync(_root);

        Assert.Equal("Page 1 v2", (await site.GetLatestAsync(Page1))?.DisplayText);
        Assert.Equal("Page 2 v2", (await site.GetLatestAsync(Page2))?.DisplayText);
        Assert.Contains(site.Logs, m => m.Contains("1 recipe(s) found, 1 applied, 0 skipped"));
    }

    [Fact]
    public async Task UnchangedRecipe_IsNotAppliedAgain()
    {
        WritePages("v1");
        string? versionBefore;
        await using (var first = await TestSite.StartAsync(_root))
        {
            versionBefore = (await first.GetLatestAsync(Page1))?.ContentItemVersionId;
        }

        await using var site = await TestSite.StartAsync(_root);

        Assert.Equal(versionBefore, (await site.GetLatestAsync(Page1))?.ContentItemVersionId);
        Assert.Contains(site.Logs, m => m.Contains("1 recipe(s) found, 0 applied, 0 skipped"));
    }

    [Fact]
    public async Task AdminEdit_BlocksTheRecipe_UntilOverwriteIsAllowed()
    {
        WritePages("v1");
        await using (var first = await TestSite.StartAsync(_root))
        {
            // TestPage isn't versionable: the edit changes the item in place, within the same second.
            await first.EditAsync(Page1, "Edited in the admin");
        }

        WritePages("v2");
        await using (var blocked = await TestSite.StartAsync(_root))
        {
            Assert.Equal("Edited in the admin", (await blocked.GetLatestAsync(Page1))?.DisplayText);
            Assert.Equal("Page 2 v1", (await blocked.GetLatestAsync(Page2))?.DisplayText);
            Assert.Contains(blocked.Logs, m => m.Contains("NOT applying 'pages.autosync.recipe.json'") && m.Contains(Page1) && !m.Contains(Page2));
            Assert.Contains(blocked.Logs, m => m.Contains("1 recipe(s) found, 0 applied, 1 skipped"));
        }

        await using var site = await TestSite.StartAsync(_root, new Dictionary<string, string?>
        {
            ["OrchardCore:AutosyncRecipes:OverwriteAdminEdits"] = "true",
        });

        Assert.Equal("Page 1 v2", (await site.GetLatestAsync(Page1))?.DisplayText);
        Assert.Equal("Page 2 v2", (await site.GetLatestAsync(Page2))?.DisplayText);
    }

    [Fact]
    public async Task RecipeWithNonContentSteps_IsRefused()
    {
        WritePages("v1");
        TestSite.WriteRecipe(_root, EnabledExtension, "schema.autosync.recipe.json", $$"""
            {
              "name": "Test.Schema",
              "steps": [
                { "name": "feature", "enable": [ "OrchardCore.Workflows" ] },
                { "name": "content", "data": [ {{Item("testschema00000000000000000", "Schema page")}} ] }
              ]
            }
            """);

        await using var site = await TestSite.StartAsync(_root);

        Assert.Null(await site.GetLatestAsync("testschema00000000000000000"));
        Assert.Contains(site.Logs, m => m.Contains("refusing 'schema.autosync.recipe.json'") && m.Contains("feature"));
        Assert.Contains(site.Logs, m => m.Contains("2 recipe(s) found, 1 applied, 1 skipped"));
    }

    [Fact]
    public async Task RecipesOfExtensionsNotEnabledOnTheTenant_AreIgnored()
    {
        WritePages("v1");
        TestSite.WriteRecipe(_root, DisabledExtension, "other.autosync.recipe.json", Content("Test.Other", Item("testother000000000000000000", "Other tenant's page")));

        await using var site = await TestSite.StartAsync(_root);

        Assert.Null(await site.GetLatestAsync("testother000000000000000000"));
        Assert.Contains(site.Logs, m => m.Contains("1 recipe(s) found, 1 applied, 0 skipped"));
    }

    [Fact]
    public async Task Disabled_DoesNothing()
    {
        WritePages("v1");
        await (await TestSite.StartAsync(_root)).DisposeAsync();

        WritePages("v2");
        await using var site = await TestSite.StartAsync(_root, new Dictionary<string, string?>
        {
            ["OrchardCore:AutosyncRecipes:Enabled"] = "false",
        });

        Assert.Equal("Page 1 v1", (await site.GetLatestAsync(Page1))?.DisplayText);
        Assert.Contains(site.Logs, m => m.Contains("turned off"));
        Assert.DoesNotContain(site.Logs, m => m.Contains("synced;"));
    }

    private void WritePages(string version) =>
        TestSite.WriteRecipe(_root, EnabledExtension, "pages.autosync.recipe.json",
            Content("Test.Pages", Item(Page1, $"Page 1 {version}"), Item(Page2, $"Page 2 {version}")));

    private static string Content(string name, params string[] items) => $$"""
        {
          "name": "{{name}}",
          "steps": [ { "name": "content", "data": [ {{string.Join(",", items)}} ] } ]
        }
        """;

    private static string Item(string id, string text) => $$"""
        { "ContentItemId": "{{id}}", "ContentType": "TestPage", "DisplayText": "{{text}}", "Latest": true, "Published": true }
        """;
}
