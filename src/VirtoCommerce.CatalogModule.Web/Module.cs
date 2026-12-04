using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentValidation;
using Ganss.Xss;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using VirtoCommerce.BulkActionsModule.Core.Models.BulkActions;
using VirtoCommerce.BulkActionsModule.Core.Services;
using VirtoCommerce.CatalogModule.BulkActions.Actions.CategoryChange;
using VirtoCommerce.CatalogModule.BulkActions.Actions.PropertiesUpdate;
using VirtoCommerce.CatalogModule.BulkActions.DataSources;
using VirtoCommerce.CatalogModule.BulkActions.Models;
using VirtoCommerce.CatalogModule.BulkActions.Services;
using VirtoCommerce.CatalogModule.Core;
using VirtoCommerce.CatalogModule.Core.Events;
using VirtoCommerce.CatalogModule.Core.Extensions;
using VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.CatalogModule.Core.Model.Export;
using VirtoCommerce.CatalogModule.Core.Model.OutlinePart;
using VirtoCommerce.CatalogModule.Core.Options;
using VirtoCommerce.CatalogModule.Core.Search;
using VirtoCommerce.CatalogModule.Core.Search.Barcodes;
using VirtoCommerce.CatalogModule.Core.Search.Indexed;
using VirtoCommerce.CatalogModule.Core.Search.Sorting;
using VirtoCommerce.CatalogModule.Core.Search.Sorting.Resolvers;
using VirtoCommerce.CatalogModule.Core.Services;
using VirtoCommerce.CatalogModule.Data.Authorization;
using VirtoCommerce.CatalogModule.Data.BackgroundJobs;
using VirtoCommerce.CatalogModule.Data.ExportImport;
using VirtoCommerce.CatalogModule.Data.Handlers;
using VirtoCommerce.CatalogModule.Data.Jobs;
using VirtoCommerce.CatalogModule.Data.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.Data.MCP.StoreSetup;
using VirtoCommerce.CatalogModule.Data.MySql;
using VirtoCommerce.CatalogModule.Data.PostgreSql;
using VirtoCommerce.CatalogModule.Data.Repositories;
using VirtoCommerce.CatalogModule.Data.Search;
using VirtoCommerce.CatalogModule.Data.Search.Barcodes;
using VirtoCommerce.CatalogModule.Data.Search.BrowseFilters;
using VirtoCommerce.CatalogModule.Data.Search.Indexing;
using VirtoCommerce.CatalogModule.Data.Search.Sorting;
using VirtoCommerce.CatalogModule.Data.Services;
using VirtoCommerce.CatalogModule.Data.SqlServer;
using VirtoCommerce.CatalogModule.Data.Validation;
using VirtoCommerce.CatalogModule.Data.Vimeo;
using VirtoCommerce.CatalogModule.Data.YouTube;
using VirtoCommerce.CatalogModule.MCP;
using VirtoCommerce.CatalogModule.Web.Authorization;
using VirtoCommerce.ExportModule.Core.Model;
using VirtoCommerce.ExportModule.Core.Services;
using VirtoCommerce.ExportModule.Data.Extensions;
using VirtoCommerce.ExportModule.Data.Services;
using VirtoCommerce.MCP.Core.Extensions;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Events;
using VirtoCommerce.Platform.Core.ExportImport;
using VirtoCommerce.Platform.Core.Jobs;
using VirtoCommerce.Platform.Core.Modularity;
using VirtoCommerce.Platform.Core.Security;
using VirtoCommerce.Platform.Core.Settings;
using VirtoCommerce.Platform.Data.Extensions;
using VirtoCommerce.Platform.Data.MySql.Extensions;
using VirtoCommerce.Platform.Data.PostgreSql.Extensions;
using VirtoCommerce.Platform.Data.SqlServer.Extensions;
using VirtoCommerce.Platform.Security.Authorization;
using VirtoCommerce.SearchModule.Core.Model;
using VirtoCommerce.SearchModule.Core.Services;
using VirtoCommerce.StoreModule.Core.Extensions;
using VirtoCommerce.StoreModule.Core.Model;
using AuthorizationOptions = Microsoft.AspNetCore.Authorization.AuthorizationOptions;
using ISeoDuplicatesDetector = VirtoCommerce.Seo.Core.Services.ISeoDuplicatesDetector;
using ISeoResolver = VirtoCommerce.Seo.Core.Services.ISeoResolver;

