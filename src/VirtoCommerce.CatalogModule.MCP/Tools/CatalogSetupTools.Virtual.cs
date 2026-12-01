using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.CatalogModule.Core.Model.Search;
using VirtoCommerce.CatalogModule.Core.Services;
using VirtoCommerce.CatalogModule.MCP.Models;
using VirtoCommerce.MCP.Core;
using VirtoCommerce.MCP.Core.Attributes;
using VirtoCommerce.Platform.Core;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Settings;
using CatalogPermissions = VirtoCommerce.CatalogModule.Core.ModuleConstants.Security.Permissions;

namespace VirtoCommerce.CatalogModule.MCP.Tools;

// A virtual catalog: own categories and links to categories and products of physical catalogs, which it shows without
// copying them, so a product added later to a linked category shows in it too. It is created only when it is asked for,
// and creating it changes no store: store setup gives it to a store as a change of its own.
public partial class CatalogSetupTools
{
    // The most links of one call: an approved change runs within one request.
    public const int MaxLinks = 100;

    // The catalogs table holds names of up to 128 characters.
    public const int MaxCatalogNameLength = 128;

    [McpServerTool(Name = "create_virtual_catalog", ReadOnly = false, Destructive = false, Idempotent = false)]
    [McpPermission(CatalogPermissions.Create)]
    [McpRequiresApproval]
    [Description("Create a virtual catalog: its own category tree, and links that bring categories and products of physical catalogs into " +
        "it, without copying them; a product added later to a linked category shows in it too. A category is { name, links?, children? }; " +
        "links is a list of { category, catalog? } or { sku, catalog }: a category by its id, by its path in catalog, or by a path that " +
        "starts with its catalog ('MFD > Inkjet Printers'), a product by its SKU in catalog (id or name). Only categories and products of " +
        "physical catalogs can be linked, so links never form a loop. links of the call go into the catalog's root. languages left out: " +
        "the default languages of the linked catalogs. It changes no store: store setup then gives the catalog to a store. At most 100 " +
        "categories and 100 links a call. Call it with dryRun first. The change is submitted for approval: tell the user an approver must " +
        "approve it.")]
    public async Task<CatalogChangePreview> CreateVirtualCatalog(
        RequestContext<CallToolRequestParams> context,
        [Description("The virtual catalog's name, at most 128 characters.")] string name,
        [Description("Language codes of the catalog, the first one its default, as the platform lists languages, such as en-US. Left out: " +
            "the default languages of the catalogs the links bring categories and products from.")] List<string> languages = null,
        [Description("The virtual catalog's own top-level categories, each { name, links?, children? }.")] List<JsonElement> categories = null,
        [Description("Links into the catalog's root, each { category, catalog? } or { sku, catalog }.")] List<JsonElement> links = null,
        bool dryRun = false)
    {
        var user = context.User;

        // A new catalog is in no catalog's scope: as the catalogs API, only a global grant creates one.
        if (!access.IsGranted(user, CatalogPermissions.Create, scopeType: null, value: null))
        {
            throw new McpForbiddenException($"Creating a catalog needs {CatalogPermissions.Create}, granted for every catalog: a new catalog is in no " +
                "catalog's scope.");
        }

        var errors = new List<string>();
        var tree = ReadVirtualCategories(categories, errors);
        var rootLinks = ReadLinks(links, "links", errors);

        if (errors.Count > 0)
        {
            throw new McpException(string.Join(" ", errors));
        }

        CheckVirtualTree(tree, rootLinks);

        var catalog = await CreateVirtualCatalogAsync(user, name, languages, tree, rootLinks);
        var draft = draftTree.CreateNew(user, catalog, isApprovedRun: !dryRun);
        var plan = await planner.PlanVirtualCatalogAsync(draft, tree, rootLinks);
        await AddSameNameWarningAsync(user, plan);

        return await RunAsync(user, CreateVirtualAction, plan, dryRun);
    }

