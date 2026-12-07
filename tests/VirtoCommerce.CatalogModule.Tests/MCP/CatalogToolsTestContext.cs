using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MockQueryable;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Moq;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using VirtoCommerce.AssetsModule.Core.Assets;
using VirtoCommerce.CatalogModule.Core.Extensions;
using VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.CatalogModule.Core.Model.Search;
using VirtoCommerce.CatalogModule.Core.Search;
using VirtoCommerce.CatalogModule.Core.Services;
using VirtoCommerce.CatalogModule.Data.Authorization;
using VirtoCommerce.CatalogModule.Data.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.Data.Model;
using VirtoCommerce.CatalogModule.Data.Repositories;
using VirtoCommerce.CatalogModule.Data.Services;
using VirtoCommerce.CatalogModule.Data.Validation;
using VirtoCommerce.CatalogModule.MCP;
using VirtoCommerce.CatalogModule.Web.Authorization;
using VirtoCommerce.MCP.Core.Extensions;
using VirtoCommerce.MCP.Core.Models;
using VirtoCommerce.MCP.Core.Services;
using VirtoCommerce.MCP.Testing;
using VirtoCommerce.Platform.Core;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.JsonConverters;
using VirtoCommerce.Platform.Core.Security;
using VirtoCommerce.Platform.Core.Settings;
using VirtoCommerce.SearchModule.Core.Model;
using VirtoCommerce.SearchModule.Core.Services;
using VirtoCommerce.StoreModule.Core.Model.Search;
using VirtoCommerce.StoreModule.Core.Services;
using Xunit;
using CatalogSettings = VirtoCommerce.CatalogModule.Core.ModuleConstants.Settings;
using SearchSettings = VirtoCommerce.SearchModule.Core.ModuleConstants.Settings;

namespace VirtoCommerce.CatalogModule.Tests.MCP;

// The catalog manager tools over the test data, with the real catalog authorization handler and the real product setup:
// only the services that reach the database and the search index are doubles.
public static class CatalogToolsTestContext
{
    public const string PublicOrigin = "https://admin.example.com";
    public const string CatalogScope = ProductSetupPermissions.CatalogScopeType;

    private static readonly Lock _jsonLock = new();
    private static IOptions<MvcNewtonsoftJsonOptions> _jsonOptions;

    public static readonly string[] CatalogReadPermissions = ["catalog:read", "catalog:categories:read", "catalog:products:read"];

    // A: the catalog permissions granted globally.
    public static ClaimsPrincipal GlobalManager()
    {
        return McpTestUser.Create("global-manager").WithPermissions(["catalog:access", "store:read", .. CatalogReadPermissions]);
    }

    // B and C: every catalog permission that can be limited, limited to one catalog, and store:read for every store.
    public static ClaimsPrincipal ManagerOf(string catalogId)
    {
        var user = McpTestUser.Create($"manager-of-{catalogId}").WithPermissions("catalog:access", "store:read");

        foreach (var permission in CatalogReadPermissions)
        {
            user.WithScopedPermission(permission, CatalogScope, catalogId);
        }

        return user;
    }

    // What building a catalog needs besides reading it; the category and product permissions fall back to these.
    public static readonly string[] BuildPermissions = ["catalog:update", "catalog:delete", "catalog:categories:create"];

    // The permissions that cannot be limited to catalogs.
    public static readonly string[] GlobalPropertyPermissions = ["catalog:metadata-property:edit", "catalog:dictionary-property:edit"];

    // The catalog manager's role, as the README writes it down.
    public static readonly string[] RolePermissions =
    [
        "catalog:access", "catalog:read", "catalog:create", "catalog:update", "catalog:delete", "catalog:categories:create",
        "catalog:categories:link", "catalog:products:create", "catalog:products:link", "catalog:metadata-property:edit",
        "catalog:dictionary-property:edit", "store:read", "platform:asset:create", "pricing:access", "pricing:read", "pricing:create",
        "pricing:update", "inventory:access", "inventory:read", "inventory:update", "inventory:fulfillment:read",
        "inventory:fulfillment:edit", "mcp:audit:read",
    ];

    // The catalog manager role's catalog permissions, granted globally.
    public static ClaimsPrincipal CatalogBuilder()
    {
        return McpTestUser.Create("catalog-builder").WithPermissions(["catalog:access", "store:read", .. CatalogReadPermissions, .. BuildPermissions,
            .. GlobalPropertyPermissions]);
    }

    // The same, every permission that can be limited limited to one catalog.
    public static ClaimsPrincipal BuilderOf(string catalogId)
    {
        var user = McpTestUser.Create($"builder-of-{catalogId}").WithPermissions(["catalog:access", "store:read", .. GlobalPropertyPermissions]);

        foreach (var permission in CatalogReadPermissions.Concat(BuildPermissions))
        {
            user.WithScopedPermission(permission, CatalogScope, catalogId);
        }

        return user;
    }

    // What uploading a store's product images needs: platform:asset:create, and store:read for that store only.
    public static ClaimsPrincipal ImageUploaderOf(string storeId)
    {
        return McpTestUser.Create($"image-uploader-of-{storeId}")
            .WithPermissions("platform:asset:create")
            .WithScopedPermission("store:read", "StoreSelectedScope", storeId);
    }

