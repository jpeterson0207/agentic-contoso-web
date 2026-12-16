#:project ..\src\Contoso.Web\Contoso.Web.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Contoso.Web.Pages;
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
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    ApplicationName = typeof(CatalogModel).Assembly.GetName().Name,
    ContentRootPath = Path.GetFullPath(@"src\Contoso.Web")
});
builder.Services.AddRazorPages();
// Expose the real mapped endpoints to link generation without starting a web host.
var routeSources = new List<EndpointDataSource>();
builder.Services.AddSingleton<EndpointDataSource>(_ => new CompositeEndpointDataSource(routeSources));
await using var app = builder.Build();
app.MapStaticAssets();
app.MapRazorPages();
routeSources.AddRange(((IEndpointRouteBuilder)app).DataSources);
using var scope = app.Services.CreateScope();
using var handler = new SearchFixtureHandler { Products = CreateProducts(25) };
using var http = new HttpClient(handler)
{
    BaseAddress = new Uri("https://cms.example.test/"),
    Timeout = Timeout.InfiniteTimeSpan
};
var client = new CatalogClient(http);

var home = new IndexModel { PageContext = CreatePageContext() };
var homeMarkup = await RenderAsync(home, "/Index");
Assert(homeMarkup.Contains("Contoso Outdoors is a fictional outdoor-gear company. Explore our sample catalog of camping and hiking equipment.")
    && !homeMarkup.Contains("data-product-id=")
    && handler.Skips.Count == 0, "Home must render the agreed overview and search without contacting the CMS.");
Assert(homeMarkup.Contains("action=\"/catalog\"") && homeMarkup.Contains("method=\"get\"") && homeMarkup.Contains("href=\"/catalog\""),
    $"Home must link/search the catalog: {Regex.Match(homeMarkup, "<form\\b[^>]*>").Value}");

foreach (var (query, expectedIndex) in new[] { ("needle", 24), ("unique-sku", 23), ("descriptive marker", 22), ("special-category", 21) })
{
    var model = CreateModel();
    await model.OnGetAsync(q: "  " + query.ToUpperInvariant() + "  ");
    Assert(model.Response.StatusCode == 200 && model.Products.Total == 1
        && model.Products.Items.Single().Id == handler.Products[expectedIndex].Id
        && handler.Skips.SequenceEqual([0, 12, 24]),
        $"{query}: must trim, ignore case and search this field beyond the visible page.");
}

var pageTwo = CreateModel();
await pageTwo.OnGetAsync(pageNumber: 2, q: "gear");
Assert(pageTwo.Products.Total == 25 && pageTwo.Products.Items.Select(product => product.Id)
    .SequenceEqual(handler.Products.Skip(12).Take(12).Select(product => product.Id)),
    "Filtering must happen before result pagination, retaining CMS order and total.");
var pageTwoMarkup = await RenderAsync(pageTwo, "/Catalog");
AssertContext(GetLink(pageTwoMarkup, "rel=\"prev\""), "gear", 1, "/catalog");
AssertContext(GetLink(pageTwoMarkup, "rel=\"next\""), "gear", 3, "/catalog");
AssertContext(GetLink(pageTwoMarkup, "class=\"details-link\""), "gear", 2,
    $"/products/{handler.Products[12].Id}");
Assert(!Regex.Match(pageTwoMarkup, """(?s)<form\b.*?</form>""").Value.Contains("pageNumber"),
    "Submitting a new query must start at page one.");

var detail = new DetailsModel(client, NullLogger<DetailsModel>.Instance) { PageContext = CreatePageContext() };
await detail.OnGetAsync(handler.Products[12].Id, CancellationToken.None, "gear", 2);
AssertContext(GetLink(await RenderAsync(detail, "/Products/Details"), "class=\"back-link\""), "gear", 2, "/catalog");

