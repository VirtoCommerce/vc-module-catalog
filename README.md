# Virto Commerce Catalog Module

[![CI status](https://github.com/VirtoCommerce/vc-module-catalog/workflows/Module%20CI/badge.svg?branch=dev)](https://github.com/VirtoCommerce/vc-module-catalog/actions?query=workflow%3A"Module+CI") [![Quality gate](https://sonarcloud.io/api/project_badges/measure?project=VirtoCommerce_vc-module-catalog&metric=alert_status&branch=dev)](https://sonarcloud.io/dashboard?id=VirtoCommerce_vc-module-catalog) [![Reliability rating](https://sonarcloud.io/api/project_badges/measure?project=VirtoCommerce_vc-module-catalog&metric=reliability_rating&branch=dev)](https://sonarcloud.io/dashboard?id=VirtoCommerce_vc-module-catalog) [![Security rating](https://sonarcloud.io/api/project_badges/measure?project=VirtoCommerce_vc-module-catalog&metric=security_rating&branch=dev)](https://sonarcloud.io/dashboard?id=VirtoCommerce_vc-module-catalog) [![Sqale rating](https://sonarcloud.io/api/project_badges/measure?project=VirtoCommerce_vc-module-catalog&metric=sqale_rating&branch=dev)](https://sonarcloud.io/dashboard?id=VirtoCommerce_vc-module-catalog)

The Catalog module presents the ability to add items to your e-commerce store.  It can be electronics, groceries, digital content or anything else. Items can be grouped into categories and catalogs. The item grouping is individual depending on the stock size, item types, vendors, etc.

The Catalog Module supports two types of catalogs - master and virtual.

![Catalog Overview](docs/media/catalog-overview-2021.png)

## Key features
* Master and Virtual catalogs
* Multiple languages
* Multiple currencies
* Physical and Digital products
* Subscription products
* SEO Information
* Product Variations
* Product & Category attributes
* Flexible properties inheritance
* Sort and filter product listing based on any attribute
* Associations 
* Personalization
* Categories taxonomy
* Full-text search engine
* Enterprise ready - supports millions of the products
* Catalog management with an AI agent (MCP)

## Configuration

The module's behavior can be tuned through Platform Settings (**Settings > Catalog**). All settings are optional; the values listed below are the defaults applied when a setting is left unchanged.

### General

| Setting | Type | Default | Description |
|---------|------|---------|-------------|
| `Catalog.ImageCategories` | String (dictionary) | — | Dictionary of possible image category options for catalog items. |
| `Catalog.AssociationGroups` | String (dictionary) | — | Product association group names. |
| `Catalog.EditorialReviewTypes` | String (dictionary) | `QuickReview` | Dictionary of possible description types for an item. |
| `Catalog.CategoryDescriptionTypes` | String (dictionary) | `QuickReview` | Dictionary of possible description types for a category. |
| `Catalog.UseSeoDeduplication` | Boolean | `false` | Enable/disable detection of SEO duplicates. |
| `Catalog.Search.EventBasedIndexation.Enable` | Boolean | `true` | Enable/disable automatic background indexing of catalog entities whenever they are changed. |
| `Catalog.ProductConfigurationMaximumFiles` | Positive integer | `5` | Maximum number of files allowed in a product configuration section. |
| `Catalog.BrandStoreSetting.BrandsEnabled` | Boolean | `false` | Enable/disable the Brands page on the storefront. Store-level, public. |
| `Catalog.BrandStoreSetting.BrandCatalogId` | String | — | Catalog ID used for brands. Store-level. |
| `Catalog.BrandStoreSetting.BrandPropertyName` | String | — | Property name used for the brand. Store-level. |

### Search

| Setting | Type | Default | Description |
|---------|------|---------|-------------|
| `Catalog.Search.UseCatalogIndexedSearchInManager` | Boolean | `true` | Enable/disable indexed search (with advanced syntax) for the Catalog module in the back office. |
| `Catalog.Search.UseFullObjectIndexStoring` | Boolean | `false` | Enable/disable storing serialized catalog objects in the index and returning them in search results. |
| `Catalog.Search.IndexLinkPriorityFields` | Boolean | `true` | Enable/disable indexing of fields used to calculate the priority of linked objects in search results. |
| `Catalog.Search.DefaultAggregationSize` | Integer | `25` | Size for aggregations when not defined in the store's aggregation properties. Set to `0` for unlimited size. |
| `VirtoCommerce.Search.IndexingJobs.IndexationDate.Product` | Date/time | — | Date and time the product indexing task starts. |
| `VirtoCommerce.Search.IndexingJobs.IndexationDate.Category` | Date/time | — | Date and time the category indexing task starts. |
| `Catalog.BrowseFilters.FilteredBrowsing` | JSON | — | Per-store faceted browsing filter configuration. Edited through the *Filtering properties* widget on the store page. Store-level. |
| `Catalog.BrowseFilters.FilteredBrowsingMigrated` | Boolean | `false` | Internal flag marking that legacy filtered-browsing configuration has been migrated. Hidden; not intended for manual editing. |
| `Catalog.Search.BarcodeScannerEnabled` | Boolean | `true` | Show the barcode scanner button in the storefront search bar. Store-level, public. See [Barcode scanner search](#barcode-scanner-search). |
| `Catalog.Search.BarcodeSearchFields` | JSON | — | Product index fields a scanned code is matched against; empty/`null` means full-text search. Edited through the *Search configuration → Barcode scanner* widget on the store page. Store-level, public. See [Barcode scanner search](#barcode-scanner-search). |
| `Catalog.Search.ProductSortings` | JSON | — | Per-store product sorting ("sort by") options — admin overrides of the built-in orderings plus any custom orderings. `null` means "use the code defaults". Edited through the *Search configuration → Sorting* widget on the store page. Store-level. See [Configurable product sorting](#configurable-product-sorting). |

### Backup & Restore

These settings tune the module's backup/restore (export/import) pipeline. The defaults preserve the previous hard-coded behavior.

| Setting | Type | Default | Description |
|---------|------|---------|-------------|
| `Catalog.BackupRestore.BatchSize` | Positive integer | `50` | Number of records saved per batch during catalog export and import. Lower values reduce memory usage; higher values improve throughput. |
| `Catalog.BackupRestore.ErrorPolicy` | String (`Stop`, `SkipBatch`, `SkipItem`) | `SkipItem` | Behavior when a batch fails to save during import: `Stop` aborts the module import, `SkipBatch` skips the whole failed batch, `SkipItem` retries items one-by-one and skips only the failing rows. |

## Configurable product sorting

Product sort options ("sort by") for category browsing and search are **store-configurable and code-extensible** rather than hard-coded. Category managers control which orderings shoppers see, their labels (localizable), their order, and which one is the default.

### How it works

- **Code-first resolvers are the source of truth for which orderings exist.** Each ordering is an `IProductSortingResolver` registered in DI. The seven built-ins (Featured, A–Z, Z–A, Price low→high / high→low, Date new→old / old→new) ship as code, so they exist in every environment with no seeding and no migration. `Featured` resolves to `__score:desc;priority:desc;id:asc`.
- **The store-level setting holds only overrides, not the source of truth.** `Catalog.Search.ProductSortings` (JSON, store-level) stores admin **deltas** keyed by `code` (renamed label / changed order / hidden / edited clauses) plus any admin-authored **custom** orderings. `null`/empty means "use the code defaults", so changes to a resolver's code defaults flow through to untouched fields.
- **Composition.** `IProductSortingService` merges the resolvers with the stored deltas into the effective list. Two orthogonal per-resolver gate flags govern overriding: `AllowOverride` (admin may change name/order/visibility) and `IsExpressionEditable` (admin may edit the sort clauses), both default `true`. Setting either to `false` in code is a no-migration "kill switch" that forces the code value.
- **Default ordering** is the first visible ordering (there is no stored `IsDefault`); an empty incoming `sort` resolves to it.

### Configuring in the admin UI

Open **Store → Search configuration → Sorting**. Drag to reorder (the first visible row is the default), toggle visibility, rename (with per-language localization), edit the sort clauses, and add/remove custom orderings. The system `code` is the stable key used by the API and the storefront `?sort=` URL, so it can be set only when an ordering is created.

> **Note on persisted order.** Reordering and saving stores explicit `order` values for the orderings. For a resolver whose code `Info.Order` does not equal its position in the default-sorted list, the saved value (a contiguous list index) won't match the code default, so an order-only delta remains in `Catalog.Search.ProductSortings` even after the list is dragged back to the default arrangement — the setting does not return to empty once a reorder has been saved. This is expected behavior, not a defect: the saved list is the admin's persisted intent, the stored values still produce the same displayed order (in both the admin and the storefront), and an admin override always wins over the code `Info.Order` until the ordering is changed again.

### Extending from code

Contribute a new ordering by registering a resolver — no admin action, no DB seeding, no migration:

```csharp
public class VendorAscendingProductSortingResolver : AbstractExpressionProductSortingResolver
{
    public override string Code => "vendor-ascending";
    public override ProductSortingInfo Info { get; } = new() { Name = "Vendor (A-Z)", Order = 35 };
    protected override string DefaultExpression => "vendor:asc"; // logical expression; bound to the physical index field downstream
}

// in Module.Initialize:
serviceCollection.AddSingleton<IProductSortingResolver, VendorAscendingProductSortingResolver>();
```

For an ordering whose expression depends on the request (e.g. a different order per category), implement `IProductSortingResolver` directly and compute the expression in `GetSortExpression(ProductSortingContext context)` (the context carries store, catalog, current category/outline, currency, culture, keyword, filter and facet).

### API

- **REST (admin):** `GET`/`PUT api/catalog/product-sortings/store/{storeId}` (plus `GET .../fields` for the clause-field picker, derived from the product index schema). Guarded by the `catalog:BrowseFilters:Read` / `catalog:BrowseFilters:Update` permissions.
- **GraphQL (storefront):** the `products` connection exposes `sortings { id name isDefault selected }`. An empty `sort` applies the store default, a known `code` applies that ordering, and an unknown token / raw expression passes through to the search engine unchanged.

## Barcode scanner search

The storefront search bar can scan a barcode with the device camera. Each store decides whether the scanner button is
shown at all and how a scanned code is matched: by **full-text search** (the default, the scanned value is searched in
the whole product text) or by an **exact match** on selected product index fields.

### Configuring in the admin UI

Open **Store → Search configuration → Barcode scanner**:

- **Enable barcode scanner in the storefront** — hides/shows the scanner button (`Catalog.Search.BarcodeScannerEnabled`).
- **Match scanned code by** — *Full-text search* or *Exact match on selected fields*.
- The field picker offers only fields that exist in the **product search index**: the built-in `code` (SKU), `gtin` and
  `manufacturerPartNumber` (MPN) plus every **short text** catalog property of type *Product* or *Variation*. Free text
  is not accepted and the server re-validates the selection on save. A previously saved field that is no longer in the
  index is shown with a *missing from index* badge and is removed from the selection as soon as any field or the
  match mode is changed, so it is never saved again.

`Catalog.Search.BarcodeSearchFields` is meant to be edited through this widget, which is the only place that validates
the selection against the live product index schema. Values written directly through the generic settings API are not
validated: an unknown field name is stored as-is and simply matches nothing (the widget then shows it as *missing from
index* and drops it from the selection at the first change).

### Filling barcode data

- **GTIN** — the packaging barcode: UPC, EAN, ISBN or JAN.
- **MPN** — the manufacturer part number.
- **SKU** — the product code.
- Any other code, or several codes of the same kind: create a **short text** catalog property for products or variations
  (long text is not indexed as a filterable field) and select it in the blade. Mark the property **multi-value** to store
  several codes in one property — the term filter matches any of its values.
- Several *kinds* of code (e.g. GTIN and a custom property) can be selected at once; they are matched with OR.
- Products must be **re-indexed** after the values or the property definitions change. Matching is exact: the
  scanned value must equal the stored value.

### How the storefront searches

The storefront sends the scanned value as the `barcode:"<value>"` filter of the `products` GraphQL query. The XCatalog
module expands that virtual filter into a term filter over the configured fields (OR across them, variations included);
with no configured field the scanned value stays an ordinary full-text keyword.

That expansion lives in the **XCatalog** module, not here: this module owns the settings, the REST API and the admin UI
only. Because of that cross-repo dependency the changes must be merged in the order catalog -> x-catalog -> storefront
theme.

### API

- **REST (admin):** `GET`/`PUT api/catalog/barcode-search/store/{storeId}` (plus `GET .../store/{storeId}/fields` for the
  field picker, derived from the product index schema). Guarded by the `catalog:BrowseFilters:Read` /
  `catalog:BrowseFilters:Update` permissions; saving an unknown field returns `400`.
- **Storefront:** both settings are public, so they are exposed as store module settings and drive the scanner button
  and the matching mode.

## Catalog management with an AI agent (MCP)

With the [MCP module](https://github.com/VirtoCommerce/vc-module-mcp) installed (an optional dependency), an AI assistant connected to the platform's `/admin/mcp` endpoint sets up catalogs, adds and updates products from rows, uploads their images and keeps products on sale. It sees a store's products as the storefront does, from the search index, and checks each product with every installed part of a product's setup: Catalog's content, category and flags, and the price and stock that the Pricing and Inventory modules add. A person sees only the catalogs and stores their permissions allow, including permissions limited to catalogs with `SelectedCatalogScope` and to stores with `StoreSelectedScope`.

| Tool | What it does |
|------|--------------|
| `get_catalog_overview` | Start here: the stores the user manages, each with its catalog, the physical catalogs it sells products of, and exact search-index figures of its products: in the index, listed, hidden, outside their dates. |
| `get_catalog_structure` | A catalog's category tree, level by level, with the categories linked into it and the properties each category adds. |
| `get_virtual_catalog` | A virtual catalog's own categories, each with the categories and products it links. |
| `search_products` | A store's products in the search index, by keyword or category, a page at a time, with whether customers can buy each one. |
| `get_product` | One product in the shape `save_products` takes, with each installed part's section, such as its prices and stock; whether it can be bought, and the findings that say why not and how to fix it. |
| `find_products_not_for_sale` | The products customers cannot buy, and why: up to 100 named SKUs, or one window of a store's products per call. |
| `setup_catalog` | Sets up a physical catalog's category tree and its categories' properties. What exists stays, so a repeat changes nothing. |
| `apply_catalog_changes` | Adds, renames, moves and removes categories, and adds, changes and removes properties, in one call. The preview of a removal says what it deletes. |
| `create_virtual_catalog` | Creates a virtual catalog: its own categories, and links that bring categories and products of physical catalogs into it without copying them. |
| `apply_virtual_catalog_changes` | Changes a virtual catalog's own categories and its links. |
| `save_products` | Adds and updates a store's products by SKU, from rows that also carry the sections of the other parts, such as `price` and `stock`. Up to 5,000 rows a call, with their count stated. |
| `upload_product_image` | Uploads one image for a SKU, which `save_products` then links: JPEG, PNG, GIF or WebP, up to 10 MB. It changes no product, so it needs no approval. |
| `delete_products` | Deletes products by SKU, each with its variations, prices and stock. |
| `take_products_off_sale` | Hides products, or keeps them listed but not buyable. Nothing is deleted. |
| `put_products_on_sale` | Makes products active and buyable, and refuses each one that something else keeps from being bought, with the reasons. |

Every change waits in Agent approvals until a person with `mcp:approve` approves it, except `upload_product_image`. A dry run returns the same preview and changes nothing, and refuses what the save would refuse. `save_products`, `delete_products` and the two sale tools run as a background job after approval: the MCP module's `get_job_status` follows the job and returns its result, which names every refused row. An approved change runs as its approver and carries out only what both the requester and the approver may do; its answer, which the requester reads too, names nothing only the approver may read. The storefront shows a change after the search index updates, and the answers say so.

With the Inventory module, the toolset also has `list_fulfillment_centers` and `set_up_fulfillment_center`. In the store admin toolset of the [Store module](https://github.com/VirtoCommerce/vc-module-store), Catalog owns two parts of a store's setup: `catalog`, the store's catalog, and `filtering`, the storefront's filters on the store's category and search pages: `"filtering": { "filters": [ ... ] }`, the complete list in the order shown, each a value filter (`{ "property": "Brand" }`), a `range` on a number, integer or measure property, or a `price_range` in a currency of the store.

A file of rows or an image on the user's computer reaches the tools whole through a client hook, such as the sample [Claude Code hook](samples/claude-code-file-hook).

### The role

**Catalog manager (AI agents)** builds and keeps catalogs through an AI agent: sets a catalog up, changes categories and properties, adds and changes products with their prices and stock, links them in virtual catalogs, and puts them on sale or takes them off. The MCP module's **Agent setup** screen (Configuration → AI agents (MCP) in the Admin Shell) creates the role with one action and shows what it opens on your platform.

Catalog declares these permissions of the role (`CatalogManagerRoleDeclaration`):

```json
["catalog:access", "catalog:read", "catalog:create", "catalog:update", "catalog:delete", "catalog:categories:create", "catalog:categories:link", "catalog:products:create", "catalog:products:link", "catalog:metadata-property:edit", "catalog:dictionary-property:edit", "store:read", "platform:asset:create", "mcp:audit:read"]
```

The modules that plug a part into a product's setup add the part's permissions to the role, so it holds those of the installed modules only: Catalog's own `product` part adds `catalog:products:read` and `catalog:products:update`, Pricing's `price` part `pricing:read` and `pricing:update`, and Inventory's `stock` part `inventory:read` and `inventory:update`. Pricing adds `pricing:access` and `pricing:create`, and Inventory `inventory:access`, `inventory:fulfillment:read` and `inventory:fulfillment:edit`, which their parts do not name.

`catalog:read` opens the read tools, and `store:read`, the store whose catalog the agent works in, the overview and every product tool; `catalog:categories:create` opens `setup_catalog`, `catalog:update` the tools that change catalogs and products, `catalog:create` `create_virtual_catalog`, `catalog:delete` `delete_products`, and `platform:asset:create` `upload_product_image`. Each object is then checked as the REST API checks it, on its own catalog: categories and products with their own permissions, each falling back to the catalog permission of the same verb. Adding a product needs `catalog:products:create` itself, and a link in a virtual catalog `catalog:categories:link` or `catalog:products:link`. A property's settings need `catalog:metadata-property:edit`, and its dictionary values `catalog:dictionary-property:edit`. The `pricing` and `inventory` permissions read and save a row's prices and stock, and `pricing:create` adds a price list when none reaches the store. `inventory:fulfillment:read` and `inventory:fulfillment:edit` open Inventory's two tools; linking a center to a store also needs `store:update`. `catalog:access`, `pricing:access`, `inventory:access` and `mcp:audit:read` open the screens the answers link to and the **Agent audit log**.

Limit the catalog permissions to some catalogs (`SelectedCatalogScope`) and `store:read` to some stores (`StoreSelectedScope`) to let the agent work with those only. `catalog:create`, the two property permissions and Pricing's permissions count only when granted globally. A store's filters (`filtering`) need `catalog:BrowseFilters:Read` and `catalog:BrowseFilters:Update`, which the store administrator's role in the Store module has. A role that Agent setup creates holds its permissions for every catalog and store; limit them in Security > Roles. An approver holds the MCP module's **Agent approver** role together with this one, because an approved change runs as the approver.

### An example routine: adding products to a store

The module ships no routines: each person keeps their own in their assistant, for example as a skill. One to copy and adapt:

```text
Add products to a store with the Virto Commerce catalog tools.
1. Read get_catalog_overview and ask me which store. Read get_catalog_structure of the catalog it sells from.
2. Map each product I give you (a list or a file) to a row of save_products: SKU, name, the category by its path,
   properties, description, images, price and stock. Ask me about anything that does not map; never invent a value.
3. Upload each image from my computer with upload_product_image first.
4. Call save_products with dryRun and expected_count. Show me the summary, the examples and every refused row with
   its reason. Fix what I tell you to, and repeat the dry run.
5. When I confirm, call it again without dryRun. It waits in Agent approvals: tell me so. After the approval, follow
   the job with get_job_status and show me its result.
6. When the products are in the search index, check them with find_products_not_for_sale and tell me what still
   keeps any of them from being bought, with the back-office links.
```

### A module's part of a product's setup

A product's setup is made of parts that modules plug into a contract in Catalog.Core: Catalog never references them, and owns the `product` part. `get_product` shows a product in the shape `save_products` takes, each part's section under its name. A module adds its part in its `Initialize`:

```csharp
serviceCollection.AddProductSetupPart<PriceProductSetupPart>();
```

The last registration of a name wins, so a solution overrides a part with its subclass. A part implements `IProductSetupPart` and the duties it covers: `IProductSetupState` (its state, in the shape of its section), `IProductSetupCheck` (what keeps a product from being bought) and `IProductSetupSection` (its section of a product row, planned and applied). `IProductSetupService` runs the parts for a store's products; it checks no permissions, as the tools do.

## Documentation
* [Catalog module user documentation](https://docs.virtocommerce.org/platform/user-guide/catalog/overview/)
* [GraphQL API documentation](https://docs.virtocommerce.org/platform/developer-guide/GraphQL-Storefront-API-Reference-xAPI/Catalog/overview/)
* [View on GitHub](https://github.com/VirtoCommerce/vc-module-catalog)


## References

* [Deployment](https://docs.virtocommerce.org/platform/developer-guide/Tutorials-and-How-tos/Tutorials/deploy-module-from-source-code/)
* [Installation](https://docs.virtocommerce.org/platform/user-guide/modules-installation/)
* [Home](https://virtocommerce.com)
* [Community](https://www.virtocommerce.org)
* [Download latest release](https://github.com/VirtoCommerce/vc-module-catalog/releases/latest)

## License

Copyright (c) Virto Solutions LTD.  All rights reserved.

Licensed under the Virto Commerce Open Software License (the "License"); you
may not use this file except in compliance with the License. You may
obtain a copy of the License at

http://virtocommerce.com/opensourcelicense

Unless required by applicable law or agreed to in writing, software
distributed under the License is distributed on an "AS IS" BASIS,
WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or
implied.