    [McpServerTool(Name = "apply_virtual_catalog_changes", ReadOnly = false, Destructive = true, Idempotent = false)]
    [McpPermission(CatalogPermissions.Update)]
    [McpRequiresApproval]
    [Description("Change an existing virtual catalog: one change or several, applied in order with one approval. Each change is an object " +
        "with one key, its operation: add_category { parent?, name }; rename_category { category, name }; move_category { category, parent? }; " +
        "remove_category { category }; add_link { into?, category | sku, catalog? }; remove_link { from?, category | sku, catalog? }. category, " +
        "parent, into and from name the virtual catalog's own categories by their path as get_virtual_catalog shows it, or by their id; " +
        "left out, the catalog's root. A link's category or sku names what it brings in, as create_virtual_catalog takes it. Removing an own " +
        "category removes its own subcategories and the links into them; nothing of a physical catalog is touched. The preview says how many " +
        "products each link brings in or takes out, and the stores the change reaches. At most 100 changes a call. Call it with dryRun first. " +
        "The change is submitted for approval: tell the user an approver must approve it.")]
    public async Task<CatalogChangePreview> ApplyVirtualCatalogChanges(
        RequestContext<CallToolRequestParams> context,
        [Description("Id of a virtual catalog, as get_catalog_overview names it.")] string catalog_id,
        [Description("The changes, in the order they are applied, each { \"<operation>\": { fields } }.")] List<JsonElement> changes,
        bool dryRun = false)
    {
        var user = context.User;
        var catalog = await GetVirtualCatalogAsync(user, catalog_id);
        var request = ReadChanges(changes, VirtualOperations);
        var draft = await draftTree.CreateAsync(user, catalog, isApprovedRun: !dryRun);
        var plan = await planner.PlanChangesAsync(draft, request);

        return await RunAsync(user, ApplyVirtualAction, plan, dryRun);
    }

    // A virtual catalog the user may change: the links API checks no target, the tool checks catalog:update on it.
    protected virtual async Task<Catalog> GetVirtualCatalogAsync(ClaimsPrincipal user, string catalogId)
    {
        var catalog = await access.GetReadableCatalogAsync(user, catalogId);
        await access.EnsureAllowedAsync(user, catalog, CatalogPermissions.Update,
            $"Your {CatalogPermissions.Update} permission does not cover catalog '{catalogId}'.");

        if (!catalog.IsVirtual)
        {
            throw new McpException($"Catalog '{catalog.Name}' is a physical catalog: setup_catalog and apply_catalog_changes change it.");
        }

        return catalog;
    }

    // The new catalog: virtual, with its languages, and the SEO record the catalogs API gives a new catalog. Its id is given
    // now, so its categories can name it; the save keeps it.
    protected virtual async Task<Catalog> CreateVirtualCatalogAsync(ClaimsPrincipal user, string name, IList<string> languages,
        IList<VirtualCatalogCategory> tree, IList<CatalogLinkRequest> rootLinks)
    {
        var catalogName = name?.Trim();

        if (string.IsNullOrEmpty(catalogName) || catalogName.Length > MaxCatalogNameLength)
        {
            throw new McpException($"name is required: the virtual catalog's name, at most {MaxCatalogNameLength} characters.");
        }

        var codes = languages.IsNullOrEmpty()
            ? await GetLinkedLanguagesAsync(user, GetAllLinks(tree).Concat(rootLinks))
            : await GetPlatformLanguagesAsync(languages);

        var catalog = AbstractTypeFactory<Catalog>.TryCreateInstance();
        catalog.Id = Guid.NewGuid().ToString("N");
        catalog.Name = catalogName;
        catalog.IsVirtual = true;
        catalog.Languages = codes.Select((code, index) =>
        {
            var language = AbstractTypeFactory<CatalogLanguage>.TryCreateInstance();
            language.LanguageCode = code;
            language.IsDefault = index == 0;

            return language;
        }).ToList();
        AbstractTypeFactory<CatalogSeoInfoDefaults>.TryCreateInstance().EnsureSeoInfo(catalog);

        return catalog;
    }

    // The default languages of the catalogs the links bring objects from, in the order of the links. A link that cannot be
    // read here is refused by the plan, with its reason.
    protected virtual async Task<IList<string>> GetLinkedLanguagesAsync(ClaimsPrincipal user, IEnumerable<CatalogLinkRequest> requests)
    {
        var result = new List<string>();

        foreach (var request in requests)
        {
            try
            {
                var source = await linkPlanner.ResolveAsync(user, request);
                var language = source.Catalog.Languages?.FirstOrDefault(x => x.IsDefault)?.LanguageCode;

                if (!string.IsNullOrEmpty(language) && !result.ContainsIgnoreCase(language))
                {
                    result.Add(language);
                }
            }
            catch (McpException)
            {
                // The plan refuses the link and names why.
            }
        }

        return result.Count > 0
            ? result
            : throw new McpException("A virtual catalog needs a language: send languages, or links, whose catalogs' default languages it takes.");
    }

