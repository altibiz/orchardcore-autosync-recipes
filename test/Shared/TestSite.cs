using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders.Physical;
using Microsoft.Extensions.Logging;
using OrchardCore.ContentManagement;
using OrchardCore.Environment.Extensions;
using OrchardCore.Environment.Shell;
using OrchardCore.Environment.Shell.Scope;
using OrchardCore.Recipes.Models;
using OrchardCore.Recipes.Services;

namespace Altibiz.OrchardCore.AutosyncRecipes.Tests;

/// <summary>
/// A real Orchard Core CMS host running in-process on a SQLite database under <see cref="Root"/>.
/// Recipes come from <c>Root/recipes/&lt;extension id&gt;/*.recipe.json</c>, served as if they
/// were in that extension's Recipes folder, so tests can change them between restarts.
/// </summary>
public sealed class TestSite : IAsyncDisposable
{
    public const string SetupRecipeName = "test-setup";

    private readonly WebApplication _app;
    private readonly LogSink _logs;

    private TestSite(string root, WebApplication app, LogSink logs)
    {
        Root = root;
        _app = app;
        _logs = logs;
    }

    public string Root { get; }

    public IReadOnlyList<string> Logs => _logs.Messages;

    /// <summary>Creates an empty site folder with the setup recipe.</summary>
    public static string CreateRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "autosync-tests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        WriteRecipe(root, "OrchardCore.Contents", "setup.recipe.json", SetupRecipe());
        return root;
    }

    public static void WriteRecipe(string root, string extensionId, string fileName, string json)
    {
        var dir = Path.Combine(root, "recipes", extensionId);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, fileName), json);
    }

    /// <summary>Starts the host and waits until the default tenant is set up and synced.</summary>
    public static async Task<TestSite> StartAsync(string root, IDictionary<string, string?>? config = null)
    {
        var logs = new LogSink();

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(TestSite).Assembly.GetName().Name,
            ContentRootPath = root,
            EnvironmentName = "Production",
        });

        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Logging.AddFilter("Altibiz", LogLevel.Debug);
        builder.Logging.AddProvider(logs);

        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["OrchardCore:OrchardCore_AutoSetup:AutoSetupPath"] = "",
            ["OrchardCore:OrchardCore_AutoSetup:Tenants:0:ShellName"] = ShellSettings.DefaultShellName,
            ["OrchardCore:OrchardCore_AutoSetup:Tenants:0:SiteName"] = "Autosync tests",
            ["OrchardCore:OrchardCore_AutoSetup:Tenants:0:SiteTimeZone"] = "Europe/Zagreb",
            ["OrchardCore:OrchardCore_AutoSetup:Tenants:0:AdminUsername"] = "admin",
            ["OrchardCore:OrchardCore_AutoSetup:Tenants:0:AdminEmail"] = "admin@example.com",
            ["OrchardCore:OrchardCore_AutoSetup:Tenants:0:AdminPassword"] = "Autosync-Tests-1",
            ["OrchardCore:OrchardCore_AutoSetup:Tenants:0:DatabaseProvider"] = "Sqlite",
            ["OrchardCore:OrchardCore_AutoSetup:Tenants:0:DatabaseConnectionString"] = "",
            ["OrchardCore:OrchardCore_AutoSetup:Tenants:0:DatabaseTablePrefix"] = "",
            ["OrchardCore:OrchardCore_AutoSetup:Tenants:0:RecipeName"] = SetupRecipeName,
        });

        if (config != null)
        {
            builder.Configuration.AddInMemoryCollection(config);
        }

        builder.Services
            .AddOrchardCms()
            .AddSetupFeatures("OrchardCore.AutoSetup")
            .AddAutosyncRecipes()
            .ConfigureServices(services => services.AddScoped<IRecipeHarvester>(sp =>
                new FolderRecipeHarvester(Path.Combine(root, "recipes"), sp.GetRequiredService<IExtensionManager>())));

        var app = builder.Build();
        app.UseOrchardCore();
        await app.StartAsync();

        var site = new TestSite(root, app, logs);
        await site.WaitForSyncAsync();
        return site;
    }

    /// <summary>
    /// Requests the home page until the tenant is running and a sync finished, i.e. the
    /// autosync summary line was logged.
    /// </summary>
    private async Task WaitForSyncAsync()
    {
        var client = _app.GetTestClient();
        var deadline = DateTime.UtcNow.AddMinutes(2);

        while (!_logs.Messages.Any(m => m.Contains("synced;") || m.Contains("turned off")))
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("No autosync summary was logged. Logs:\n" + string.Join("\n", _logs.Messages));
            }

            try
            {
                await client.GetAsync("/");
            }
            catch (Exception)
            {
                // The tenant may be reloading after setup.
            }

            await Task.Delay(250);
        }
    }

    public Task<T> InTenantAsync<T>(Func<IServiceProvider, Task<T>> action) =>
        InTenantCoreAsync(action);

    private async Task<T> InTenantCoreAsync<T>(Func<IServiceProvider, Task<T>> action)
    {
        var shellHost = _app.Services.GetRequiredService<IShellHost>();
        var scope = await shellHost.GetScopeAsync(ShellSettings.DefaultShellName);
        T result = default!;
        await scope.UsingAsync(async s => result = await action(s.ServiceProvider));
        return result;
    }

    public Task<ContentItem?> GetLatestAsync(string contentItemId) =>
        InTenantAsync(sp => sp.GetRequiredService<IContentManager>().GetAsync(contentItemId, VersionOptions.Latest));

    /// <summary>Changes a content item the way an admin edit would: a new published version.</summary>
    public Task EditAsync(string contentItemId, string displayText) =>
        InTenantAsync<object?>(async sp =>
        {
            var contentManager = sp.GetRequiredService<IContentManager>();
            var item = await contentManager.GetAsync(contentItemId, VersionOptions.DraftRequired)
                ?? throw new InvalidOperationException($"No content item {contentItemId}.");
            item.DisplayText = displayText;
            await contentManager.UpdateAsync(item);
            await contentManager.PublishAsync(item);
            return null;
        });

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
        SqliteConnection.ClearAllPools();
    }

    public static void DeleteRoot(string root)
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
            // Best effort; it's in the temp folder.
        }
    }

    private static string SetupRecipe() => """
        {
          "name": "test-setup",
          "displayName": "Autosync tests",
          "issetuprecipe": true,
          "steps": [
            {
              "name": "feature",
              "enable": [
                "OrchardCore.Contents",
                "OrchardCore.ContentTypes",
                "OrchardCore.Recipes",
                "OrchardCore.Settings"
              ]
            },
            {
              "name": "ContentDefinition",
              "ContentTypes": [
                { "Name": "TestPage", "DisplayName": "Test page", "Settings": {}, "ContentTypePartDefinitionRecords": [] }
              ],
              "ContentParts": []
            },
            {
              "name": "recipes",
              "Values": [ { "executionid": "autosync-tests", "name": "Test.Pages" } ]
            }
          ]
        }
        """;

    /// <summary>Serves <c>folder/&lt;extension id&gt;/*.recipe.json</c> as that extension's recipes.</summary>
    private sealed class FolderRecipeHarvester : IRecipeHarvester
    {
        private readonly string _folder;
        private readonly IExtensionManager _extensionManager;

        public FolderRecipeHarvester(string folder, IExtensionManager extensionManager)
        {
            _folder = folder;
            _extensionManager = extensionManager;
        }

        public Task<IEnumerable<RecipeDescriptor>> HarvestRecipesAsync()
        {
            var result = new List<RecipeDescriptor>();

            foreach (var dir in Directory.GetDirectories(_folder))
            {
                var extension = _extensionManager.GetExtension(Path.GetFileName(dir));
                if (extension == null || !extension.Exists)
                {
                    throw new InvalidOperationException($"No extension {Path.GetFileName(dir)}.");
                }

                foreach (var path in Directory.GetFiles(dir, "*.recipe.json"))
                {
                    using var json = JsonDocument.Parse(File.ReadAllText(path));
                    var rootElement = json.RootElement;
                    result.Add(new RecipeDescriptor
                    {
                        Name = rootElement.GetProperty("name").GetString(),
                        DisplayName = rootElement.TryGetProperty("displayName", out var d) ? d.GetString() : null,
                        IsSetupRecipe = rootElement.TryGetProperty("issetuprecipe", out var s) && s.GetBoolean(),
                        BasePath = extension.SubPath + "/Recipes",
                        RecipeFileInfo = new PhysicalFileInfo(new FileInfo(path)),
                    });
                }
            }

            return Task.FromResult<IEnumerable<RecipeDescriptor>>(result);
        }
    }

    private sealed class LogSink : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _messages = new();

        public IReadOnlyList<string> Messages => _messages.ToArray();

        public ILogger CreateLogger(string categoryName) => new Logger(this);

        public void Dispose()
        {
        }

        private sealed class Logger : ILogger
        {
            private readonly LogSink _sink;

            public Logger(LogSink sink) => _sink = sink;

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                _sink._messages.Enqueue($"{logLevel}: {formatter(state, exception)}{(exception == null ? "" : " " + exception)}");
        }
    }
}
