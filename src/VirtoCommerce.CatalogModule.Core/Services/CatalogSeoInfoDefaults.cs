using System.Linq;
using VirtoCommerce.CatalogModule.Core.Extensions;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Seo.Core.Models;

namespace VirtoCommerce.CatalogModule.Core.Services;

// The default SEO records of catalogs, categories and products (the JSON import gives a category its own record and a
// product none), and the products API's preparation of a product. A solution changes it with
// AbstractTypeFactory<CatalogSeoInfoDefaults>.OverrideType.
public class CatalogSeoInfoDefaults
{
    // A catalog without an SEO record gets one in its default language: slug "catalog", title "Catalog".
    public virtual void EnsureSeoInfo(Catalog catalog)
    {
        if (!catalog.SeoInfos.IsNullOrEmpty())
        {
            return;
        }

        var seoInfo = AbstractTypeFactory<SeoInfo>.TryCreateInstance();
        seoInfo.LanguageCode = catalog.Languages.First(x => x.IsDefault).LanguageCode;
        seoInfo.SemanticUrl = "catalog";
        seoInfo.PageTitle = "Catalog";
        catalog.SeoInfos = [seoInfo];
    }

    public virtual void EnsureSeoInfo(CatalogProduct product, Catalog catalog)
    {
        if (!product.SeoInfos.IsNullOrEmpty())
        {
            return;
        }

        var slug = GetSlug(product);

        if (slug.IsNullOrEmpty())
        {
            return;
        }

        var seoInfo = AbstractTypeFactory<SeoInfo>.TryCreateInstance();
        seoInfo.LanguageCode = catalog?.Languages.First(x => x.IsDefault).LanguageCode;
        seoInfo.SemanticUrl = slug;
        product.SeoInfos = [seoInfo];
    }

    public virtual void EnsureSeoInfo(Category category, Catalog catalog)
    {
        if (!category.SeoInfos.IsNullOrEmpty())
        {
            return;
        }

        var slug = category.Name.GenerateSlug();

        if (slug.IsNullOrEmpty())
        {
            return;
        }

        var seoInfo = AbstractTypeFactory<SeoInfo>.TryCreateInstance();
        seoInfo.LanguageCode = catalog?.Languages.First(x => x.IsDefault).LanguageCode;
        seoInfo.SemanticUrl = slug;
        seoInfo.PageTitle = category.Name.SoftTruncate(ModuleConstants.MaxSEOTitleLength);
        category.SeoInfos = [seoInfo];
    }

    // What the products API does to a product before saving it; catalog is null when it was not found.
    public virtual void PrepareProduct(CatalogProduct product, Catalog catalog, bool isNew)
    {
        if (!product.Name.IsNullOrEmpty())
        {
            product.Name = product.Name.Trim();
        }

        if (isNew)
        {
            EnsureSeoInfo(product, catalog);
        }
    }

    protected virtual string GetSlug(CatalogProduct product)
    {
        return (product.Name ?? string.Empty).GenerateSlug();
    }
}
