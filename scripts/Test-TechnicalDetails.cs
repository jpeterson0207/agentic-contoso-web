#:project ..\src\Contoso.Web\Contoso.Web.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Contoso.Web.Pages.Products;
using Contoso.Web.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    ApplicationName = typeof(DetailsModel).Assembly.GetName().Name,
    ContentRootPath = Path.GetFullPath(@"src\Contoso.Web")
});
builder.Services.AddRazorPages();
await using var app = builder.Build();
app.MapStaticAssets();
app.MapRazorPages();
using var scope = app.Services.CreateScope();
using var handler = new TechnicalDetailsFixtureHandler();
using var http = new HttpClient(handler) { BaseAddress = new Uri("https://cms.example.test/") };
var client = new CatalogClient(http);
var id = Guid.Parse("11111111-1111-4111-8111-111111111111");
var description = "<script>alert('description')</script>\nSecond line & text";
var completeRow = """{"content":{"contentType":"productTechnicalDetail","properties":{"specLabel":"Weight <label>","specValue":"2 kg & <script>alert('value')</script>\nPacked"}},"settings":null}""";
var incompleteRows = """null,{},{"content":null},{"content":{}},{"content":{"properties":null}},{"content":{"properties":{}}},{"content":{"properties":{"specLabel":"  ","specValue":"Ignored"}}},{"content":{"properties":{"specLabel":"Ignored","specValue":null}}}""";
var fixtures = new[]
{
    new TechnicalFixture("omitted", "", 0),
    new TechnicalFixture("null", ""","technicalDetails":null""", 0),
    new TechnicalFixture("empty object", ""","technicalDetails":{}""", 0),
    new TechnicalFixture("null items", ""","technicalDetails":{"items":null}""", 0),
    new TechnicalFixture("empty items", ""","technicalDetails":{"items":[]}""", 0),
    new TechnicalFixture("incomplete rows", ""","technicalDetails":{"items":[""" + incompleteRows + "]}", 0),
    new TechnicalFixture("ordered duplicate rows", ""","technicalDetails":{"items":[""" + completeRow + "," + incompleteRows
        + """,{"content":{"properties":{"specLabel":"Material","specValue":"Aluminum"}}},""" + completeRow + "]}", 3),
    new TechnicalFixture("wrong block type", ""","technicalDetails":"not a block list" """, 0, Invalid: true),
    new TechnicalFixture("wrong items type", ""","technicalDetails":{"items":{}}""", 0, Invalid: true),
    new TechnicalFixture("wrong value type", ""","technicalDetails":{"items":[{"content":{"properties":{"specLabel":"Weight","specValue":42}}}]}""", 0, Invalid: true)
};

foreach (var fixture in fixtures)
{
    var json = $$$"""
        {"id":"{{{id}}}","contentType":"product","properties":{"productName":"Technical fixture","sku":"TEST-TECH","description":{{{JsonSerializer.Serialize(description)}}},"price":12.50,"category":"Fixture","productImage":{"url":"/media/sample.webp"}{{{fixture.DetailsJson}}}}}
        """;
    foreach (var isCatalog in new[] { false, true })
    {
        handler.Json = isCatalog ? $$"""{"total":1,"items":[{{json}}]}""" : json;
        var rejected = false;
        try
        {
            var product = isCatalog
                ? (await client.GetProductsAsync(1, CancellationToken.None)).Items[0]
                : await client.GetProductAsync(id, CancellationToken.None);
            Assert(product is not null, $"{fixture.Name}: product disappeared.");
            var properties = product!.Properties;
            var rows = properties.TechnicalDetailRows.ToList();
            Assert(rows.Count == fixture.RowCount, $"{fixture.Name}: wrong usable row count.");
            Assert(properties is { Sku: "TEST-TECH", Price: 12.50m, Category: "Fixture" }
                && properties.Description == description
                && properties.ProductImage?.Url == "https://cms.example.test/media/sample.webp",
                $"{fixture.Name}: existing product fields or image resolution changed.");
            if (rows.Count > 0)
            {
                Assert(rows.Select(row => row.SpecLabel).SequenceEqual(["Weight <label>", "Material", "Weight <label>"]),
                    "CMS order or duplicate labels changed.");
                Assert(rows[0].SpecValue == "2 kg & <script>alert('value')</script>\nPacked",
                    "Specification text or line breaks changed.");
            }
        }
        catch (JsonException)
        {
            rejected = true;
        }
        Assert(rejected == fixture.Invalid, $"{fixture.Name}: wrong invalid-data behavior.");
    }

    handler.Json = json;
    var model = CreateModel();
    await model.OnGetAsync(id, CancellationToken.None);
    var markup = await RenderAsync(model);
    if (fixture.Invalid)
    {
        Assert(model.Response.StatusCode == 503 && model.CmsUnavailable
            && markup.Contains("This product is temporarily unavailable")
            && !markup.Contains("data-product-tabs"), $"{fixture.Name}: invalid CMS data must remain unavailable.");
        continue;
    }

    Assert(model.Response.StatusCode == 200 && !model.CmsUnavailable, $"{fixture.Name}: missing optional details caused an error.");
    Assert(markup.Contains(HtmlEncoder.Default.Encode(description)) && !markup.Contains("<script>alert"),
        $"{fixture.Name}: description was not HTML-encoded.");
    Assert(markup.Contains("id=\"product-description-panel\"") && markup.Contains("id=\"product-technical-details-panel\"")
        && !markup.Contains("role=\"tab\"") && !markup.Contains("role=\"tabpanel\""),
        "Both labelled sections must render before JavaScript enhancement.");
    Assert(markup.Contains("data-product-tab-list hidden") && !markup.Contains("class=\"product-panel\" hidden"),
        "Without JavaScript the tab controls must be hidden and content must remain visible.");
    Assert(markup.Contains("Back to the catalog") && markup.Contains("TEST-TECH")
        && markup.Contains("$12.50") && markup.Contains("alt=\"Technical fixture\"")
        && markup.Contains("https://cms.example.test/media/sample.webp"),
        "Existing detail-page features changed.");
    Assert(markup.Contains("Technical details are not available for this product.") == (fixture.RowCount == 0),
        $"{fixture.Name}: incorrect missing-details fallback.");
    if (fixture.RowCount > 0)
    {
        var encodedLabel = HtmlEncoder.Default.Encode("Weight <label>");
        var encodedValue = HtmlEncoder.Default.Encode("2 kg & <script>alert('value')</script>\nPacked");
        Assert(markup.Contains($"<dt>{encodedLabel}</dt>") && markup.Contains($"<dd>{encodedValue}</dd>")
            && markup.IndexOf(encodedLabel, StringComparison.Ordinal) < markup.IndexOf("<dt>Material</dt>", StringComparison.Ordinal)
            && markup.LastIndexOf(encodedLabel, StringComparison.Ordinal) > markup.IndexOf("<dt>Material</dt>", StringComparison.Ordinal),
            "Technical rows must preserve encoding, order and duplicates.");
    }
    if (args is [var snapshotDirectory])
    {
        var snapshot = Regex.Replace(markup, """<link rel="stylesheet" href="/css/site.css[^"]*" />""",
            _ => $"<style>{File.ReadAllText(@"src\Contoso.Web\wwwroot\css\site.css")}</style>");
        snapshot = Regex.Replace(snapshot, """<script src="/js/product-tabs.js[^"]*" defer></script>""",
            _ => $"<script>{File.ReadAllText(@"src\Contoso.Web\wwwroot\js\product-tabs.js")}</script>");
        snapshot = snapshot.Replace("https://cms.example.test/media/sample.webp", "data:image/gif;base64,R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7");
        await File.WriteAllTextAsync(Path.Combine(snapshotDirectory, $"{fixture.Name.Replace(' ', '-')}.html"), snapshot);
    }
}

