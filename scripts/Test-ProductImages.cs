#:project ..\src\Contoso.Web\Contoso.Web.csproj
#:property TargetFramework=net10.0

using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Contoso.Web.Services;

using var handler = new ImageFixtureHandler();
using var http = new HttpClient(handler) { BaseAddress = new Uri("https://cms.example.test/") };
var client = new CatalogClient(http);
var id = Guid.Parse("11111111-1111-4111-8111-111111111111");
var fixtures = new[]
{
    new ImageFixture("omitted", "", null),
    new ImageFixture("null", ",\"productImage\":null", null),
    new ImageFixture("empty object", ",\"productImage\":{}", null),
    new ImageFixture("blank URL", ",\"productImage\":{\"url\":\"  \"}", null),
    new ImageFixture("CMS-relative", ",\"productImage\":{\"url\":\"/media/sample.webp\"}", "https://cms.example.test/media/sample.webp"),
    new ImageFixture("relative path", ",\"productImage\":{\"url\":\"media/sample.webp\"}", "https://cms.example.test/media/sample.webp"),
    new ImageFixture("absolute", ",\"productImage\":{\"url\":\"https://images.example.test/sample.webp?a=1&b=2\"}", "https://images.example.test/sample.webp?a=1&b=2"),
    new ImageFixture("unsafe scheme", ",\"productImage\":{\"url\":\"javascript:alert(1)\"}", null, Invalid: true),
    new ImageFixture("credentials", ",\"productImage\":{\"url\":\"https://user:password@images.example.test/sample.webp\"}", null, Invalid: true)
};

foreach (var fixture in fixtures)
{
    var json = $$$"""
        {"id":"{{{id}}}","contentType":"product","properties":{"productName":"Image fixture","sku":"TEST-IMAGE","description":"Fixture description","price":12.50,"category":"Fixture"{{{fixture.ImageJson}}}}}
        """;
    foreach (var isCatalog in new[] { false, true })
    {
        handler.Json = isCatalog ? $$"""{"total":1,"items":[{{json}}]}""" : json;
        Product? product = null;
        var rejected = false;
        try
        {
            product = isCatalog
                ? (await client.GetProductsAsync(1, CancellationToken.None)).Items[0]
                : await client.GetProductAsync(id, CancellationToken.None);
        }
        catch (JsonException)
        {
            rejected = true;
        }

        Assert(rejected == fixture.Invalid, $"Unexpected rejection behavior for {fixture.Name}.");
        if (!rejected)
        {
            Assert(product is not null && product.Properties.ProductImage?.Url == fixture.Expected,
                $"Incorrect image resolution for {fixture.Name}.");
            Assert(product!.Properties is { Sku: "TEST-IMAGE", Description: "Fixture description", Price: 12.50m },
                "Image handling changed existing product fields.");
        }
    }
}

Console.WriteLine($"PASS: {fixtures.Length} image fixtures through both catalog and detail deserialization; no services contacted.");

static void Assert(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}

sealed record ImageFixture(string Name, string ImageJson, string? Expected, bool Invalid = false);

sealed class ImageFixtureHandler : HttpMessageHandler
{
    public string Json { get; set; } = "";

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(Json, Encoding.UTF8, "application/json")
        });
}