    // configure: what a test adds, such as the part of another module.
    public static McpToolHarness CreateHarness(CatalogToolsTestData data, Action<IServiceCollection> configure = null)
    {
        return McpToolHarness.Create<McpAssemblyMarker>(services =>
        {
            AddToolServices(services, data);
            configure?.Invoke(services);
        });
    }

    // The services of the tools and of their jobs, over the test data: the MCP module's job dispatcher and pending changes,
    // and the job's user, as the platform signs them in.
    public static void AddToolServices(IServiceCollection services, CatalogToolsTestData data)
    {
        AddCatalogServices(services, data);
        services.AddCatalogMcpServices();
        services.AddSingleton<IMcpPageSizeResolver, FixedPageSizeResolver>();
        services.AddSingleton<IMcpPublicOriginResolver>(new McpPublicOriginResolver(Options.Create(new McpOptions { PublicOrigin = PublicOrigin })));
        services.AddSingleton<IMcpJobDispatcher>(data.Jobs);
        services.AddSingleton(CreatePendingChangeService(data));
        services.AddSingleton<IMcpUserPrincipalFactory>(new TestUserPrincipalFactory(data));
    }

    // A job's handler over the same services as the tools.
    public static T CreateJob<T>(CatalogToolsTestData data, Action<IServiceCollection> configure = null)
    {
        var services = new ServiceCollection();
        AddToolServices(services, data);
        configure?.Invoke(services);

        return ActivatorUtilities.CreateInstance<T>(services.BuildServiceProvider());
    }

    private static IMcpPendingChangeService CreatePendingChangeService(CatalogToolsTestData data)
    {
        var service = new Mock<IMcpPendingChangeService>();
        service
            .Setup(x => x.GetAsync(It.IsAny<IList<string>>(), It.IsAny<string>(), It.IsAny<bool>()))
            .ReturnsAsync((IList<string> ids, string _, bool _) => data.PendingChanges.Where(x => ids.Contains(x.Id)).ToList());

        return service.Object;
    }

    public static Task<McpToolCallResult> CallAsync(McpToolHarness harness, ClaimsPrincipal user, string toolName, object arguments = null)
    {
        return harness.CallAsync(user, toolName, arguments, cancellationToken: TestContext.Current.CancellationToken);
    }

    // The id of the approved change CallApprovedChangeAsync runs.
    public const string ApprovedChangeId = "change-1";

    // A call of an approved change as the MCP module runs it: as the approver, with the change and its requester on the
    // call's context, which the harness's approved call (AsApprovedChange) leaves out.
    public static async Task<McpToolCallResult> CallApprovedChangeAsync(McpToolHarness harness, ClaimsPrincipal approver, string toolName, object arguments,
        string requesterId)
    {
        var tool = harness.GetTool(toolName);
        await using var scope = harness.Services.CreateAsyncScope();
        var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
        var httpContext = new DefaultHttpContext { User = approver, RequestServices = scope.ServiceProvider };
        httpContext.SetMcpScope(harness.Scope);
        accessor.HttpContext = httpContext;

        await using var transport = new StreamServerTransport(Stream.Null, Stream.Null);
        await using var server = McpServer.Create(transport, new McpServerOptions(), loggerFactory: null, serviceProvider: scope.ServiceProvider);
        var parameters = new CallToolRequestParams
        {
            Name = toolName,
            Arguments = System.Text.Json.JsonSerializer.SerializeToElement(arguments).EnumerateObject().ToDictionary(x => x.Name, x => x.Value.Clone()),
        };
        var request = new JsonRpcRequest
        {
            Id = new RequestId(ApprovedChangeId),
            Method = RequestMethods.ToolsCall,
            Params = System.Text.Json.JsonSerializer.SerializeToNode(parameters, McpJsonUtilities.DefaultOptions),
        };
        var context = new RequestContext<CallToolRequestParams>(server, request, parameters) { Services = scope.ServiceProvider, User = approver, MatchedPrimitive = tool };
        context.SetExecutedPendingChange(ApprovedChangeId, requesterId);

        try
        {
            var result = await tool.InvokeAsync(context, TestContext.Current.CancellationToken);
            var isError = result.IsError == true;

            return new McpToolCallResult
            {
                ToolName = toolName,
                Outcome = isError ? McpToolCallOutcome.Failed : McpToolCallOutcome.Succeeded,
                Result = result,
                Error = isError ? string.Join(Environment.NewLine, result.Content.OfType<TextContentBlock>().Select(x => x.Text)) : null,
            };
        }
        catch (McpException ex)
        {
            return new McpToolCallResult { ToolName = toolName, Outcome = McpToolCallOutcome.Failed, Error = ex.Message };
        }
        finally
        {
            accessor.HttpContext = null;
        }
    }

