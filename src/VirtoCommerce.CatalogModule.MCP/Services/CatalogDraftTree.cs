using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using ModelContextProtocol;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.CatalogModule.Core.Model.Search;
using VirtoCommerce.CatalogModule.Core.Search;
using VirtoCommerce.CatalogModule.Core.Services;
using VirtoCommerce.CatalogModule.MCP.Models;
using VirtoCommerce.Platform.Core.Common;
using CatalogPermissions = VirtoCommerce.CatalogModule.Core.ModuleConstants.Security.Permissions;

namespace VirtoCommerce.CatalogModule.MCP.Services;

// A catalog's categories and properties as one call reads and changes them (CatalogDraft): copies, read only as far as the
// call needs them, so the cost grows with what the call touches, never with the catalog. Paths and ids are found as
// get_catalog_structure shows them, after the changes the call has planned so far.
public class CatalogDraftTree(
    ICatalogService catalogService,
    ICategoryService categoryService,
    ICategorySearchService categorySearchService,
    ILinkSearchService linkSearchService,
    CatalogAccess access)
{
    // A page of the categories read under one category.
    public const int PageSize = 500;

    public virtual async Task<CatalogDraft> CreateAsync(ClaimsPrincipal user, Catalog catalog, bool isApprovedRun)
    {
        // The catalog with its own properties.
        var full = (await catalogService.GetAsync([catalog.Id], CatalogResponseGroup.Full.ToString())).FirstOrDefault() ?? catalog;

        var draft = AbstractTypeFactory<CatalogDraft>.TryCreateInstance();
        draft.User = user;
        draft.Catalog = full;
        draft.IsApprovedRun = isApprovedRun;
        draft.Root = AbstractTypeFactory<CatalogDraftCategory>.TryCreateInstance();
        draft.Root.Key = string.Empty;
        draft.Root.Properties = (full.Properties ?? [])
            .Where(x => string.IsNullOrEmpty(x.CategoryId))
            .Select(x => x.CloneTyped())
            .ToList();

        return draft;
    }

    // The draft of a catalog the call creates: it has no categories, properties or links to read.
    public virtual CatalogDraft CreateNew(ClaimsPrincipal user, Catalog catalog, bool isApprovedRun)
    {
        var draft = AbstractTypeFactory<CatalogDraft>.TryCreateInstance();
        draft.User = user;
        draft.Catalog = catalog;
        draft.IsApprovedRun = isApprovedRun;
        draft.IsNewCatalog = true;
        draft.Root = AbstractTypeFactory<CatalogDraftCategory>.TryCreateInstance();
        draft.Root.Key = string.Empty;
        draft.Root.Children = [];
        draft.Root.Properties = [];

        return draft;
    }

    // The categories under a category, or at the catalog's root, after the changes planned so far.
    public virtual async Task<IList<CatalogDraftCategory>> GetChildrenAsync(CatalogDraft draft, CatalogDraftCategory parent)
    {
        parent.Children ??= parent.IsNew || parent.IsLinked ? [] : await ReadChildrenAsync(draft, parent);

        return parent.Children.Where(x => !x.IsRemoved).ToList();
    }

    // A category by its path ("Printers > Laser", names ignoring case) or its id, after the changes planned so far; null
    // when there is none. By id, only the catalog's own saved categories are found.
    public virtual async Task<CatalogDraftCategory> FindAsync(CatalogDraft draft, string pathOrId)
    {
        var value = pathOrId?.Trim();

        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        if (!value.Contains('>'))
        {
            var byId = await FindByIdAsync(draft, value);

            if (byId != null)
            {
                return byId;
            }
        }

        return await FindByPathAsync(draft, value);
    }

    public virtual async Task<CatalogDraftCategory> FindByIdAsync(CatalogDraft draft, string id)
    {
        if (draft.Categories.TryGetValue(id, out var known))
        {
            return known.IsNew || IsRemoved(known) ? null : known;
        }

        var category = (await categoryService.GetAsync([id], CategoryResponseGroup.Info.ToString())).FirstOrDefault();

        if (category == null || !category.CatalogId.EqualsIgnoreCase(draft.Catalog.Id))
        {
            return null;
        }

        var parent = string.IsNullOrEmpty(category.ParentId) ? draft.Root : await FindByIdAsync(draft, category.ParentId);

        if (parent == null)
        {
            return null;
        }

        // Reading its parent's categories puts it into the draft.
        await GetChildrenAsync(draft, parent);

        return draft.Categories.TryGetValue(id, out var node) && !IsRemoved(node) ? node : null;
    }

    // A category's own properties, or the catalog's own for the root, with the changes planned so far.
    public virtual async Task<IList<Property>> GetPropertiesAsync(CatalogDraftCategory node)
    {
        node.Properties ??= node.IsNew || node.IsLinked ? [] : await ReadPropertiesAsync(node);

        return node.Properties;
    }

    // The category above a category, or the root, that gives it a property of this name; null when none does.
    public virtual async Task<CatalogDraftCategory> FindInheritedOwnerAsync(CatalogDraftCategory node, string name)
    {
        for (var owner = node.Parent; owner != null; owner = owner.Parent)
        {
            if ((await GetPropertiesAsync(owner)).Any(x => x.Name.EqualsIgnoreCase(name)))
            {
                return owner;
            }
        }

        return null;
    }

    // A category the call adds, under a parent whose categories were read: it has a key of its own until it is saved.
    public virtual CatalogDraftCategory AddNew(CatalogDraft draft, CatalogDraftCategory parent, Category category)
    {
        var node = AbstractTypeFactory<CatalogDraftCategory>.TryCreateInstance();
        node.Key = $"new-{++draft.LastNewKey}";
        node.Category = category;
        node.Parent = parent;
        node.IsNew = true;
        node.Children = [];
        node.Properties = [];

        parent.Children.Add(node);
        draft.Categories[node.Key] = node;

        return node;
    }

    // A move planned in the draft, under a parent whose categories were read.
    public virtual void Move(CatalogDraftCategory node, CatalogDraftCategory parent)
    {
        node.Parent.Children.Remove(node);
        parent.Children.Add(node);
        node.Parent = parent;
        node.Category.ParentId = parent.IsRoot ? null : parent.Key;
    }

    // Removed by the call, itself or with a category above it.
    public virtual bool IsRemoved(CatalogDraftCategory node)
    {
        for (var current = node; current != null; current = current.Parent)
        {
            if (current.IsRemoved)
            {
                return true;
            }
        }

        return false;
    }

    // "category 'Printers > Laser'", or "catalog 'Office'" for the root.
    public virtual string Describe(CatalogDraft draft, CatalogDraftCategory node)
    {
        return node == null || node.IsRoot ? $"catalog '{draft.Catalog.Name}'" : $"category '{node.Path}'";
    }

    // Walks the path from the root, one level at a time. A name that two categories of a level share is refused with
    // their ids, or with their count in an approved run, whose answer is kept for the requester: the categories linked in
    // are read with the approver's access. A path that goes on below a category linked from another catalog is refused,
    // as its subcategories belong to that catalog.
    protected virtual async Task<CatalogDraftCategory> FindByPathAsync(CatalogDraft draft, string path)
    {
        var names = path.Split('>', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

        if (names.Length == 0)
        {
            return null;
        }

        var node = draft.Root;

        foreach (var name in names)
        {
            if (node.IsLinked)
            {
                throw new McpException($"'{node.Path}' is linked into catalog '{draft.Catalog.Name}' from another catalog: its subcategories " +
                    "belong to that catalog. get_catalog_structure with that catalog's id shows them.");
            }

            var matches = (await GetChildrenAsync(draft, node)).Where(x => x.Category.Name.EqualsIgnoreCase(name)).ToList();

            if (matches.Count > 1)
            {
                throw new McpException(GetSharedNameError(draft, path, matches));
            }

            node = matches.FirstOrDefault();

            if (node == null)
            {
                return null;
            }
        }

        return node;
    }

    // The refusal of a path whose name several categories of a level share: with their ids, or with their count in an
    // approved run, whose answer is kept for the requester.
    protected virtual string GetSharedNameError(CatalogDraft draft, string path, IList<CatalogDraftCategory> matches)
    {
        return $"'{path}' names {matches.Count} categories: give the id of one of " +
            (draft.IsApprovedRun ? "them." : $"{string.Join(", ", matches.Select(x => x.IsNew ? "a category this call adds" : x.Key))}.");
    }

    // The saved categories under a category: its own subcategories, and the categories of other catalogs linked into it
    // that the user may read. The catalog's own categories need no check each: the tools check catalog:categories:read on
    // the catalog first.
    protected virtual async Task<IList<CatalogDraftCategory>> ReadChildrenAsync(CatalogDraft draft, CatalogDraftCategory parent)
    {
        var children = new List<CatalogDraftCategory>();

        foreach (var category in await SearchOwnChildrenAsync(draft, parent))
        {
            children.Add(AddSaved(draft, parent, category, isLinked: false));
        }

        foreach (var category in await GetLinkedChildrenAsync(draft, parent))
        {
            children.Add(AddSaved(draft, parent, category, isLinked: true));
        }

        return children;
    }

    protected virtual async Task<IList<Category>> SearchOwnChildrenAsync(CatalogDraft draft, CatalogDraftCategory parent)
    {
        var result = new List<Category>();
        var criteria = AbstractTypeFactory<CategorySearchCriteria>.TryCreateInstance();
        criteria.CatalogId = draft.Catalog.Id;
        criteria.CategoryId = parent.IsRoot ? null : parent.Key;
        criteria.SearchOnlyInRoot = parent.IsRoot;
        criteria.ResponseGroup = CategoryResponseGroup.Info.ToString();
        criteria.Take = PageSize;

        while (true)
        {
            var page = await categorySearchService.SearchAsync(criteria);
            result.AddRange(page.Results);

            if (page.Results.Count < PageSize)
            {
                return result;
            }

            criteria.Skip += PageSize;
        }
    }

    // The categories linked into a category, or into the catalog's root, that the user may read: the link search read to
    // its end, a page at a time, as the own subcategories are.
    protected virtual async Task<IList<Category>> GetLinkedChildrenAsync(CatalogDraft draft, CatalogDraftCategory parent)
    {
        var linked = new List<Category>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var criteria = AbstractTypeFactory<LinkSearchCriteria>.TryCreateInstance();
        criteria.ObjectType = nameof(Category);
        criteria.Take = PageSize;

        if (parent.IsRoot)
        {
            // Links into the catalog's root.
            criteria.CatalogIds = [draft.Catalog.Id];
        }
        else
        {
            criteria.CategoryIds = [parent.Key];
        }

        while (true)
        {
            var page = await linkSearchService.SearchAsync(criteria);
            var ids = page.Results.Select(x => x.ListEntryId).Where(seen.Add).ToList();

            if (ids.Count > 0)
            {
                linked.AddRange(await categoryService.GetAsync(ids, CategoryResponseGroup.Info.ToString()));
            }

            if (page.Results.Count < PageSize)
            {
                return await access.FilterAllowedAsync(draft.User, linked, CatalogPermissions.CategoriesRead);
            }

            criteria.Skip += PageSize;
        }
    }

    // A saved category read into the draft. A linked one is kept out of the draft's list of the catalog's categories: it
    // is not one of them, and it may show in several places.
    protected virtual CatalogDraftCategory AddSaved(CatalogDraft draft, CatalogDraftCategory parent, Category category, bool isLinked)
    {
        var node = AbstractTypeFactory<CatalogDraftCategory>.TryCreateInstance();
        node.Key = category.Id;
        node.Category = category;
        node.Parent = parent;
        node.IsLinked = isLinked;

        if (!isLinked)
        {
            draft.Categories[node.Key] = node;
        }

        return node;
    }

    // The category's own properties, as copies: CategoryService gives every property it has, the inherited ones marked.
    protected virtual async Task<IList<Property>> ReadPropertiesAsync(CatalogDraftCategory node)
    {
        var category = (await categoryService.GetAsync([node.Key], CategoryResponseGroup.WithProperties.ToString())).FirstOrDefault();

        return (category?.Properties ?? [])
            .Where(x => !x.IsInherited && x.CategoryId.EqualsIgnoreCase(node.Key))
            .Select(x => x.CloneTyped())
            .ToList();
    }
}