foreach (var missingDescription in new string?[] { null, "", "  " })
{
    handler.Json = JsonSerializer.Serialize(new
    {
        id,
        contentType = "product",
        properties = new { productName = "No description", sku = "TEST-EMPTY", description = missingDescription, price = 1 }
    });
    var model = CreateModel();
    await model.OnGetAsync(id, CancellationToken.None);
    Assert((await RenderAsync(model)).Contains("Description is not available for this product."),
        "Blank or absent description must use the agreed fallback.");
}

foreach (var status in new[] { HttpStatusCode.NotFound, HttpStatusCode.ServiceUnavailable })
{
    handler.Status = status;
    var model = CreateModel();
    await model.OnGetAsync(id, CancellationToken.None);
    var markup = await RenderAsync(model);
    Assert(model.Response.StatusCode == (int)status && !markup.Contains("data-product-tabs")
        && markup.Contains(status == HttpStatusCode.NotFound ? "Product not found" : "This product is temporarily unavailable"),
        "Published API 404/unavailable behavior changed.");
}

handler.Status = HttpStatusCode.OK;
handler.ThrowRequestException = true;
var unavailable = CreateModel();
await unavailable.OnGetAsync(id, CancellationToken.None);
Assert(unavailable.Response.StatusCode == 503 && (await RenderAsync(unavailable)).Contains("This product is temporarily unavailable"),
    "Unreachable CMS must return the existing friendly 503.");

Console.WriteLine($"PASS: {fixtures.Length} technical-detail fixtures through catalog/detail deserialization and in-process Razor rendering; encoding, fallbacks and 404/503 behavior preserved. No services started or contacted.");

DetailsModel CreateModel() => new(client, NullLogger<DetailsModel>.Instance)
{
    PageContext = new PageContext
    {
        HttpContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider }
    }
};

async Task<string> RenderAsync(DetailsModel model)
{
    var context = model.HttpContext;
    context.Request.Scheme = "http";
    context.Request.Host = new HostString("localhost", 5100);
    context.SetEndpoint(new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(), "Fixture"));
    var actionContext = new ActionContext(context, new RouteData(), new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor());
    actionContext.RouteData.Values["page"] = "/Products/Details";
    var engine = scope.ServiceProvider.GetRequiredService<IRazorViewEngine>();
    var result = engine.GetView(null, "/Pages/Products/Details.cshtml", true);
    var view = result.View ?? throw new InvalidOperationException("Could not locate compiled product detail page.");
    using var writer = new StringWriter();
    var viewData = new ViewDataDictionary<DetailsModel>(new EmptyModelMetadataProvider(), new ModelStateDictionary()) { Model = model };
    model.PageContext.ViewData = viewData;
    if (view is RazorView { RazorPage: Page page })
    {
        page.PageContext = model.PageContext;
    }
    var tempData = new TempDataDictionary(context, scope.ServiceProvider.GetRequiredService<ITempDataProvider>());
    await view.RenderAsync(new ViewContext(actionContext, view, viewData, tempData, writer, new HtmlHelperOptions()));
    return writer.ToString();
}

static void Assert(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

sealed record TechnicalFixture(string Name, string DetailsJson, int RowCount, bool Invalid = false);

sealed class TechnicalDetailsFixtureHandler : HttpMessageHandler
{
    public string Json { get; set; } = "";
    public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
    public bool ThrowRequestException { get; set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => ThrowRequestException
            ? throw new HttpRequestException("Fixture CMS is unreachable.")
            : Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(Json, Encoding.UTF8, "application/json") });
}
