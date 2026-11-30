namespace VirtoCommerce.CatalogModule.MCP.Models;

// The actions on named products that delete_products, take_products_off_sale and put_products_on_sale run, and the two
// ways of taking a product off sale.
public static class ProductActions
{
    public const string Delete = "delete";
    public const string TakeOffSale = "take_off_sale";
    public const string PutOnSale = "put_on_sale";

    // Inactive: the storefront does not list the product, and the cart refuses it.
    public const string Hidden = "hidden";

    // Listed, but customers cannot buy it.
    public const string NotBuyable = "not_buyable";
}
