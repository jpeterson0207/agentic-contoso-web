using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Contoso.Web.Services;

public sealed class CatalogClient(HttpClient http)
{
    public const int PageSize = 12;

    public async Task<ProductPage> GetProductsAsync(int pageNumber, CancellationToken cancellationToken)
    {
        var skip = checked((pageNumber - 1) * PageSize);
        var page = await http.GetFromJsonAsync<ProductPage>(
            $"umbraco/delivery/api/v2/content?filter=contentType:product&sort=name:asc&skip={skip}&take={PageSize}",
            cancellationToken) ?? throw new JsonException("The CMS returned an empty catalog response.");
        if (page.Total < 0 || page.Items is null || page.Items.Any(product => !HasProductDetails(product)))
        {
            throw new JsonException("The CMS returned an invalid catalog response.");
        }

        return page with { Items = page.Items.Select(WithImageUrl).ToList() };
    }

    public async Task<Product?> GetProductAsync(Guid id, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync($"umbraco/delivery/api/v2/content/item/{id}", cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        var product = await response.Content.ReadFromJsonAsync<Product>(cancellationToken)
            ?? throw new JsonException("The CMS returned an empty product response.");
        if (product.ContentType != "product")
        {
            return null;
        }

        return HasProductDetails(product) ? WithImageUrl(product) : throw new JsonException("The CMS returned invalid product details.");
    }

    private Product WithImageUrl(Product product)
    {
        var url = product.Properties.ProductImage?.Url;
        if (string.IsNullOrWhiteSpace(url))
        {
            return product;
        }

        if (!Uri.TryCreate(http.BaseAddress, url, out var imageUri)
            || (imageUri.Scheme != Uri.UriSchemeHttp && imageUri.Scheme != Uri.UriSchemeHttps)
            || !string.IsNullOrEmpty(imageUri.UserInfo))
        {
            throw new JsonException("The CMS returned an invalid product image URL.");
        }

        return product with { ImageUrl = imageUri.AbsoluteUri };
    }

    private static bool HasProductDetails(Product? product) => product is { Properties: not null, ContentType: "product" }
        && product.Id != Guid.Empty
        && !string.IsNullOrWhiteSpace(product.Properties.ProductName)
        && !string.IsNullOrWhiteSpace(product.Properties.Sku)
        && HasTechnicalDetails(product.Properties.TechnicalDetails);

    private static bool HasTechnicalDetails(ProductTechnicalDetails? details) => details is null
        || details.Items is not null && details.Items.All(item =>
            item is { Content: { ContentType: "productTechnicalDetail", Properties: { } properties } }
            && !string.IsNullOrWhiteSpace(properties.SpecLabel)
            && !string.IsNullOrWhiteSpace(properties.SpecValue));
}

public sealed record ProductPage(int Total, List<Product> Items);

public sealed record Product(Guid Id, string ContentType, ProductProperties Properties)
{
    [JsonIgnore]
    public string? ImageUrl { get; init; }
}

public sealed record ProductProperties(string ProductName, string Sku, string? Description, decimal Price, string? Category,
    ProductImage? ProductImage = null, ProductTechnicalDetails? TechnicalDetails = null);

public sealed record ProductImage(string? Url);

public sealed record ProductTechnicalDetails([property: JsonRequired] List<ProductTechnicalDetail> Items);

public sealed record ProductTechnicalDetail(ProductTechnicalDetailContent Content);

public sealed record ProductTechnicalDetailContent(string ContentType, ProductTechnicalDetailProperties Properties);

public sealed record ProductTechnicalDetailProperties(string SpecLabel, string SpecValue);