    // Catalog's product setup as Module.Initialize registers it, over the test data.
    public static void AddCatalogServices(IServiceCollection services, CatalogToolsTestData data, bool eventIndexing = true, bool scheduledIndexing = true)
    {
        services.AddLogging();
        services.AddTransient<IProductSetupService, ProductSetupService>();
        services.AddTransient<IProductSetupFindings, ProductSetupFindings>();
        services.AddTransient<ProductIndexingTexts>();
        services.AddTransient<ProductImagePaths>();
        services.AddTransient<ProductCategoryPaths>();
        services.AddTransient<ProductSaveChecks>();
        services.AddTransient<StorefrontProductIndex>();
        services.AddProductSetupPart<CatalogProductSetupPart>();

        services.AddAuthorizationCore();
        services.AddSingleton(JsonOptions);
        services.AddTransient<IAuthorizationHandler, CatalogAuthorizationHandler>();

        services.AddSingleton(new InMemoryProductIndex(data));
        services.AddSingleton<ISearchProvider>(x => x.GetRequiredService<InMemoryProductIndex>());
        services.AddSingleton(CreateStoreService(data));
        services.AddSingleton(CreateStoreSearchService(data));
        services.AddSingleton(CreateCatalogService(data));
        services.AddSingleton(CreateCatalogSearchService(data));
        services.AddSingleton(CreateCategoryService(data));
        services.AddSingleton(CreateCategorySearchService(data));
        services.AddSingleton(CreateItemService(data));
        services.AddSingleton(CreateProductSearchService(data));
        services.AddSingleton(CreateLinkSearchService(data));
        services.AddSingleton(CreatePropertyService(data));
        services.AddSingleton(CreatePropertySearchService(data));
        services.AddSingleton(CreateDictionaryItemService(data));
        services.AddSingleton(CreateDictionaryItemSearchService(data));
        services.AddSingleton<Func<ICatalogRepository>>(() => CreateRepository(data));
        services.AddSingleton(CreateSettingsManager(data, eventIndexing, scheduledIndexing));
        services.AddSingleton<IOptions<SearchOptions>>(_ => Options.Create(new SearchOptions { Provider = data.SearchProvider }));

        // The platform's own checks and the mover REST's move uses, over the doubles.
        services.AddSingleton<IBlobStorageProvider>(data.Assets);
        services.AddSingleton((Func<PropertyValidationRule, PropertyValueValidator>)(rule => new PropertyValueValidator(rule)));
        services.AddSingleton<AbstractValidator<IHasProperties>, HasPropertiesValidator>();
        services.AddSingleton<AbstractValidator<CatalogProduct>, ProductValidator>();
        services.AddSingleton<AbstractValidator<Property>, PropertyValidator>();
        services.AddSingleton<AbstractValidator<CategoryPropertyValidationRequest>, CategoryPropertyNameValidator>();
        services.AddTransient<ListEntryMover<Category>, CategoryMover>();
        services.AddTransient<ListEntryMover<CatalogProduct>, ProductMover>();
    }

    // The platform's JSON settings for permission scopes, which the catalog handler reads the scoped claims with: the
    // PolymorphJsonConverter with the scope type as discriminator, and Catalog's scope registered.
    public static IOptions<MvcNewtonsoftJsonOptions> JsonOptions
    {
        get
        {
            lock (_jsonLock)
            {
                if (_jsonOptions == null)
                {
                    AbstractTypeFactory<PermissionScope>.RegisterType<SelectedCatalogScope>();
                    PolymorphJsonConverter.RegisterTypeForDiscriminator(typeof(PermissionScope), nameof(PermissionScope.Type));

                    var options = new MvcNewtonsoftJsonOptions();
                    options.SerializerSettings.ContractResolver = new PolymorphJsonContractResolver();
                    options.SerializerSettings.Converters.Add(new StringEnumConverter());
                    options.SerializerSettings.Converters.Add(new PolymorphJsonConverter());
                    options.SerializerSettings.NullValueHandling = NullValueHandling.Ignore;
                    _jsonOptions = Options.Create(options);
                }

                return _jsonOptions;
            }
        }
    }

    private static IStoreService CreateStoreService(CatalogToolsTestData data)
    {
        var storeService = new Mock<IStoreService>();
        storeService
            .Setup(x => x.GetAsync(It.IsAny<IList<string>>(), It.IsAny<string>(), It.IsAny<bool>()))
            .ReturnsAsync((IList<string> ids, string _, bool _) => data.Stores.Where(x => ids.Contains(x.Id, StringComparer.OrdinalIgnoreCase)).Select(x => x.CloneTyped()).ToList());

        return storeService.Object;
    }

    private static IStoreSearchService CreateStoreSearchService(CatalogToolsTestData data)
    {
        var searchService = new Mock<IStoreSearchService>();
        searchService
            .Setup(x => x.SearchAsync(It.IsAny<StoreSearchCriteria>(), It.IsAny<bool>()))
            .ReturnsAsync((StoreSearchCriteria criteria, bool _) =>
            {
                var found = data.Stores
                    .Where(x => criteria.ObjectIds.IsNullOrEmpty() || criteria.ObjectIds.Contains(x.Id, StringComparer.OrdinalIgnoreCase))
                    .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                return new StoreSearchResult { TotalCount = found.Count, Results = found.Skip(criteria.Skip).Take(criteria.Take).Select(x => x.CloneTyped()).ToList() };
            });

        return searchService.Object;
    }