var encoded = CreateModel();
var unsafeQuery = handler.Products[24].Properties.ProductName;
await encoded.OnGetAsync(q: unsafeQuery);
var encodedMarkup = await RenderAsync(encoded, "/Catalog");
Assert(encodedMarkup.Contains(HtmlEncoder.Default.Encode(unsafeQuery)) && !encodedMarkup.Contains("<script>alert('catalog')"),
    "Product fields and reflected queries must remain HTML-encoded.");
AssertContext(GetLink(encodedMarkup, "class=\"details-link\""), unsafeQuery, 1,
    $"/products/{handler.Products[24].Id}");

foreach (var query in new[] { "no matching product", "marker descriptive" })
{
    var empty = CreateModel();
    await empty.OnGetAsync(q: query);
    var markup = await RenderAsync(empty, "/Catalog");
    Assert(empty.Response.StatusCode == 200 && empty.Products.Total == 0 && markup.Contains("No products found")
        && !markup.Contains("No products yet") && !markup.Contains("data-product-id="),
        "No matches must be a successful distinct state; matching uses a contiguous phrase, not reordered tokens.");
    Assert(await empty.OnGetAsync(pageNumber: 2, q: query) is NotFoundResult,
        "A page beyond zero search results must return 404.");
}

var browse = CreateModel();
await browse.OnGetAsync(pageNumber: 2, q: "  ");
Assert(browse.Query is null && browse.Products.Total == 25 && handler.Skips.SequenceEqual([12]),
    "Whitespace must use normal unfiltered, single-page catalog retrieval.");
AssertContext(GetLink(await RenderAsync(browse, "/Catalog"), "class=\"details-link\""), null, 2,
    $"/products/{handler.Products[12].Id}");
foreach (var number in new[] { 0, -1, int.MaxValue, 4 })
{
    Assert(await CreateModel().OnGetAsync(pageNumber: number, q: "gear") is NotFoundResult,
        "Invalid, overflowing and out-of-range pages must return 404.");
}
var invalidBinding = CreateModel();
invalidBinding.ModelState.AddModelError("pageNumber", "Not an integer.");
Assert(await invalidBinding.OnGetAsync() is NotFoundResult, "Malformed page parameters must return 404.");

foreach (var failure in Enum.GetValues<SearchFailure>().Where(value => value != SearchFailure.None))
{
    handler.Failure = failure;
    var failed = CreateModel();
    await failed.OnGetAsync(q: "gear");
    var markup = await RenderAsync(failed, "/Catalog");
    Assert(failed.Response.StatusCode == 503 && failed.CmsUnavailable
        && markup.Contains("The catalog is temporarily unavailable")
        && !markup.Contains("No products found") && !markup.Contains("data-product-id="),
        $"{failure}: a later-page failure must not become partial or empty search results.");
}
handler.Failure = SearchFailure.None;

handler.Products = CreateProducts(120);
var atLimit = CreateModel();
await atLimit.OnGetAsync(q: handler.Products[^1].Properties.ProductName);
Assert(atLimit.Response.StatusCode == 200 && atLimit.Products.Total == 1 && handler.Skips.Count == 10,
    "The 120th product must be searchable within ten requests.");
handler.Products = CreateProducts(121);
var overLimit = CreateModel();
await overLimit.OnGetAsync(q: "gear");
Assert(overLimit.Response.StatusCode == 503 && overLimit.CmsUnavailable && handler.Skips.Count == 1,
    "Exceeding 120 products must fail explicitly without fetching or returning a partial catalog.");
handler.Products = [];
var emptyCatalog = CreateModel();
await emptyCatalog.OnGetAsync();
Assert((await RenderAsync(emptyCatalog, "/Catalog")).Contains("No products yet"), "Retain the empty unfiltered catalog state.");
await emptyCatalog.OnGetAsync(q: "gear");
Assert(emptyCatalog.Response.StatusCode == 200 && emptyCatalog.Products.Total == 0,
    "A completely retrieved empty published catalog is a valid zero-match search.");

