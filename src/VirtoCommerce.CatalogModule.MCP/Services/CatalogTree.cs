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
using VirtoCommerce.CatalogModule.Data.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.MCP.Models;
using VirtoCommerce.Platform.Core.Common;
using CatalogPermissions = VirtoCommerce.CatalogModule.Core.ModuleConstants.Security.Permissions;

namespace VirtoCommerce.CatalogModule.MCP.Services;

// A catalog's categories as customers browse it: under each category, its subcategories and the categories linked into it
// from other catalogs, which the user may read. Each step reads the categories of one level: a listing at most
// MaxChildrenPerCategory of them, a path every one, a page at a time; so the cost grows with the levels read, never with
// the catalog. A walk keeps the categories it has seen, as links saved through the API may close a loop.
public class CatalogTree(
    ICategorySearchService categorySearchService,
    ICategoryService categoryService,
    ILinkSearchService linkSearchService,
    CatalogAccess access)
{
    // The most categories a listing reads under one category; a category with more is cut, and the answer says so.
    public const int MaxChildrenPerCategory = 500;

    // A page of the categories read under one category when every one of them counts, as for a path.
    public const int PageSize = 500;

    public const string PathSeparator = ProductCategoryPaths.PathSeparator;

    // The categories directly under a node, or under the catalog's root without one, ordered by name. linksLeftOut: some
    // categories linked in belong to catalogs the user may not read.
    public virtual async Task<(IList<CatalogTreeNode> Children, bool LinksLeftOut, bool Cut)> GetChildrenAsync(ClaimsPrincipal user, Catalog catalog,
        CatalogTreeNode parent, string responseGroup)
    {
        var criteria = CreateChildrenCriteria(catalog, parent, responseGroup);
        criteria.Take = MaxChildrenPerCategory + 1;
        // A store's tree may be a catalog the user may not read, whose own categories stay hidden too.
        var own = await access.FilterAllowedAsync(user, (await categorySearchService.SearchAsync(criteria)).Results, CatalogPermissions.CategoriesRead);

        var linkCriteria = CreateLinkCriteria(catalog, parent);
        linkCriteria.Take = MaxChildrenPerCategory + 1;

        var linkedIds = (await linkSearchService.SearchAsync(linkCriteria)).Results.Select(x => x.ListEntryId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var linked = linkedIds.Count == 0 ? [] : await categoryService.GetAsync(linkedIds, responseGroup);
        var readableLinked = await access.FilterAllowedAsync(user, linked, CatalogPermissions.CategoriesRead);

        var children = own.Select(x => CreateNode(catalog, parent, x, isLinked: false))
            .Concat(readableLinked.Select(x => CreateNode(catalog, parent, x, isLinked: true)))
            .OrderBy(x => x.Category.Name, StringComparer.OrdinalIgnoreCase)
            .Take(MaxChildrenPerCategory)
            .ToList();
        var cut = own.Count + readableLinked.Count > MaxChildrenPerCategory;

        return (children, readableLinked.Count < linked.Count, cut);
    }

    // The categories directly under a node, or under the catalog's root, whose name is the name, ignoring case: among all
    // its own subcategories and all the categories linked into it that the user may read, as a path names a category
    // wherever it stands among them, also past the ones a listing shows. Every category of the level is read, a page at a
    // time, with its basic fields; the ones of the name are read again with the response group.
    public virtual async Task<IList<CatalogTreeNode>> FindChildrenAsync(ClaimsPrincipal user, Catalog catalog, CatalogTreeNode parent, string name,
        string responseGroup)
    {
        var own = (await SearchAllOwnChildrenAsync(catalog, parent)).Where(x => x.Name.EqualsIgnoreCase(name)).ToList();
        var linked = (await GetAllLinkedChildrenAsync(catalog, parent)).Where(x => x.Name.EqualsIgnoreCase(name)).ToList();

        return (await CreateNodesAsync(user, catalog, parent, own, isLinked: false, responseGroup))
            .Concat(await CreateNodesAsync(user, catalog, parent, linked, isLinked: true, responseGroup))
            .ToList();
    }

    // All the categories linked into a node, or into the catalog's root, that the user may read, also past the ones a
    // listing shows, ordered by name; with their basic fields.
    public virtual async Task<IList<CatalogTreeNode>> GetLinkedChildrenAsync(ClaimsPrincipal user, Catalog catalog, CatalogTreeNode parent)
    {
        var readable = await access.FilterAllowedAsync(user, await GetAllLinkedChildrenAsync(catalog, parent), CatalogPermissions.CategoriesRead);

        return readable
            .Select(x => CreateNode(catalog, parent, x, isLinked: true))
            .OrderBy(x => x.Category.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    // The categories under a node, or under the catalog's root, level by level, at most maxCount of them and maxDepth levels
    // down; each node after its parent.
    public virtual async Task<CatalogTreeWalk> WalkAsync(ClaimsPrincipal user, Catalog catalog, CatalogTreeNode start, int maxDepth, int maxCount, string responseGroup)
    {
        var walk = AbstractTypeFactory<CatalogTreeWalk>.TryCreateInstance();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var level = new List<CatalogTreeNode> { start };

        if (start != null)
        {
            seen.Add(start.Category.Id);
        }

        for (var depth = 1; depth <= maxDepth && level.Count > 0; depth++)
        {
            var next = new List<CatalogTreeNode>();

            foreach (var parent in level)
            {
                var (children, linksLeftOut, cut) = await GetChildrenAsync(user, catalog, parent, responseGroup);
                walk.LinksLeftOut |= linksLeftOut;
                walk.Cut |= cut;

                if (!AddToWalk(walk, children, seen, next, maxCount))
                {
                    return walk;
                }
            }

            walk.DeepestLevel = next.Count > 0 ? depth : walk.DeepestLevel;
            level = next;
        }

        return walk;
    }

    // Adds the children the walk has not seen to it and to the next level, while it holds fewer than maxCount nodes: false
    // when it is full, which cuts it.
    protected virtual bool AddToWalk(CatalogTreeWalk walk, IEnumerable<CatalogTreeNode> children, ISet<string> seen, IList<CatalogTreeNode> next, int maxCount)
    {
        foreach (var child in children.Where(x => seen.Add(x.Category.Id)))
        {
            if (walk.Nodes.Count >= maxCount)
            {
                walk.Cut = true;
                return false;
            }

            walk.Nodes.Add(child);
            next.Add(child);
        }

        return true;
    }

    // A category of the catalog's tree by its path ("Printers > Laser", names ignoring case) or by its id. Refused when the
    // user may not read it or it is not in the catalog's tree, with the same words, so an answer tells nothing about
    // categories the user may not read. isApprovedRun: the answer is kept for the requester, so a refusal names no id.
    public virtual async Task<CatalogTreeNode> FindAsync(ClaimsPrincipal user, Catalog catalog, string pathOrId, string responseGroup, bool isApprovedRun = false)
    {
        if (string.IsNullOrWhiteSpace(pathOrId))
        {
            return null;
        }

        var value = pathOrId.Trim();

        if (!value.Contains('>'))
        {
            var byId = await FindByIdAsync(user, catalog, value, responseGroup);

            if (byId != null)
            {
                return byId;
            }
        }

        return await FindByPathAsync(user, catalog, value, responseGroup, isApprovedRun)
            ?? throw new McpException($"Category '{pathOrId}' was not found. Give its path as customers browse the catalog, such as " +
                "'Printers > Laser', or its id.");
    }

    protected virtual async Task<CatalogTreeNode> FindByIdAsync(ClaimsPrincipal user, Catalog catalog, string categoryId, string responseGroup)
    {
        var category = (await categoryService.GetAsync([categoryId], $"{responseGroup},{CategoryResponseGroup.WithOutlines}")).FirstOrDefault();

        if (category == null || !await access.IsAllowedAsync(user, category, CatalogPermissions.CategoriesRead))
        {
            return null;
        }

        var outline = category.Outlines?.FirstOrDefault(x => x.Items?.FirstOrDefault()?.Id.EqualsIgnoreCase(catalog.Id) == true);

        if (outline == null)
        {
            return null;
        }

        var items = outline.Items.ToList();
        var node = AbstractTypeFactory<CatalogTreeNode>.TryCreateInstance();
        node.Category = category;
        node.OutlineIds = items.Select(x => x.Id).ToList();
        node.Path = string.Join(PathSeparator, items.Skip(1).Select(x => x.Name));
        node.IsLinked = !category.CatalogId.EqualsIgnoreCase(catalog.Id);

        return node;
    }

    // Walks the path from the catalog's root, one level at a time, among every category of the level (FindChildrenAsync). A
    // name that two categories of a level share is refused with their ids; in an approved run, read with the approver's
    // access, with their count.
    protected virtual async Task<CatalogTreeNode> FindByPathAsync(ClaimsPrincipal user, Catalog catalog, string path, string responseGroup, bool isApprovedRun)
    {
        var names = path.Split('>', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        CatalogTreeNode node = null;

        foreach (var name in names)
        {
            var matches = await FindChildrenAsync(user, catalog, node, name, responseGroup);

            if (matches.Count > 1)
            {
                throw new McpException($"'{string.Join(PathSeparator, names)}' names {matches.Count} categories: give the id of one of " +
                    (isApprovedRun ? "them." : $"{string.Join(", ", matches.Select(x => x.Category.Id))}."));
            }

            node = matches.FirstOrDefault();

            if (node == null)
            {
                return null;
            }
        }

        return node;
    }

    // The criteria of a node's own subcategories, or of the catalog's root categories.
    protected virtual CategorySearchCriteria CreateChildrenCriteria(Catalog catalog, CatalogTreeNode parent, string responseGroup)
    {
        var criteria = AbstractTypeFactory<CategorySearchCriteria>.TryCreateInstance();
        criteria.CatalogId = parent == null ? catalog.Id : parent.Category.CatalogId;
        criteria.CategoryId = parent?.Category.Id;
        criteria.SearchOnlyInRoot = parent == null;
        criteria.ResponseGroup = responseGroup;

        return criteria;
    }

    // The criteria of the category links into a node, or into the catalog's root.
    protected virtual LinkSearchCriteria CreateLinkCriteria(Catalog catalog, CatalogTreeNode parent)
    {
        var criteria = AbstractTypeFactory<LinkSearchCriteria>.TryCreateInstance();
        criteria.ObjectType = nameof(Category);

        if (parent == null)
        {
            // Links into the catalog's root.
            criteria.CatalogIds = [catalog.Id];
        }
        else
        {
            criteria.CategoryIds = [parent.Category.Id];
        }

        return criteria;
    }

    // All the own subcategories of a node, or all the catalog's root categories, with their basic fields: the category
    // search read to its end, a page at a time.
    protected virtual async Task<IList<Category>> SearchAllOwnChildrenAsync(Catalog catalog, CatalogTreeNode parent)
    {
        var result = new List<Category>();
        var criteria = CreateChildrenCriteria(catalog, parent, CategoryResponseGroup.Info.ToString());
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

    // All the categories linked into a node, or into the catalog's root, with their basic fields: the link search read to
    // its end, a page at a time, and the categories of each page, as links carry no name.
    protected virtual async Task<IList<Category>> GetAllLinkedChildrenAsync(Catalog catalog, CatalogTreeNode parent)
    {
        var result = new List<Category>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var criteria = CreateLinkCriteria(catalog, parent);
        criteria.Take = PageSize;

        while (true)
        {
            var page = await linkSearchService.SearchAsync(criteria);
            var ids = page.Results.Select(x => x.ListEntryId).Where(seen.Add).ToList();

            if (ids.Count > 0)
            {
                result.AddRange(await categoryService.GetAsync(ids, CategoryResponseGroup.Info.ToString()));
            }

            if (page.Results.Count < PageSize)
            {
                return result;
            }

            criteria.Skip += PageSize;
        }
    }

    // The nodes of the categories the user may read, each read again with the response group, in the categories' order.
    protected virtual async Task<IList<CatalogTreeNode>> CreateNodesAsync(ClaimsPrincipal user, Catalog catalog, CatalogTreeNode parent,
        IList<Category> categories, bool isLinked, string responseGroup)
    {
        var readable = await access.FilterAllowedAsync(user, categories, CatalogPermissions.CategoriesRead);

        if (readable.Count == 0)
        {
            return [];
        }

        var loaded = (await categoryService.GetAsync(readable.Select(x => x.Id).ToList(), responseGroup))
            .ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);

        return readable
            .Where(x => loaded.ContainsKey(x.Id))
            .Select(x => CreateNode(catalog, parent, loaded[x.Id], isLinked))
            .ToList();
    }

    protected virtual CatalogTreeNode CreateNode(Catalog catalog, CatalogTreeNode parent, Category category, bool isLinked)
    {
        var node = AbstractTypeFactory<CatalogTreeNode>.TryCreateInstance();
        node.Category = category;
        node.OutlineIds = (parent?.OutlineIds ?? [catalog.Id]).Append(category.Id).ToList();
        node.Path = parent == null ? category.Name : $"{parent.Path}{PathSeparator}{category.Name}";
        node.IsLinked = isLinked;

        return node;
    }
}