namespace VirtoCommerce.CatalogModule.Web
{
    public class Module : IModule, IHasConfiguration, IHasModuleService, IExportBinaryDataSupport, IImportBinaryDataSupport
    {
        private IApplicationBuilder _appBuilder;

        public ManifestModuleInfo ModuleInfo { get; set; }

        public IConfiguration Configuration { get; set; }

        public IModuleService ModuleService { get; set; }

        // optional modules
        private const string BulkActionsModuleId = "VirtoCommerce.BulkActionsModule";
        private const string GenericExportModuleId = "VirtoCommerce.Export";
        // When the MCP module is installed, it initializes before this module. Its contracts (VirtoCommerce.MCP.Core and the
        // MCP SDK) come with the Store module's package; this module is built against a newer VirtoCommerce.MCP.Core than
        // that package carries, which an installation without the MCP module must get too (open before release).
        private const string McpModuleId = "VirtoCommerce.MCP";

        public void Initialize(IServiceCollection serviceCollection)
        {
            var databaseProvider = Configuration.GetValue("DatabaseProvider", "SqlServer");
            serviceCollection.AddDbContext<CatalogDbContext>(options =>
            {
                var connectionString = Configuration.GetConnectionString(ModuleInfo.Id) ?? Configuration.GetConnectionString("VirtoCommerce");

                switch (databaseProvider)
                {
                    case "MySql":
                        options.UseMySqlDatabase(connectionString, typeof(MySqlDataAssemblyMarker), Configuration);
                        break;
                    case "PostgreSql":
                        options.UsePostgreSqlDatabase(connectionString, typeof(PostgreSqlDataAssemblyMarker), Configuration);
                        break;
                    default:
                        options.UseSqlServerDatabase(connectionString, typeof(SqlServerDataAssemblyMarker), Configuration);
                        break;
                }
            });

            switch (databaseProvider)
            {
                case "MySql":
                    serviceCollection.AddTransient<ICatalogRawDatabaseCommand, MySqlCatalogRawDatabaseCommand>();
                    break;
                case "PostgreSql":
                    serviceCollection.AddTransient<ICatalogRawDatabaseCommand, PostgreSqlCatalogRawDatabaseCommand>();
                    break;
                default:
                    serviceCollection.AddTransient<ICatalogRawDatabaseCommand, SqlServerCatalogRawDatabaseCommand>();
                    break;
            }

            serviceCollection.AddTransient<ICatalogRepository, CatalogRepositoryImpl>();
            serviceCollection.AddTransient<Func<ICatalogRepository>>(provider => () => provider.CreateScope().ServiceProvider.GetRequiredService<ICatalogRepository>());

            serviceCollection.AddTransient<IProductSearchService, ProductSearchService>();
            serviceCollection.AddTransient<ICategorySearchService, CategorySearchService>();

            serviceCollection.AddTransient<ICatalogService, CatalogService>();
            serviceCollection.AddStoreSetupPart<CatalogStoreSetupPart>();
            serviceCollection.AddStoreSetupPart<CatalogStoreSetupFiltersPart>();
            serviceCollection.AddTransient<CatalogStoreSetupFilters>();
            serviceCollection.AddTransient<ICatalogSearchService, CatalogSearchService>();
            serviceCollection.AddTransient<IListEntrySearchService, ListEntrySearchService>();

            serviceCollection.AddTransient<ICategoryService, CategoryService>();
            serviceCollection.AddTransient<ICategoryProductResolver, CategoryProductResolver>();
            serviceCollection.AddTransient<ICategoryIndexedSearchService, CategoryIndexedSearchService>();

            serviceCollection.AddTransient<IItemService, ItemService>();
            serviceCollection.AddTransient<IProductIndexedSearchService, ProductIndexedSearchService>();

            // A product as a store sells it: Catalog's own part here; other modules add theirs with AddProductSetupPart.
            serviceCollection.AddTransient<IProductSetupService, ProductSetupService>();
            serviceCollection.AddTransient<IProductSetupFindings, ProductSetupFindings>();
            serviceCollection.AddTransient<ProductIndexingTexts>();
            serviceCollection.AddTransient<ProductImagePaths>();
            serviceCollection.AddTransient<ProductCategoryPaths>();
            serviceCollection.AddTransient<StorefrontProductIndex>();
            serviceCollection.AddProductSetupPart<CatalogProductSetupPart>();

            if (ModuleService.IsInstalled(McpModuleId))
            {
                // The catalog manager toolset, in the MCP module's admin scope.
                serviceCollection.AddCatalogMcpServices();
                serviceCollection.AddMcpCapabilities<McpAssemblyMarker>();
            }
            serviceCollection.AddSingleton<IProductSuggestionService, ProductSuggestionService>();
            serviceCollection.AddTransient<IAssociationService, AssociationService>();

            serviceCollection.Configure<VideoOptions>(Configuration.GetSection(VideoOptions.SectionName));
            serviceCollection.AddTransient<IVideoProvider, YouTubeVideoProvider>();
            serviceCollection.AddTransient<IVideoProvider, VimeoVideoProvider>();
            serviceCollection.AddTransient<IVideoSearchService, VideoSearchService>();
            serviceCollection.AddTransient<IVideoService, VideoService>();

            serviceCollection.AddTransient<IAggregationConverter, AggregationConverter>();
            serviceCollection.AddTransient<IBrowseFilterService, BrowseFilterService>();
            serviceCollection.AddTransient<ITermFilterBuilder, TermFilterBuilder>();

            serviceCollection.AddTransient<IPropertyService, PropertyService>();
            serviceCollection.AddTransient<IPropertySearchService, PropertySearchService>();

            serviceCollection.AddTransient<IPropertyGroupService, PropertyGroupService>();
            serviceCollection.AddTransient<IPropertyGroupSearchService, PropertyGroupSearchService>();

            serviceCollection.AddTransient<IPropertyDictionaryItemService, PropertyDictionaryItemService>();
            serviceCollection.AddTransient<IPropertyDictionaryItemSearchService, PropertyDictionaryItemSearchService>();

            serviceCollection.AddTransient<IProductAssociationSearchService, ProductAssociationSearchService>();
            serviceCollection.AddTransient<IOutlineService, OutlineService>();
            serviceCollection.AddTransient<ISkuGenerator, DefaultSkuGenerator>();

            serviceCollection.Configure<MeasureOptions>(options =>
            {
                Configuration.GetSection(MeasureOptions.SectionName).Bind(options);
                if (string.IsNullOrEmpty(options.DefaultSource))
                {
                    options.DefaultSource = Path.Combine(ModuleInfo.FullPhysicalPath, "Content/measures.json");
                }
            });

            serviceCollection.AddTransient<IMeasureService, MeasureService>();
            serviceCollection.AddTransient<IMeasureSearchService, MeasureSearchService>();

            serviceCollection.AddTransient<LogChangesChangedEventHandler>();
            serviceCollection.AddTransient<IndexCategoryChangedEventHandler>();
            serviceCollection.AddTransient<IndexProductChangedEventHandler>();
            serviceCollection.AddTransient<VideoOwnerChangingEventHandler>();
            serviceCollection.AddTransient<TrackSpecialChangesEventHandler>();

            serviceCollection.AddTransient<AutomaticLinksJob>();
            serviceCollection.AddBackgroundJob<UpdateAutomaticLinksJobHandler, AutomaticLinksJobPayload>();
            serviceCollection.AddBackgroundJob<DeleteAutomaticLinksJobHandler, AutomaticLinksJobPayload>();
            serviceCollection.AddBackgroundJob<UpdateProductsJobHandler, UpdateProductsJobPayload>();
            // Not triggerable by name: this job writes audit-log rows, and an OperationLog whose Id matches an existing
            // row takes ChangeLogService.SaveChangesAsync's Patch branch, so a caller-supplied payload must never reach it.
            serviceCollection.AddBackgroundJob<LogEntityChangesJobHandler, LogEntityChangesJobPayload>(triggerable: false);

            serviceCollection.AddTransient<ISeoResolver, CatalogSeoResolver>();
            serviceCollection.AddTransient<ISeoResolver, BrandSeoResolver>();
            // Register CatalogSeoResolver as concrete type to be able to use it in BrandSeoResolver
            serviceCollection.AddTransient<CatalogSeoResolver>();

            serviceCollection.AddTransient<IInternalListEntrySearchService, InternalListEntrySearchService>();
            serviceCollection.AddTransient<ILinkSearchService, LinkSearchService>();

            serviceCollection.AddSingleton<Func<int, string, string, CategoryHierarchyIterator>>(serviceProvider =>
                (pageSize, catalogId, categoryId) =>
                    new CategoryHierarchyIterator(
                        serviceProvider.GetService<Func<ICatalogRepository>>(),
                        serviceProvider.GetService<ISettingsManager>(),
                        serviceProvider.GetService<ICategoryIndexedSearchService>(),
                        pageSize,
                        catalogId,
                        categoryId
                        ));

            #region Validators

            serviceCollection.AddTransient<AbstractValidator<PropertyValidationRequest>, PropertyNameValidator>();
            serviceCollection.AddTransient<AbstractValidator<CategoryPropertyValidationRequest>, CategoryPropertyNameValidator>();

            PropertyValueValidator PropertyValueValidatorFactory(PropertyValidationRule rule) => new PropertyValueValidator(rule);
            serviceCollection.AddSingleton((Func<PropertyValidationRule, PropertyValueValidator>)PropertyValueValidatorFactory);
            serviceCollection.AddSingleton<AbstractValidator<IHasProperties>, HasPropertiesValidator>();

            serviceCollection.AddSingleton<AbstractValidator<CatalogProduct>, ProductValidator>();
            serviceCollection.AddSingleton<AbstractValidator<Property>, PropertyValidator>();

            #endregion Validators

            serviceCollection.AddTransient<CatalogExportImport>();

            serviceCollection.AddTransient<IOutlinePartResolver, IdOutlinePartResolver>();

            serviceCollection.AddTransient<IOutlinePartNameResolver, NameOutlinePartResolver>();

            serviceCollection.AddTransient<ProductDocumentChangesProvider>();
            serviceCollection.AddTransient<ProductDocumentBuilder>();
            serviceCollection.AddTransient<CategoryDocumentChangesProvider>();
            serviceCollection.AddTransient<CategoryDocumentBuilder>();

            // Product indexing configuration
            serviceCollection.AddSingleton(provider => new IndexDocumentConfiguration
            {
                DocumentType = KnownDocumentTypes.Product,
                DocumentSource = new IndexDocumentSource
                {
                    ChangesProvider = provider.GetService<ProductDocumentChangesProvider>(),
                    DocumentBuilder = provider.GetService<ProductDocumentBuilder>(),
                },
            });

            // Category indexing configuration
            serviceCollection.AddSingleton(provider => new IndexDocumentConfiguration
            {
                DocumentType = KnownDocumentTypes.Category,
                DocumentSource = new IndexDocumentSource
                {
                    ChangesProvider = provider.GetService<CategoryDocumentChangesProvider>(),
                    DocumentBuilder = provider.GetService<CategoryDocumentBuilder>(),
                },
            });

            serviceCollection.AddTransient<ProductSearchRequestBuilder>();
            serviceCollection.AddTransient<CategorySearchRequestBuilder>();

            serviceCollection.AddTransient<IAuthorizationHandler, CatalogAuthorizationHandler>();
            serviceCollection.AddTransient<IAuthorizationHandler, CustomPropertyRequirementHandler>();
            serviceCollection.AddTransient<CatalogEntityAuthorizationService>();

            serviceCollection.AddTransient<ICatalogExportPagedDataSourceFactory, CatalogExportPagedDataSourceFactory>();

            serviceCollection.AddTransient<ISeoDuplicatesDetector, CatalogSeoDuplicatesDetector>();
            serviceCollection.AddTransient<IPropertyUpdateManager, PropertyUpdateManager>();

            #region Add Authorization Policy for GenericExport

            var requirements = new IAuthorizationRequirement[]
            {
                new PermissionAuthorizationRequirement(ModuleConstants.Security.Permissions.Export),
                new CatalogAuthorizationRequirement(ModuleConstants.Security.Permissions.Read)
            };

            var exportPolicy = new AuthorizationPolicyBuilder()
                .AddRequirements(requirements)
                .Build();

            serviceCollection.Configure<AuthorizationOptions>(configure =>
            {
                configure.AddPolicy(typeof(ExportableProduct).FullName + "ExportDataPolicy", exportPolicy);
                configure.AddPolicy(typeof(ExportableCatalogFull).FullName + "ExportDataPolicy", exportPolicy);
            });

            #endregion Add Authorization Policy for GenericExport

            serviceCollection.AddTransient<ListEntryMover<Category>, CategoryMover>();
            serviceCollection.AddTransient<ListEntryMover<CatalogProduct>, ProductMover>();

            #region BulkActions

            if (ModuleService.IsInstalled(BulkActionsModuleId))
            {
                serviceCollection.AddTransient<IBulkPropertyUpdateManager, BulkPropertyUpdateManager>();
                serviceCollection.AddTransient<IDataSourceFactory, DataSourceFactory>();
                serviceCollection.AddTransient<IBulkActionFactory, CatalogBulkActionFactory>();
            }

            #endregion BulkActions

            serviceCollection.AddTransient<ICategoryTreeService, CategoryTreeService>();

            serviceCollection.AddTransient<IProductConfigurationService, ProductConfigurationService>();
            serviceCollection.AddTransient<IProductConfigurationSearchService, ProductConfigurationSearchService>();

            serviceCollection.AddSingleton<IHtmlSanitizer, HtmlSanitizer>();
            serviceCollection.AddSingleton<IPropertyValueSanitizer, PropertyValueSanitizer>();

            serviceCollection.AddTransient<IBrandSettingService, BrandSettingService>();

            // Product search sortings ("sort by"): built-in resolvers + registry + store-level override service + sortable-fields provider.
            serviceCollection.AddSingleton<IProductSortingResolver, FeaturedProductSortingResolver>();
            serviceCollection.AddSingleton<IProductSortingResolver, NameAscendingProductSortingResolver>();
            serviceCollection.AddSingleton<IProductSortingResolver, NameDescendingProductSortingResolver>();
            serviceCollection.AddSingleton<IProductSortingResolver, PriceAscendingProductSortingResolver>();
            serviceCollection.AddSingleton<IProductSortingResolver, PriceDescendingProductSortingResolver>();
            serviceCollection.AddSingleton<IProductSortingResolver, CreatedDateDescendingProductSortingResolver>();
            serviceCollection.AddSingleton<IProductSortingResolver, CreatedDateAscendingProductSortingResolver>();
            serviceCollection.AddSingleton<IProductSortingResolverRegistry, ProductSortingResolverRegistry>();
            serviceCollection.AddTransient<IProductSortingService, ProductSortingService>();
            serviceCollection.AddTransient<IProductSortableFieldService, ProductSortableFieldService>();

            // Store-level barcode scanner configuration (on/off switch + product index fields a scanned code is matched against).
            serviceCollection.AddTransient<IBarcodeSearchConfigurationService, BarcodeSearchConfigurationService>();

            serviceCollection.AddTransient<IAutomaticLinkQueryService, AutomaticLinkQueryService>();
            serviceCollection.AddTransient<IAutomaticLinkQuerySearchService, AutomaticLinkQuerySearchService>();
            serviceCollection.AddTransient<IAutomaticLinkService, AutomaticLinkService>();

            serviceCollection.AddTransient<FilteredBrowsingMigrationStartupTask>();
        }