    // A catalog with its own properties, as CatalogService loads it.
    private static ICatalogService CreateCatalogService(CatalogToolsTestData data)
    {
        var catalogService = new Mock<ICatalogService>();
        catalogService
            .Setup(x => x.GetAsync(It.IsAny<IList<string>>(), It.IsAny<string>(), It.IsAny<bool>()))
            .ReturnsAsync((IList<string> ids, string _, bool _) => data.Catalogs.Where(x => ids.Contains(x.Id, StringComparer.OrdinalIgnoreCase)).Select(x =>
            {
                var copy = x.CloneTyped();
                copy.Properties = data.Properties.Where(p => p.CatalogId == x.Id && p.CategoryId == null).Select(p => p.CloneTyped()).ToList();

                return copy;
            }).ToList());
        catalogService
            .Setup(x => x.SaveChangesAsync(It.IsAny<IList<Catalog>>()))
            .Returns((IList<Catalog> catalogs) =>
            {
                foreach (var catalog in catalogs)
                {
                    var stored = catalog.CloneTyped();
                    stored.Properties = null;
                    data.Catalogs.RemoveAll(x => x.Id == catalog.Id);
                    data.Catalogs.Add(stored);
                }

                data.Writes.Add($"save catalogs {string.Join(", ", catalogs.Select(x => x.Name))}");

                return Task.CompletedTask;
            });

        return catalogService.Object;
    }

    private static ICatalogSearchService CreateCatalogSearchService(CatalogToolsTestData data)
    {
        var searchService = new Mock<ICatalogSearchService>();
        searchService
            .Setup(x => x.SearchAsync(It.IsAny<CatalogSearchCriteria>(), It.IsAny<bool>()))
            .ReturnsAsync((CatalogSearchCriteria criteria, bool _) => new CatalogSearchResult
            {
                TotalCount = data.Catalogs.Count,
                Results = data.Catalogs.Skip(criteria.Skip).Take(criteria.Take).Select(x => x.CloneTyped()).ToList(),
            });

        return searchService.Object;
    }

    // Saves and deletions change the test data, so a repeated call meets what the first one saved; each is logged.
    private static ICategoryService CreateCategoryService(CatalogToolsTestData data)
    {
        var categoryService = new Mock<ICategoryService>();
        categoryService
            .Setup(x => x.GetAsync(It.IsAny<IList<string>>(), It.IsAny<string>(), It.IsAny<bool>()))
            .ReturnsAsync((IList<string> ids, string _, bool _) => data.Categories.Where(x => ids.Contains(x.Id, StringComparer.OrdinalIgnoreCase)).Select(x => LoadCategory(data, x)).ToList());
        categoryService
            .Setup(x => x.SaveChangesAsync(It.IsAny<IList<Category>>()))
            .Returns((IList<Category> categories) =>
            {
                foreach (var category in categories)
                {
                    category.Id ??= $"saved-{Guid.NewGuid():N}";
                    SaveLinks(data, category.Id, nameof(Category), category.Links);
                    var saved = category.CloneTyped();
                    saved.Links = null;
                    saved.Properties = null;
                    saved.Outlines = null;
                    saved.Parent = null;
                    data.Categories.RemoveAll(x => x.Id == category.Id);
                    data.Categories.Add(saved);
                }

                data.Writes.Add($"save categories {string.Join(", ", categories.Select(x => x.Name))}");

                return Task.CompletedTask;
            });
        categoryService
            .Setup(x => x.DeleteAsync(It.IsAny<IList<string>>(), It.IsAny<bool>()))
            .Returns((IList<string> ids, bool _) =>
            {
                // As the database removes them: the subtree, its products, its properties, and the links into and out of it.
                var subtree = data.Categories.Where(x => ids.Contains(x.Id) || IsUnder(data, x, ids)).Select(x => x.Id).ToList();
                var products = data.Products.Where(x => subtree.Contains(x.CategoryId)).Select(x => x.Id).ToList();
                data.Products.RemoveAll(x => products.Contains(x.Id));
                data.Properties.RemoveAll(x => subtree.Contains(x.CategoryId));
                data.CategoryLinks.RemoveAll(x => subtree.Contains(x.CategoryId) || subtree.Contains(x.ListEntryId) || products.Contains(x.ListEntryId));
                data.Categories.RemoveAll(x => subtree.Contains(x.Id));
                data.Writes.Add($"delete categories {string.Join(", ", ids)}");

                return Task.CompletedTask;
            });

        return categoryService.Object;
    }

    private static IPropertyService CreatePropertyService(CatalogToolsTestData data)
    {
        var propertyService = new Mock<IPropertyService>();
        propertyService
            .Setup(x => x.GetByIdsAsync(It.IsAny<IEnumerable<string>>()))
            .ReturnsAsync((IEnumerable<string> ids) => data.Properties.Where(x => ids.Contains(x.Id)).Select(x => x.CloneTyped()).ToList());
        propertyService
            .Setup(x => x.GetAllCatalogPropertiesAsync(It.IsAny<string>()))
            .ReturnsAsync((string catalogId) => data.Properties.Where(x => x.CatalogId == catalogId).Select(x => x.CloneTyped()).ToList());
        propertyService
            .Setup(x => x.SaveChangesAsync(It.IsAny<IEnumerable<Property>>()))
            .Returns((IEnumerable<Property> properties) =>
            {
                var list = properties.ToList();

                if (list.Any(x => data.FailingSaves.Contains(x.Name)))
                {
                    throw new InvalidOperationException("The database is not reachable.");
                }

                foreach (var property in list)
                {
                    property.Id ??= $"saved-{Guid.NewGuid():N}";
                    data.Properties.RemoveAll(x => x.Id == property.Id);
                    data.Properties.Add(property.CloneTyped());
                }

                data.Writes.Add($"save properties {string.Join(", ", list.Select(x => x.Name))}");

                return Task.CompletedTask;
            });
        propertyService
            .Setup(x => x.DeleteAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<bool>()))
            .Returns((IEnumerable<string> ids, bool doDeleteValues) =>
            {
                var removed = data.Properties.Where(x => ids.Contains(x.Id)).ToList();
                data.Properties.RemoveAll(removed.Contains);
                data.Writes.Add($"delete property {string.Join(", ", removed.Select(x => x.Name))}{(doDeleteValues ? " with its values" : string.Empty)}");

                return Task.CompletedTask;
            });

