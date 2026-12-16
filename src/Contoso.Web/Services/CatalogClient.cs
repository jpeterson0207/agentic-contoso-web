using System.Net;
using System.Text.Json;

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

        return page with { Items = page.Items.Select(ResolveProductImage).ToList() };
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

        return HasProductDetails(product) ? ResolveProductImage(product) : throw new JsonException("The CMS returned invalid product details.");
    }

    private Product ResolveProductImage(Product product)
    {
        var image = product.Properties.ProductImage;
        if (string.IsNullOrWhiteSpace(image?.Url))
        {
            return product with { Properties = product.Properties with { ProductImage = null } };
        }

        if (!Uri.TryCreate(http.BaseAddress, image.Url, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || !string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new JsonException("The CMS returned an invalid product image URL.");
        }

        return product with { Properties = product.Properties with { ProductImage = image with { Url = uri.AbsoluteUri } } };
    }

    private static bool HasProductDetails(Product? product) => product is { Properties: not null, ContentType: "product" }
        && product.Id != Guid.Empty
        && !string.IsNullOrWhiteSpace(product.Properties.ProductName)
        && !string.IsNullOrWhiteSpace(product.Properties.Sku);
}

public sealed record ProductPage(int Total, List<Product> Items);

public sealed record Product(Guid Id, string ContentType, ProductProperties Properties);

public sealed record ProductProperties(string ProductName, string Sku, string? Description, decimal Price, string? Category,
    ProductImage? ProductImage = null, ProductTechnicalDetails? TechnicalDetails = null)
{
    public IEnumerable<ProductTechnicalDetailProperties> TechnicalDetailRows =>
        TechnicalDetails?.Items?
            .Select(item => item?.Content?.Properties)
            .OfType<ProductTechnicalDetailProperties>()
            .Where(properties => !string.IsNullOrWhiteSpace(properties.SpecLabel)
                && !string.IsNullOrWhiteSpace(properties.SpecValue)) ?? [];
}

public sealed record ProductImage(string? Url);

public sealed record ProductTechnicalDetails(List<ProductTechnicalDetailItem?>? Items);

public sealed record ProductTechnicalDetailItem(ProductTechnicalDetailContent? Content);

public sealed record ProductTechnicalDetailContent(ProductTechnicalDetailProperties? Properties);

public sealed record ProductTechnicalDetailProperties(string? SpecLabel, string? SpecValue);