    // The languages as the platform spells them: each one of the platform's languages, once.
    protected virtual async Task<IList<string>> GetPlatformLanguagesAsync(IList<string> languages)
    {
        var setting = await settingsManager.GetObjectSettingAsync(PlatformConstants.Settings.General.Languages.Name);
        var platform = (setting?.AllowedValues ?? []).Select(x => x?.ToString()).Where(x => !string.IsNullOrEmpty(x)).ToList();
        var result = new List<string>();

        foreach (var code in languages.Select(x => x?.Trim()))
        {
            var known = platform.FirstOrDefault(x => x.EqualsIgnoreCase(code))
                ?? throw new McpException($"Language '{code}' is not one of the platform's languages: {string.Join(", ", platform)}.");

            if (result.ContainsIgnoreCase(known))
            {
                throw new McpException($"Language '{known}' is named twice: a catalog has each language once.");
            }

            result.Add(known);
        }

        return result;
    }

    // A catalog of the same name is no error, as the back office allows it, but the approver sees it: a repeated call makes
    // another virtual catalog. Only catalogs the user may read are named.
    protected virtual async Task AddSameNameWarningAsync(ClaimsPrincipal user, CatalogChangePlan plan)
    {
        var catalog = plan.Draft.Catalog;

        foreach (var other in (await catalogSearchService.SearchAllNoCloneAsync(AbstractTypeFactory<CatalogSearchCriteria>.TryCreateInstance()))
            .Where(x => x.Name.EqualsIgnoreCase(catalog.Name)))
        {
            if (await access.IsAllowedAsync(user, other, CatalogPermissions.Read))
            {
                plan.Warnings.Add($"Catalog '{other.Name}' exists already, with id {other.Id}: the new virtual catalog has the same name, and the same " +
                    "call repeated makes another one.");
            }
        }
    }

    protected virtual IList<VirtualCatalogCategory> ReadVirtualCategories(List<JsonElement> categories, IList<string> errors)
    {
        var result = new List<VirtualCatalogCategory>();

        for (var i = 0; i < (categories?.Count ?? 0); i++)
        {
            var category = Read<VirtualCatalogCategory>(categories[i], $"categories[{i}]", errors);

            if (category != null)
            {
                result.Add(category);
            }
        }

        return result;
    }

    protected virtual IList<CatalogLinkRequest> ReadLinks(List<JsonElement> links, string path, IList<string> errors)
    {
        var result = new List<CatalogLinkRequest>();

        for (var i = 0; i < (links?.Count ?? 0); i++)
        {
            var link = Read<CatalogLinkRequest>(links[i], $"{path}[{i}]", errors);

            if (link != null)
            {
                result.Add(link);
            }
        }

        return result;
    }

    // A virtual catalog is built from its own categories and the links into them: a call names one at least, and stays within
    // the limits of one request.
    protected virtual void CheckVirtualTree(IList<VirtualCatalogCategory> tree, IList<CatalogLinkRequest> rootLinks)
    {
        var categoryCount = 0;
        var stack = new Stack<VirtualCatalogCategory>(tree.Where(x => x != null));

        while (stack.Count > 0)
        {
            var category = stack.Pop();
            categoryCount++;

            foreach (var child in (category.Children ?? []).Where(x => x != null))
            {
                stack.Push(child);
            }
        }

        var linkCount = GetAllLinks(tree).Count() + rootLinks.Count;

        if (categoryCount == 0 && linkCount == 0)
        {
            throw new McpException("categories and links are both empty: a virtual catalog is built from its own categories and the links into them.");
        }

        if (categoryCount > MaxCategories || linkCount > MaxLinks)
        {
            throw new McpException($"The tree has {CountThings(categoryCount, "category", "categories") ?? "0 categories"} and " +
                $"{CountThings(linkCount, "link", "links") ?? "0 links"}; a call takes at most {MaxCategories} categories and {MaxLinks} links. " +
                "Create the catalog with a part of them, then add the rest with apply_virtual_catalog_changes.");
        }
    }

    protected static IEnumerable<CatalogLinkRequest> GetAllLinks(IEnumerable<VirtualCatalogCategory> tree)
    {
        foreach (var category in tree.Where(x => x != null))
        {
            foreach (var link in category.Links ?? [])
            {
                yield return link;
            }

            foreach (var link in GetAllLinks(category.Children ?? []))
            {
                yield return link;
            }
        }
    }
}
