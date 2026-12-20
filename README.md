# AltiBiz.OrchardCore.AutosyncRecipes

Keep Orchard Core pages in source control and have them deployed with the code.

Name a recipe `*.autosync.recipe.json`, put it in a module's or theme's `Recipes` folder, and
every tenant that has that module or theme enabled applies it on startup whenever the file has
changed. Content edited in the admin since the last sync is never silently overwritten.

Works with Orchard Core 2.x and 3.x (the same package is tested against 2.2.1 and 3.0.1).

## Why

We build our sites with AI coding assistants. An assistant works with files: it can write a
page's content, layout and styles, run the site locally, check the result and change it again in
minutes, but it can't comfortably click through an admin UI, and changes made there are hard to
review, repeat or roll back.

With autosync recipes, content is just another file in the repository. The assistant creates and
edits pages as recipes next to the theme that renders them, tests them on a local site, and the
change goes live with the next deploy, on every tenant that uses it. Nobody has to open the admin,
copy content between environments or remember to run a recipe by hand, and every content change
is reviewed and versioned like code.

The admin stays available for quick edits; autosync notices them and won't overwrite them until
they are moved into the recipe (or you tell it to).

## Install

```
dotnet add package AltiBiz.OrchardCore.AutosyncRecipes
```

In the web host:

```csharp
builder.Services
    .AddOrchardCms()
    .AddAutosyncRecipes();
```

That's all: it runs for every tenant. To limit it to the tenants where a particular module or
theme is enabled, call `services.AddAutosyncRecipes()` from that module's or theme's `Startup`
instead.

## Writing an autosync recipe

```json
{
  "name": "MyTheme.Pages",
  "displayName": "My theme: pages",
  "issetuprecipe": false,
  "steps": [
    {
      "name": "content",
      "data": [
        { "ContentItemId": "home000000000000000000000", "ContentType": "Page", "DisplayText": "Home", "Latest": true, "Published": true }
      ]
    }
  ]
}
```

- Only `content` steps are allowed. A recipe with any other step (features, content types,
  settings, ...) is refused with an error in the log: put those in the setup recipe or in a data
  migration, which run before this.
- Give every content item a fixed `ContentItemId`, so a changed recipe updates the existing
  items instead of creating new ones.
- The setup recipe may run the same recipe (a `recipes` step) so that new tenants get the
  content during setup; it isn't applied twice.

## How it decides what to apply

On every tenant start (after setup has finished), for each `*.autosync.recipe.json` of a module
or theme **enabled on that tenant**:

| Situation | What happens |
| --- | --- |
| Never applied to this tenant | Applied. |
| Unchanged since it was last applied (same SHA-256) | Nothing. |
| Changed, and its content items are as the last sync left them | Applied. |
| Changed, but one of its content items was changed since the last sync (e.g. edited in the admin) | **Not applied**; a warning names the changed items. Move the edits into the recipe, or allow overwriting (below). |
| Has a step other than `content` | Refused, with an error. |
| Applying it fails | Logged; retried on the next start. |

Each tenant keeps a record of what was applied (a document in its own database), so tenants
sharing the code are synced independently. Recipes of modules and themes that aren't enabled on a
tenant are ignored, even though Orchard's recipe list contains every extension in the
application. A distributed lock keeps several instances of the same app from syncing a tenant at
the same time.

Every sync ends with one log line per tenant, e.g.
`Autosync recipes: tenant 'Default' synced; 2 recipe(s) found, 1 applied, 0 skipped.`

**First deploy to an existing site:** the first time a recipe reaches a tenant, there is no record
of a previous sync, so it is applied as is, replacing whatever its content items contain. Make sure
the recipe matches what's live before the first deploy.

## Configuration

Per tenant, under the usual `OrchardCore` section (`appsettings.json`, environment variables such as
`OrchardCore__AutosyncRecipes__OverwriteAdminEdits`, or a tenant's own settings):

| Setting | Default | |
| --- | --- | --- |
| `OrchardCore:AutosyncRecipes:Enabled` | `true` | `false` turns syncing off. |
| `OrchardCore:AutosyncRecipes:OverwriteAdminEdits` | `false` | `true` applies changed recipes even over content changed in the admin. |

## Development

```
dotnet test
```

runs the integration tests twice: `Tests.OC2` on Orchard Core 2.2.1 and `Tests.OC3` on 3.0.1,
both against the library built for 2.2.1. Each test starts a real Orchard Core site in-process on
a temporary SQLite database.

Releases: push a `vX.Y.Z` tag; the workflow tests, packs and publishes to nuget.org through
[trusted publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing) (no API key
is stored in the repo).

## Upgrading from 1.0.0

2.0.0 renamed the package and namespace from `Altibiz.*` to `AltiBiz.*`. Each tenant's record of
applied recipes is stored under the old type name, so the first start after upgrading applies
every autosync recipe once more, as if for the first time. Move any admin edits into the recipes
before upgrading.

## License

MIT