handler.Products = CreateProducts(25);
var cancelled = false;
try
{
    await CreateModel().OnGetAsync(q: "gear", cancellationToken: new CancellationToken(true));
}
catch (OperationCanceledException)
{
    cancelled = true;
}
Assert(cancelled, "Visitor cancellation must propagate rather than be reported as a CMS outage.");

handler.Delay = TimeSpan.FromSeconds(4);
var timed = CreateModel();
var timer = Stopwatch.StartNew();
await timed.OnGetAsync(q: "gear");
Assert(timed.Response.StatusCode == 503 && timed.CmsUnavailable && handler.Skips.Count == 3
    && timer.Elapsed < TimeSpan.FromSeconds(12),
    "The ten-second budget must span all retrievals, not reset for each CMS page.");

Console.WriteLine("PASS: landing/search rendering; all four fields beyond page one; encoding; query paging/return links; blank/empty/404 states; partial/API/JSON failures; 120-product/10-request ceiling; cumulative 10-second deadline; cancellation. No services started or contacted.");

if (args is [var cmsBaseUrl])
{
    using var liveHttp = new HttpClient { BaseAddress = new Uri(cmsBaseUrl), Timeout = TimeSpan.FromSeconds(5) };
    var live = new CatalogClient(liveHttp);
    var first = await live.GetProductsAsync(1, CancellationToken.None);
    Assert(first.Total is > 12 and <= 120, "Live checks require 13-120 published products, including a match beyond page one.");
    var published = new List<Product>(first.Items);
    for (var number = 2; number <= (int)Math.Ceiling(first.Total / 12.0); number++)
    {
        var batch = await live.GetProductsAsync(number, CancellationToken.None);
        Assert(batch.Total == first.Total, "CMS changed during live verification.");
        published.AddRange(batch.Items);
    }
    Assert(published.Count == first.Total, "Live verification requires the complete published catalog.");
    var sample = published[12].Properties;
    var queries = new[] { "  " + sample.ProductName.ToUpperInvariant() + "  ", sample.Sku,
        sample.Description, sample.Category, "a", Guid.NewGuid().ToString() }.OfType<string>();
    foreach (var query in queries)
    {
        var expected = published.Where(product => new[] { product.Properties.ProductName, product.Properties.Sku,
            product.Properties.Description, product.Properties.Category }.Any(value =>
                value?.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase) == true)).ToList();
        for (var number = 1; number <= Math.Max(1, (int)Math.Ceiling(expected.Count / 12.0)); number++)
        {
            var actual = await live.SearchProductsAsync(query, number, CancellationToken.None);
            Assert(actual.Total == expected.Count && actual.Items.Select(product => product.Id).SequenceEqual(
                expected.Skip((number - 1) * 12).Take(12).Select(product => product.Id)),
                "Live search must match all published products before paging, with the agreed fields and semantics.");
        }
    }
    Assert(await live.GetProductAsync(Guid.Parse("dddddddd-dddd-4ddd-8ddd-dddddddddddd"), CancellationToken.None) is null,
        "The existing draft fixture must remain unpublished.");
    Console.WriteLine($"PASS: compiled catalog client against {published.Count} live published products; all four search fields, case/trim, result pagination, no matches and draft boundary. No services started or CMS content changed.");
}

PageContext CreatePageContext() => new()
{
    HttpContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider }
};

CatalogModel CreateModel()
{
    handler.Skips.Clear();
    return new CatalogModel(client, NullLogger<CatalogModel>.Instance) { PageContext = CreatePageContext() };
}