        public void PostInitialize(IApplicationBuilder appBuilder)
        {
            _appBuilder = appBuilder;

            var settingsRegistrar = appBuilder.ApplicationServices.GetRequiredService<ISettingsRegistrar>();
            settingsRegistrar.RegisterSettings(ModuleConstants.Settings.AllSettings, ModuleInfo.Id);
            settingsRegistrar.RegisterSettingsForType(ModuleConstants.Settings.StoreLevelSettings, nameof(Store));

            //Register module permissions
            var permissionsRegistrar = appBuilder.ApplicationServices.GetRequiredService<IPermissionsRegistrar>();
            permissionsRegistrar.RegisterPermissions(ModuleInfo.Id, "Catalog", ModuleConstants.Security.Permissions.AllPermissions);

            //Register Permission scopes
            AbstractTypeFactory<PermissionScope>.RegisterType<SelectedCatalogScope>();
            permissionsRegistrar.WithAvailabeScopesForPermissions(new[]
            {
                ModuleConstants.Security.Permissions.Read,
                ModuleConstants.Security.Permissions.Update,
                ModuleConstants.Security.Permissions.Delete,
                ModuleConstants.Security.Permissions.CategoriesCreate,
                ModuleConstants.Security.Permissions.CategoriesRead,
                ModuleConstants.Security.Permissions.CategoriesUpdate,
                ModuleConstants.Security.Permissions.CategoriesDelete,
                ModuleConstants.Security.Permissions.CategoriesLink,
                ModuleConstants.Security.Permissions.ProductsCreate,
                ModuleConstants.Security.Permissions.ProductsRead,
                ModuleConstants.Security.Permissions.ProductsUpdate,
                ModuleConstants.Security.Permissions.ProductsDelete,
                ModuleConstants.Security.Permissions.ProductsLink,
            }, new SelectedCatalogScope());

            appBuilder.RegisterEventHandler<ProductChangedEvent, LogChangesChangedEventHandler>();
            appBuilder.RegisterEventHandler<CategoryChangedEvent, LogChangesChangedEventHandler>();
            appBuilder.RegisterEventHandler<CategoryChangedEvent, IndexCategoryChangedEventHandler>();
            appBuilder.RegisterEventHandler<ProductChangedEvent, IndexProductChangedEventHandler>();
            appBuilder.RegisterEventHandler<ProductChangingEvent, VideoOwnerChangingEventHandler>();
            appBuilder.RegisterEventHandler<CategoryChangedEvent, TrackSpecialChangesEventHandler>();

            //Force migrations
            using (var serviceScope = appBuilder.ApplicationServices.CreateScope())
            {
                var databaseProvider = Configuration.GetValue("DatabaseProvider", "SqlServer");
                var catalogDbContext = serviceScope.ServiceProvider.GetRequiredService<CatalogDbContext>();
                if (databaseProvider == "SqlServer")
                {
                    catalogDbContext.Database.MigrateIfNotApplied(MigrationName.GetUpdateV2MigrationName(ModuleInfo.Id));
                }
                catalogDbContext.Database.Migrate();
            }

            var searchRequestBuilderRegistrar = appBuilder.ApplicationServices.GetService<ISearchRequestBuilderRegistrar>();

            searchRequestBuilderRegistrar.Register(KnownDocumentTypes.Product, appBuilder.ApplicationServices.GetService<ProductSearchRequestBuilder>);
            searchRequestBuilderRegistrar.Register(KnownDocumentTypes.Category, appBuilder.ApplicationServices.GetService<CategorySearchRequestBuilder>);

            // Migrate the FilteredBrowsing dynamic property values (legacy storage) to per-store settings.
            // The dynamic property is no longer registered: it now lives in Store.Settings, which is
            // not exposed by the platform's Dynamic Properties admin UI and so cannot be deleted there.
            var filteredBrowsingMigrationTask = appBuilder.ApplicationServices.GetService<FilteredBrowsingMigrationStartupTask>();
            filteredBrowsingMigrationTask.RunAsync().GetAwaiter().GetResult();

            #region Register types for generic Export

            if (ModuleService.IsInstalled(GenericExportModuleId))
            {
                var registrar = appBuilder.ApplicationServices.GetService<IKnownExportTypesRegistrar>();
                registrar.RegisterType(
                    ExportedTypeDefinitionBuilder.Build<ExportableProduct, ProductExportDataQuery>()
                        .WithDataSourceFactory(appBuilder.ApplicationServices.GetService<ICatalogExportPagedDataSourceFactory>())
                        .WithMetadata(typeof(ExportableProduct).GetPropertyNames(
                            nameof(ExportableProduct.Properties),
                            $"{nameof(ExportableProduct.Properties)}.{nameof(Property.Values)}",
                            $"{nameof(ExportableProduct.Properties)}.{nameof(Property.Attributes)}",
                            $"{nameof(ExportableProduct.Properties)}.{nameof(Property.DisplayNames)}",
                            $"{nameof(ExportableProduct.Properties)}.{nameof(Property.ValidationRules)}",
                            nameof(ExportableProduct.Assets),
                            nameof(ExportableProduct.Links),
                            nameof(ExportableProduct.SeoInfos),
                            nameof(ExportableProduct.Reviews),
                            nameof(ExportableProduct.Associations),
                            nameof(ExportableProduct.ReferencedAssociations),
                            nameof(ExportableProduct.Outlines),
                            nameof(ExportableProduct.Images)))
                        .WithTabularMetadata(typeof(ExportableProduct).GetPropertyNames()));

                registrar.RegisterType(
                    ExportedTypeDefinitionBuilder.Build<ExportableCatalogFull, CatalogFullExportDataQuery>()
                        .WithDataSourceFactory(appBuilder.ApplicationServices.GetService<ICatalogExportPagedDataSourceFactory>())
                        .WithMetadata(new ExportedTypeMetadata { PropertyInfos = Array.Empty<ExportedTypePropertyInfo>() })
                        .WithRestrictDataSelectivity());
            }

            #endregion Register types for generic Export

            #region BulkActions

            if (ModuleService.IsInstalled(BulkActionsModuleId))
            {
                AbstractTypeFactory<BulkActionContext>.RegisterType<CategoryChangeBulkActionContext>();
                AbstractTypeFactory<BulkActionContext>.RegisterType<PropertiesUpdateBulkActionContext>();

                RegisterBulkAction(nameof(CategoryChangeBulkAction), nameof(CategoryChangeBulkActionContext));
                RegisterBulkAction(nameof(PropertiesUpdateBulkAction), nameof(PropertiesUpdateBulkActionContext));
            }

            #endregion BulkActions
        }

