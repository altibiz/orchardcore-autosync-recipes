using Altibiz.OrchardCore.AutosyncRecipes;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OrchardCore.Modules;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers autosync recipes.</summary>
public static class AutosyncRecipesServiceCollectionExtensions
{
    /// <summary>
    /// Turns on autosync recipes for every tenant: on tenant start, each changed
    /// <c>*.autosync.recipe.json</c> of a module or theme enabled on that tenant is applied.
    /// </summary>
    /// <example><code>builder.Services.AddOrchardCms().AddAutosyncRecipes();</code></example>
    public static OrchardCoreBuilder AddAutosyncRecipes(this OrchardCoreBuilder builder) =>
        builder.ConfigureServices(services => services.AddAutosyncRecipes());

    /// <summary>
    /// Turns on autosync recipes for the tenants this service collection belongs to; call it from
    /// a module's or theme's <c>Startup</c> to limit it to tenants where that feature is enabled.
    /// Calling it more than once is harmless.
    /// </summary>
    public static IServiceCollection AddAutosyncRecipes(this IServiceCollection services)
    {
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IModularTenantEvents, AutosyncRecipesTenantEvents>());
        return services;
    }
}