        return propertyService.Object;
    }

    // The search CategoryPropertyNameValidator makes, by type, names, catalog, category and excluded value types.
    private static IPropertySearchService CreatePropertySearchService(CatalogToolsTestData data)
    {
        var searchService = new Mock<IPropertySearchService>();
        searchService
            .Setup(x => x.SearchPropertiesAsync(It.IsAny<PropertySearchCriteria>()))
            .ReturnsAsync((PropertySearchCriteria criteria) =>
            {
                var found = data.Properties
                    .Where(x => criteria.PropertyTypes.IsNullOrEmpty() || criteria.PropertyTypes.Contains(x.Type.ToString()))
                    .Where(x => criteria.PropertyNames.IsNullOrEmpty() || criteria.PropertyNames.Contains(x.Name))
                    .Where(x => string.IsNullOrEmpty(criteria.CatalogId) || x.CatalogId == criteria.CatalogId)
                    .Where(x => string.IsNullOrEmpty(criteria.CategoryId) || x.CategoryId == criteria.CategoryId)
                    .Where(x => criteria.ExcludedPropertyValueTypes.IsNullOrEmpty() || !criteria.ExcludedPropertyValueTypes.Contains(x.ValueType))
                    .ToList();

                return new PropertySearchResult { TotalCount = found.Count, Results = found.Take(criteria.Take).Select(x => x.CloneTyped()).ToList() };
            });

        return searchService.Object;
    }

    private static IPropertyDictionaryItemService CreateDictionaryItemService(CatalogToolsTestData data)
    {
        var itemService = new Mock<IPropertyDictionaryItemService>();
        itemService
            .Setup(x => x.SaveChangesAsync(It.IsAny<IList<PropertyDictionaryItem>>()))
            .Returns((IList<PropertyDictionaryItem> items) =>
            {
                if (items.Any(x => data.FailingSaves.Contains(x.Alias)))
                {
                    throw new InvalidOperationException("The database is not reachable.");
                }

                foreach (var item in items)
                {
                    item.Id ??= $"saved-{Guid.NewGuid():N}";
                    data.DictionaryItems.Add(item.CloneTyped());
                }

                data.Writes.Add($"save values {string.Join(", ", items.Select(x => x.Alias))}");

                return Task.CompletedTask;
            });
        itemService
            .Setup(x => x.DeleteAsync(It.IsAny<IList<string>>(), It.IsAny<bool>()))
            .Returns((IList<string> ids, bool _) =>
            {
                var removed = data.DictionaryItems.Where(x => ids.Contains(x.Id)).ToList();
                data.DictionaryItems.RemoveAll(removed.Contains);
                data.Writes.Add($"delete values {string.Join(", ", removed.Select(x => x.Alias))}");

                return Task.CompletedTask;
            });

        return itemService.Object;
    }

    private static IPropertyDictionaryItemSearchService CreateDictionaryItemSearchService(CatalogToolsTestData data)
    {
        var searchService = new Mock<IPropertyDictionaryItemSearchService>();
        searchService
            .Setup(x => x.SearchAsync(It.IsAny<PropertyDictionaryItemSearchCriteria>(), It.IsAny<bool>()))
            .ReturnsAsync((PropertyDictionaryItemSearchCriteria criteria, bool _) =>
            {
                var found = data.DictionaryItems
                    .Where(x => criteria.PropertyIds.IsNullOrEmpty() || criteria.PropertyIds.Contains(x.PropertyId))
                    .OrderBy(x => x.SortOrder)
                    .ToList();

                return new PropertyDictionaryItemSearchResult { TotalCount = found.Count, Results = found.Skip(criteria.Skip).Take(criteria.Take).Select(x => x.CloneTyped()).ToList() };
            });

        return searchService.Object;
    }

    // As CategorySearchService pages: by name, then by id; each search is logged with its Skip and Take.
    private static ICategorySearchService CreateCategorySearchService(CatalogToolsTestData data)
    {
        var searchService = new Mock<ICategorySearchService>();
        searchService
            .Setup(x => x.SearchAsync(It.IsAny<CategorySearchCriteria>(), It.IsAny<bool>()))
            .ReturnsAsync((CategorySearchCriteria criteria, bool _) =>
            {
                data.Searches.Add($"categories {criteria.Skip}+{criteria.Take}");
                var found = data.Categories
                    .Where(x => criteria.CatalogIds.IsNullOrEmpty() || criteria.CatalogIds.Contains(x.CatalogId))
                    .Where(x => criteria.SearchOnlyInRoot ? x.ParentId == null : criteria.CategoryId == null || x.ParentId == criteria.CategoryId)
                    .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(x => x.Id, StringComparer.Ordinal)
                    .ToList();

                return new CategorySearchResult { TotalCount = found.Count, Results = found.Skip(criteria.Skip).Take(criteria.Take).Select(x => LoadCategory(data, x)).ToList() };
            });

        return searchService.Object;
    }

    private static IItemService CreateItemService(CatalogToolsTestData data)
    {
        var itemService = new Mock<IItemService>();
        itemService
            .Setup(x => x.GetAsync(It.IsAny<IList<string>>(), It.IsAny<string>(), It.IsAny<bool>()))
            .ReturnsAsync((IList<string> ids, string responseGroup, bool _) =>
            {
                data.ProductReads.Add(responseGroup);
                return data.Products
                    .Where(x => ids.Contains(x.Id, StringComparer.OrdinalIgnoreCase))
                    .Select(x => LoadProduct(data, x, responseGroup))
                    .ToList();
            });
        // A save keeps copies of the products, as the database would, and is logged; a product whose SKU is in FailingSaves
        // fails the whole save.
        itemService
            .Setup(x => x.SaveChangesAsync(It.IsAny<IList<CatalogProduct>>()))
            .Returns((IList<CatalogProduct> products) =>
            {
                if (products.Any(x => data.FailingSaves.Contains(x.Code)))
                {
                    throw new InvalidOperationException("The database is not reachable.");
                }

                foreach (var product in products)
                {
                    SaveLinks(data, product.Id, nameof(CatalogProduct), product.Links);
                    var stored = product.CloneTyped();
                    stored.Links = null;
                    stored.Catalog = null;
                    stored.Category = null;
                    stored.MainProduct = null;
                    stored.Outlines = null;
                    stored.Variations = null;
                    var index = data.Products.FindIndex(x => x.Id.EqualsIgnoreCase(product.Id));
                    if (index >= 0)
                    {
                        data.Products[index] = stored;
                    }
                    else
                    {
                        data.Products.Add(stored);
                    }
                }

                data.Writes.Add($"save products {string.Join(", ", products.Select(x => x.Code))}");
                return Task.CompletedTask;
            });
        // A deletion is logged with the products it was given, and it removes their variations too, as the database does; a
        // product whose SKU is in FailingSaves fails the whole deletion.
        itemService
            .Setup(x => x.DeleteAsync(It.IsAny<IList<string>>(), It.IsAny<bool>()))
            .Returns((IList<string> ids, bool _) =>
            {
                var given = data.Products.Where(x => ids.Contains(x.Id, StringComparer.OrdinalIgnoreCase)).ToList();
                if (given.Any(x => data.FailingSaves.Contains(x.Code)))
                {
                    throw new InvalidOperationException("The database is not reachable.");
                }

                data.Products.RemoveAll(x => ids.Contains(x.Id, StringComparer.OrdinalIgnoreCase) || ids.Contains(x.MainProductId, StringComparer.OrdinalIgnoreCase));
                data.Writes.Add($"delete products {string.Join(", ", given.Select(x => x.Code))}");
                return Task.CompletedTask;
            });

        return itemService.Object;
    }

    // The database search of products: it fails a search that would read a catalog's products in full, by a criteria that
    // names no SKU, id, main product or category.
    private static IProductSearchService CreateProductSearchService(CatalogToolsTestData data)
    {
        var searchService = new Mock<IProductSearchService>();
        searchService
            .Setup(x => x.SearchAsync(It.IsAny<ProductSearchCriteria>(), It.IsAny<bool>()))
            .ReturnsAsync((ProductSearchCriteria criteria, bool _) =>
            {
                if (criteria.Skus.IsNullOrEmpty() && criteria.ObjectIds.IsNullOrEmpty() && string.IsNullOrEmpty(criteria.MainProductId) && criteria.CategoryIds.IsNullOrEmpty())
                {
                    throw new InvalidOperationException("A product search would read a catalog's products in full.");
                }

                var categoryIds = criteria.CategoryIds.IsNullOrEmpty()
                    ? null
                    : data.Categories.Where(x => criteria.CategoryIds.Contains(x.Id) || (criteria.SearchInChildren && IsUnder(data, x, criteria.CategoryIds))).Select(x => x.Id).ToHashSet();
                var found = data.Products
                    .Where(x => criteria.CatalogIds.IsNullOrEmpty() || criteria.CatalogIds.Contains(x.CatalogId))
                    .Where(x => criteria.Skus.IsNullOrEmpty() || criteria.Skus.Contains(x.Code))
                    .Where(x => criteria.ObjectIds.IsNullOrEmpty() || criteria.ObjectIds.Contains(x.Id))
                    .Where(x => categoryIds == null || categoryIds.Contains(x.CategoryId))
                    .Where(x => string.IsNullOrEmpty(criteria.MainProductId) ? criteria.SearchInVariations || x.MainProductId == null : x.MainProductId == criteria.MainProductId)
                    .ToList();

                return new ProductSearchResult
                {
                    TotalCount = found.Count,
                    Results = found.Skip(criteria.Skip).Take(criteria.Take).Select(x => LoadProduct(data, x, criteria.ResponseGroup)).ToList(),
                };
            });

        return searchService.Object;
    }

    private static ILinkSearchService CreateLinkSearchService(CatalogToolsTestData data)
    {
        var searchService = new Mock<ILinkSearchService>();
        searchService
            .Setup(x => x.SearchAsync(It.IsAny<LinkSearchCriteria>()))
            .ReturnsAsync((LinkSearchCriteria criteria) =>
            {
                // As LinkSearchService: category ids match links into those categories; catalog ids only links into a root.
                // Pages go by the linked category's or product's id; each search is logged with its Skip and Take.
                data.Searches.Add($"links {criteria.Skip}+{criteria.Take}");
                var found = data.CategoryLinks
                    .Where(x => x.ListEntryType.EqualsIgnoreCase(criteria.ObjectType))
                    .Where(x => criteria.ObjectIds.IsNullOrEmpty() || criteria.ObjectIds.Contains(x.ListEntryId))
                    .Where(x => !criteria.CategoryIds.IsNullOrEmpty()
                        ? criteria.CategoryIds.Contains(x.CategoryId)
                        : criteria.CatalogIds.IsNullOrEmpty() || (criteria.CatalogIds.Contains(x.CatalogId) && x.CategoryId == null))
                    .OrderBy(x => x.ListEntryId, StringComparer.Ordinal)
                    .ToList();

                return new LinkSearchResult { TotalCount = found.Count, Results = found.Skip(criteria.Skip).Take(criteria.Take).ToList() };
            });

        return searchService.Object;
    }

    // The repository queries of the product setup and of the removal counts: links by source and target, products by
    // category and main product, properties by category, property values by dictionary value.
    private static ICatalogRepository CreateRepository(CatalogToolsTestData data)
    {
        var categoryEntities = data.Categories.ToDictionary(x => x.Id, x => new CategoryEntity { Id = x.Id, CatalogId = x.CatalogId, ParentCategoryId = x.ParentId });
        var categoryLinks = data.CategoryLinks
            .Where(x => x.ListEntryType == nameof(Category))
            .Select(x => new CategoryRelationEntity
            {
                SourceCategoryId = x.ListEntryId,
                SourceCategory = categoryEntities[x.ListEntryId],
                TargetCatalogId = x.CatalogId ?? data.GetCategory(x.CategoryId).CatalogId,
                TargetCategoryId = x.CategoryId,
                TargetCategory = x.CategoryId == null ? null : categoryEntities[x.CategoryId],
            })
            .ToList();
        var items = data.Products.Select(x => new ItemEntity { Id = x.Id, CatalogId = x.CatalogId, CategoryId = x.CategoryId, ParentId = x.MainProductId }).ToList();
        var productLinks = data.CategoryLinks
            .Where(x => x.ListEntryType == nameof(CatalogProduct))
            .Select(x => new CategoryItemRelationEntity
            {
                ItemId = x.ListEntryId,
                CatalogItem = items.First(item => item.Id == x.ListEntryId),
                CategoryId = x.CategoryId,
                Category = x.CategoryId == null ? null : categoryEntities[x.CategoryId],
                CatalogId = x.CatalogId ?? data.GetCategory(x.CategoryId).CatalogId,
            })
            .ToList();
        var properties = data.Properties.Select(x => new PropertyEntity { Id = x.Id, Name = x.Name, CatalogId = x.CatalogId, CategoryId = x.CategoryId }).ToList();
        var propertyValues = data.PropertyValues.Select(x => new PropertyValueEntity { ItemId = x.ItemId, Name = x.Name, DictionaryItemId = x.DictionaryItemId }).ToList();

        var repository = new Mock<ICatalogRepository>();
        repository.Setup(x => x.CategoryLinks).Returns(categoryLinks.BuildMock());
        repository.Setup(x => x.CategoryItemRelations).Returns(productLinks.BuildMock());
        repository.Setup(x => x.Items).Returns(items.BuildMock());
        repository.Setup(x => x.Properties).Returns(properties.BuildMock());
        repository.Setup(x => x.PropertyValues).Returns(propertyValues.BuildMock());
        repository
            .Setup(x => x.GetAllChildrenCategoriesIdsAsync(It.IsAny<IList<string>>()))
            .ReturnsAsync((IList<string> ids) => data.Categories.Where(x => IsUnder(data, x, ids)).Select(x => x.Id).ToList());

        return repository.Object;
    }

    // The settings the tools read; the review types as the platform serves a dictionary setting: the saved list, else the
    // setting's built-in one.
    private static ISettingsManager CreateSettingsManager(CatalogToolsTestData data, bool eventIndexing, bool scheduledIndexing)
    {
        var settingsManager = new Mock<ISettingsManager>();
        settingsManager
            .Setup(x => x.GetObjectSettingAsync(CatalogSettings.General.EditorialReviewTypes.Name, null, null))
            .ReturnsAsync(() => new ObjectSettingEntry(CatalogSettings.General.EditorialReviewTypes) { AllowedValues = data.ReviewTypes ?? CatalogSettings.General.EditorialReviewTypes.AllowedValues });
        settingsManager
            .Setup(x => x.GetObjectSettingAsync(CatalogSettings.General.EventBasedIndexation.Name, null, null))
            .ReturnsAsync(new ObjectSettingEntry(CatalogSettings.General.EventBasedIndexation) { Value = eventIndexing });
        settingsManager
            .Setup(x => x.GetObjectSettingAsync(SearchSettings.IndexingJobs.Enable.Name, null, null))
            .ReturnsAsync(new ObjectSettingEntry(SearchSettings.IndexingJobs.Enable) { Value = scheduledIndexing });
        settingsManager
            .Setup(x => x.GetObjectSettingAsync(SearchSettings.IndexingJobs.CronExpression.Name, null, null))
            .ReturnsAsync(new ObjectSettingEntry(SearchSettings.IndexingJobs.CronExpression) { Value = "0/5 * * * *" });
        settingsManager
            .Setup(x => x.GetObjectSettingAsync(PlatformConstants.Settings.General.Languages.Name, null, null))
            .ReturnsAsync(new ObjectSettingEntry(PlatformConstants.Settings.General.Languages) { AllowedValues = ["en-US", "de-DE", "fr-FR"] });

        return settingsManager.Object;
    }

    // The links of a category or product, as the services load them.
    private static List<CategoryLink> LoadLinks(CatalogToolsTestData data, string entryId, string entryType)
    {
        return data.CategoryLinks
            .Where(x => x.ListEntryId == entryId && x.ListEntryType == entryType)
            .Select(x => new CategoryLink { ListEntryId = x.ListEntryId, ListEntryType = x.ListEntryType, CatalogId = x.CatalogId, CategoryId = x.CategoryId })
            .ToList();
    }

    // A save with links replaces the object's links; a save without them leaves them, as the services save links.
    private static void SaveLinks(CatalogToolsTestData data, string entryId, string entryType, IList<CategoryLink> links)
    {
        if (links == null)
        {
            return;
        }

        data.CategoryLinks.RemoveAll(x => x.ListEntryId == entryId && x.ListEntryType == entryType);
        data.CategoryLinks.AddRange(links.Select(x => new CategoryLink { ListEntryId = entryId, ListEntryType = entryType, CatalogId = x.CatalogId, CategoryId = x.CategoryId }));
    }

    // A copy of the category with its outlines, its parent and its properties, as CategoryService loads it: its own, and the
    // ones of the categories above it and of its catalog, marked inherited.
    private static Category LoadCategory(CatalogToolsTestData data, Category category)
    {
        var copy = category.CloneTyped();
        copy.Links = LoadLinks(data, category.Id, nameof(Category));
        copy.Outlines = data.GetOutlines(category);
        copy.Parent = category.ParentId == null ? null : LoadCategory(data, data.GetCategory(category.ParentId));
        copy.Properties = data.Properties.Where(x => x.CategoryId == category.Id).Select(x => x.CloneTyped()).ToList();

        foreach (var inherited in (copy.Parent?.Properties ?? data.Properties.Where(x => x.CatalogId == category.CatalogId && x.CategoryId == null)).Select(x => x.CloneTyped()))
        {
            inherited.IsInherited = true;
            copy.Properties.Add(inherited);
        }

        return copy;
    }

    // A copy of the product with its catalog, category and outlines, as ItemService loads it, reduced to the response group
    // as ItemService reduces it.
    private static CatalogProduct LoadProduct(CatalogToolsTestData data, CatalogProduct product, string responseGroup)
    {
        var copy = LoadProduct(data, product);
        copy.ReduceDetails(responseGroup);

        return copy;
    }

    private static CatalogProduct LoadProduct(CatalogToolsTestData data, CatalogProduct product)
    {
        var copy = product.CloneTyped();
        copy.Links = LoadLinks(data, product.Id, nameof(CatalogProduct));
        copy.Catalog = data.GetCatalog(product.CatalogId);
        copy.Category = product.CategoryId == null ? null : LoadCategory(data, data.GetCategory(product.CategoryId));
        copy.Outlines = data.GetOutlines(product);
        copy.MainProduct = product.MainProductId == null ? null : data.GetProduct(product.MainProductId);

        // A product saved without properties gets its category's, with its values, as ItemService loads them.
        if (copy.Properties.IsNullOrEmpty())
        {
            copy.Properties = (copy.Category?.Properties ?? [])
                .Where(x => x.Type is PropertyType.Product or PropertyType.Variation)
                .Select(x =>
                {
                    var property = x.CloneTyped();
                    property.Values = data.PropertyValues
                        .Where(v => v.ItemId == product.Id && v.Name.EqualsIgnoreCase(x.Name))
                        .Select(v => new PropertyValue { PropertyId = x.Id, PropertyName = x.Name, ValueType = x.ValueType, Value = v.Value, ValueId = v.DictionaryItemId })
                        .ToList();
                    return property;
                })
                .ToList();
        }

        // Every field, so a variation the product mover saves keeps what it had.
        copy.Variations = product.MainProductId != null
            ? []
            : data.Products.Where(x => x.MainProductId == product.Id).Select(x => JsonConvert.DeserializeObject<Variation>(JsonConvert.SerializeObject(x))).ToList();

        return copy;
    }

    private static bool IsUnder(CatalogToolsTestData data, Category category, IEnumerable<string> ancestorIds)
    {
        for (var current = category.ParentId == null ? null : data.GetCategory(category.ParentId); current != null;
             current = current.ParentId == null ? null : data.GetCategory(current.ParentId))
        {
            if (ancestorIds.Contains(current.Id))
            {
                return true;
            }
        }

        return false;
    }
}
