namespace VirtoCommerce.CatalogModule.MCP.Models;

// An image upload_product_image keeps for a SKU of a store: where, as what, and whether it was new; the tool adds the texts.
public class ProductImageUpload
{
    public string StoreId { get; set; }

    public string Sku { get; set; }

    // The name the image is kept under, which a product row of save_products names in its images.
    public string FileName { get; set; }

    // Its place in the asset store: catalog/uploads/{store}/{sku}/{file name}.
    public string AssetPath { get; set; }

    // JPEG, PNG, GIF or WebP, by the file's first bytes.
    public string Type { get; set; }

    public long SizeBytes { get; set; }

    // ProductImageUploadOutcomes
    public string Outcome { get; set; }

    public string Summary { get; set; }

    // Set when the name sent was cleaned.
    public string Note { get; set; }

    public string NextStep { get; set; }
}