        public void Uninstall()
        {
            // Method intentionally left empty.
        }

        public Task ExportAsync(Stream outStream, ExportImportOptions options, Action<ExportImportProgressInfo> progressCallback, CancellationToken cancellationToken)
            => _appBuilder.ApplicationServices.GetRequiredService<CatalogExportImport>().DoExportAsync(outStream, options, progressCallback, cancellationToken);

        public Task ExportAsync(Stream outStream, IExportBinaryDataWriter binaryDataWriter, ExportImportOptions options, Action<ExportImportProgressInfo> progressCallback, CancellationToken cancellationToken)
            => _appBuilder.ApplicationServices.GetRequiredService<CatalogExportImport>().DoExportAsync(outStream, binaryDataWriter, options, progressCallback, cancellationToken);

        public Task ImportAsync(Stream inputStream, ExportImportOptions options, Action<ExportImportProgressInfo> progressCallback, CancellationToken cancellationToken)
            => _appBuilder.ApplicationServices.GetRequiredService<CatalogExportImport>().DoImportAsync(inputStream, options, progressCallback, cancellationToken);

        public Task ImportAsync(Stream inputStream, IImportBinaryDataReader binaryDataReader, ExportImportOptions options, Action<ExportImportProgressInfo> progressCallback, CancellationToken cancellationToken)
            => _appBuilder.ApplicationServices.GetRequiredService<CatalogExportImport>().DoImportAsync(inputStream, binaryDataReader, options, progressCallback, cancellationToken);

        private void RegisterBulkAction(string name, string contextTypeName)
        {
            var dataSourceFactory = _appBuilder.ApplicationServices.GetService<IDataSourceFactory>();
            var actionFactory = _appBuilder.ApplicationServices.GetService<IBulkActionFactory>();
            var permissions = new[] { ModuleConstants.Security.Permissions.CategoryChange, ModuleConstants.Security.Permissions.PropertiesUpdate };
            var applicableTypes = new[] { nameof(CatalogProduct) };

            var provider = new BulkActionProvider(
                name,
                contextTypeName,
                applicableTypes,
                dataSourceFactory,
                actionFactory,
                permissions);

            var actionProviderStorage = _appBuilder.ApplicationServices.GetService<IBulkActionProviderStorage>();
            actionProviderStorage.Add(provider);
        }
    }
}