async Task<string> RenderAsync<TModel>(TModel model, string pagePath) where TModel : PageModel
{
    var context = model.HttpContext;
    context.Request.Scheme = "http";
    context.Request.Host = new HostString("localhost", 5100);
    context.SetEndpoint(new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(), "Fixture"));
    var actionContext = new ActionContext(context, new RouteData(), new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor());
    actionContext.RouteData.Values["page"] = pagePath;
    var engine = scope.ServiceProvider.GetRequiredService<IRazorViewEngine>();
    var result = engine.GetView(null, $"/Pages{pagePath}.cshtml", true);
    var view = result.View ?? throw new InvalidOperationException("Could not locate compiled page.");
    using var writer = new StringWriter();
    var viewData = new ViewDataDictionary<TModel>(new EmptyModelMetadataProvider(), new ModelStateDictionary()) { Model = model };
    model.PageContext.ViewData = viewData;
    if (view is RazorView { RazorPage: Page page })
    {
        page.PageContext = model.PageContext;
    }
    var tempData = new TempDataDictionary(context, scope.ServiceProvider.GetRequiredService<ITempDataProvider>());
    await view.RenderAsync(new ViewContext(actionContext, view, viewData, tempData, writer, new HtmlHelperOptions()));
    return writer.ToString();
}

static string GetLink(string markup, string marker)
{
    var anchor = Regex.Matches(markup, """<a\b[^>]*>""").First(match => match.Value.Contains(marker)).Value;
    return WebUtility.HtmlDecode(Regex.Match(anchor, "href=\"([^\"]*)\"").Groups[1].Value);
}

static void AssertContext(string link, string? query, int pageNumber, string path)
{
    var uri = new Uri(new Uri("http://localhost:5100"), link);
    var values = QueryHelpers.ParseQuery(uri.Query);
    values.TryGetValue("q", out var actualQuery);
    values.TryGetValue("pageNumber", out var actualPage);
    Assert(uri.AbsolutePath == path && actualQuery.ToString() == (query ?? "")
        && actualPage.ToString() == pageNumber.ToString(), "Navigation lost its query, page or destination.");
}

static List<Product> CreateProducts(int count) => Enumerable.Range(1, count).Select(number =>
    new Product(Guid.Parse($"11111111-1111-4111-8111-{number:D12}"), "product",
        new ProductProperties(
            number == 25 ? "Needle gear & <script>alert('catalog')</script>" : $"Sample gear {number:D3}",
            number == 24 ? "UNIQUE-SKU" : $"SKU-{number:D3}",
            number == 23 ? "A descriptive marker for camping" : "For campsite picnics",
            12.50m,
            number == 22 ? "Special-category" : "Camping",
            new ProductImage("/media/sample.webp")))).ToList();

static void Assert(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

enum SearchFailure { None, HttpError, InvalidJson, IncompletePage, DuplicateItem, ChangedTotal }

sealed class SearchFixtureHandler : HttpMessageHandler
{
    public List<Product> Products { get; set; } = [];
    public List<int> Skips { get; } = [];
    public SearchFailure Failure { get; set; }
    public TimeSpan Delay { get; set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var uri = request.RequestUri ?? throw new InvalidOperationException("Missing request URI.");
        if (request.Headers.Contains("Preview") || request.Headers.Contains("Api-Key"))
            throw new InvalidOperationException("Public requests must not use draft access or credentials.");
        object body;
        if (uri.AbsolutePath.StartsWith("/umbraco/delivery/api/v2/content/item/", StringComparison.Ordinal))
        {
            body = Products.Single(product => product.Id == Guid.Parse(uri.Segments[^1]));
        }
        else
        {
            var query = QueryHelpers.ParseQuery(uri.Query);
            var skip = int.Parse(query["skip"].ToString());
            Skips.Add(skip);
            if (Delay > TimeSpan.Zero) await Task.Delay(Delay, cancellationToken);
            if (skip == 12 && Failure == SearchFailure.HttpError)
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            if (skip == 12 && Failure == SearchFailure.InvalidJson)
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{") };
            var items = Products.Skip(skip).Take(int.Parse(query["take"].ToString())).ToList();
            if (skip == 12 && Failure == SearchFailure.IncompletePage) items = items.Take(1).ToList();
            if (skip == 12 && Failure == SearchFailure.DuplicateItem) items[0] = Products[0];
            body = new ProductPage(Products.Count + (skip == 12 && Failure == SearchFailure.ChangedTotal ? 1 : 0), items);
        }
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(body, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
                Encoding.UTF8, "application/json")
        };
    }
}
