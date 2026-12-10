# Agentic Contoso Web

The public-facing website for Contoso, a fictional company with an outdoor-gear catalog and
support portal used to practice AI-assisted engineering.

This is a teaching environment, not a production reference architecture or a
demonstration of unattended software delivery.

## Status

A deliberately small ASP.NET Core Razor Pages website targeting .NET 10. It
calls Umbraco's published Content Delivery API on the server and renders a
company-overview landing page, searchable product catalog, and product details. No React, npm, database, Docker, editorial
login, or API key is needed for the website.

## Fork and AI-assisted setup

Follow [the onboarding entry point](docs/ONBOARDING.md) for your two forks.
Run locally first; optional Azure hosting is bootstrapped from the **CMS fork**
into your own isolated environment. Never copy upstream Azure identifiers or
credentials. `AGENTS.md`, `CLAUDE.md` and `.github/copilot-instructions.md`
give Copilot/Claude Code the same setup and safety guidance.

## Companion repositories

| Repository | Responsibility |
| --- | --- |
| `agentic-contoso-web` (this repository) | Public-facing outdoor-gear catalog and support experience |
| [agentic-contoso-cms](../agentic-contoso-cms/README.md) | Umbraco editorial application, content models, publication rules, and content API |
| CMS fork's `infra/` directory | Shared Azure Bicep for both apps; one isolated environment per developer |
| `agentic-engineering-workshop` (optional) | Delivery agenda, exercises, measurement approach, and customer-adaptation guidance |

Sibling checkouts are convenient, not required. Local links assume the default
folder names; use your actual fork paths if renamed. The workshop repository is
not a setup prerequisite. The names and sample domain are fictional.

## Intended architecture

Content authors manage products, categories, and support articles in the CMS.
This website consumes the CMS's published-content API to present that content
to visitors. It does not duplicate editorial storage or provide a second CMS.

Sample products include fictional tents, backpacks, and sleeping bags, with
associated setup guides and care instructions. Attributes such as capacity,
weight, and season provide familiar examples for filtering exercises.

Two application repositories provide enough separation to practice API contracts
and cross-repository changes. A third backend service and a separate search
index are not required for the baseline.

## Initial scope

- Public product listing, paged at 12 products per page.
- Company overview at `/`, catalog and search at `/products`, and unchanged
  product details at `/products/{id}`.
- Product detail pages with name, description, category, SKU, and USD price.
- Published content only, including direct detail URLs.
- Product counts from the CMS and previous/next navigation when needed.
- Clear empty, missing-content, and API-failure states.
- Focused tests and independent acceptance scenarios.
- Verified local setup and instructions for connecting to the CMS.

Filtering, support documents, CI, and workshop templates are
follow-up exercises, not prerequisites for this basic catalog.

CMS administration, commerce, payments, customer accounts, enterprise
integrations, Kubernetes, automatic per-PR hosting, and autonomous merging are
out of scope initially.

## Connection to the CMS

The website's `CatalogClient` uses `HttpClient` to call:

- `GET /umbraco/delivery/api/v2/content?filter=contentType:product&sort=name:asc&skip=0&take=12`
- `GET /umbraco/delivery/api/v2/content/item/{id}`

Product fields come from `properties.productName`, `sku`, `description`, `price`,
and `category`. The sample price is displayed as USD; there is no checkout.
Optional `properties.productImage.url` supplies one image per catalog card and
detail page. Relative image URLs resolve against the configured CMS URL;
absolute HTTP(S) URLs without embedded credentials are also supported. Invalid
image URLs follow the existing invalid-CMS-response behavior (HTTP 503).
Images use the product name as alternative text and scale without cropping.
Absent images or blank URLs omit the image without hiding product information.
Galleries and browser image-download failure fallbacks are outside this scope.
Details use Umbraco GUIDs, not names or slugs. A CMS 404 becomes a friendly website
404. Unreachable CMS responses, timeouts, and invalid responses show an unavailable
message with HTTP 503 rather than silently pretending the catalog is empty.

Calls are server-to-server, so no additional browser CORS configuration is needed.
There is no website content cache: refresh after publishing CMS edits. Pages use
normal Razor HTML encoding; product descriptions are plain text, not raw HTML.

The CMS owns publication enforcement at its API boundary. The website must not
use editorial credentials or draft-preview access for public content requests.
Verify that unpublished content cannot appear through page rendering, any
public website endpoints, or caching if introduced.

### Product search

The landing page and catalog offer GET search forms targeting `/products?q=...`.
Search trims outer whitespace and matches the whole query as a literal,
case-insensitive substring in product name, SKU, description, or category.
It covers every published product, preserves the CMS's name ordering, and pages
the matching results at 12 per page. Blank queries show the normal catalog;
zero matches show an explicit HTTP 200 empty state. Invalid/out-of-range catalog
and search pages return 404. Paging retains the query, new searches start at
page one, and detail-page return links preserve the originating query/page.

The existing API does not advertise multi-field product search. For this small
sample, the website reads published catalog pages server-side and filters them
in memory on each search request, without persistent caching or an index.
The limit is 240 products, 20 CMS requests, and a ten-second overall search budget
(the existing five-second per-request timeout also applies). Over-limit,
incomplete/inconsistent, invalid, timed-out, or failed responses are logged and
return HTTP 503, never partial matches or a false empty result. This is not a
production-scale search implementation; concurrent CMS publication is not an
atomic snapshot, and changes that leave totals/IDs unchanged may not be detected.
The informational landing page does not depend on the CMS; catalog/search and
detail pages retain their unavailable-CMS behavior.

## Engineering workflow

- Define bounded issues with scope, exclusions, acceptance criteria, and
  expected validation.
- Identify CMS dependencies before implementation; coordinate API-contract
  changes through linked issues and PRs.
- Keep changes focused and run relevant checks.
- Validate the integrated CMS-to-public-web behavior, not only mocked responses.
- Keep acceptance checks independent of the implementing agent where practical.
- Report executed checks, failures, limitations, and unresolved risks explicitly.
- Require authorized human review and required checks before merge; agents
  must not weaken gates to obtain a passing result.
- Limit correction attempts and escalate unresolved failures.

## Local workflow

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) or
a compatible newer SDK. First run the sibling CMS following its README, complete
its one-time local login prompt, and verify that products are published.

In a CMS terminal, from `agentic-contoso-cms`:

```powershell
dotnet run --project .\src\Contoso.Cms
```

In a separate terminal, from this `agentic-contoso-web` repository:

```powershell
dotnet run --project .\src\Contoso.Web
```

Open **http://localhost:5100**. The CMS stays on **http://localhost:5000**; its
editorial sign-in is separate and is not required by website visitors. Stop
either application in its terminal with Ctrl+C. Leave the CMS running while
browsing the website.

The CMS address is `Cms:BaseUrl` in `src\Contoso.Web\appsettings.json`. To use a
different local or hosted CMS without editing files:

```powershell
$env:Cms__BaseUrl = 'http://localhost:5000'
dotnet run --project .\src\Contoso.Web
```

The configured address must be reachable from the website's server. Another
developer's `localhost` is not this machine; they can run their own local CMS or
use a shared hosted instance. Use HTTPS for remote hosting; local development is
HTTP. Never disable certificate validation to connect to a hosted CMS.

Build and run the live integration smoke check (PowerShell 7):

```powershell
dotnet build .\src\Contoso.Web
dotnet run --file .\scripts\Test-ProductImages.cs --configuration Release
pwsh -File .\scripts\Test-Website.ps1
```

The package-free client check uses controlled JSON responses to cover optional
images, URL resolution/rejection, and preservation of product fields and pagination
queries. It does not start a service or change CMS content.
The smoke check verifies the landing/search forms and compares every catalog page
at `/products` to the running CMS, including image
URLs and alternative text, published detail pages, pagination links and invalid
pages, the seeded unpublished draft, and a missing product. Missing-image rendering
is checked when the live CMS supplies such a product; client fixtures cover missing
image data independently. These checks do not simulate CMS outages or browser
image-download failures.
It also compares search results with the complete published catalog, including
matches beyond page one, result counts/order, query-preserving paging and detail
return links, blank/no-result searches, query encoding, and out-of-range results.
The package-free check also covers the search scan ceiling, timeout, malformed
and incomplete responses, and compiled landing/catalog/detail rendering.
Neither check creates, edits, publishes, or deletes CMS content.

```text
src\Contoso.Web\Pages\       Landing, catalog/search, and detail Razor pages
src\Contoso.Web\Services\    Small typed CMS client and response records
src\Contoso.Web\wwwroot\     Local CSS only; no external frontend dependencies
scripts\Test-Website.ps1     Live CMS-to-website smoke checks
```

## Build and deploy with GitHub Actions

`.github/workflows/build-deploy.yml` builds and publishes .NET 10 on every push
and pull request. Only a successful push or manual workflow run on `main` deploys the built artifact
to Azure App Service through the `dev` environment. Pull requests never deploy.
Azure login uses an OIDC deployment identity, not a stored publish profile.

The [CMS repository's Azure setup instructions](../agentic-contoso-cms/README.md#one-time-azure-setup)
and `infra/` Bicep provision **both** apps and their shared infrastructure.
Keep this single infrastructure owner rather than provisioning duplicate plans
from both repositories. Hosting remains optional; local development is unchanged.

Use the CMS fork's `infra/Initialize-Fork.ps1` and its runbook for initial
provisioning, IAM, first CMS/website deployment and hardening. Do not run
routine Actions before its Finalize stage. Subsequent CMS main deployments apply shared Bicep through
its separate main-only `dev-infra` environment before deploying CMS code; this
website's workflow remains app-only.
The CMS setup script's `-ConfigureGitHub` option creates a `dev` environment
restricted to `main` and sets `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`,
`AZURE_SUBSCRIPTION_ID`, `AZURE_RESOURCE_GROUP`, and `AZURE_WEBAPP_NAME` for each
repository. Without that setup, a `main` deployment will fail, not create hosting.
Use **this website's** deployment client ID and app name, not the CMS's.

App Service supplies `Cms__BaseUrl` with the deployed CMS HTTPS address.
Deploy the CMS before the website. The website deployment checks `/products`, so a CMS
connection failure fails the smoke check rather than appearing as a healthy
empty catalog. Deployments are serialized, but this basic setup does not offer
zero downtime or automatic rollback.

Both apps in an environment share one B2 plan, one Application Insights component
and one Log Analytics workspace. Fork bootstrap generates their names; the
upstream deployment's historical component is **`appi-contoso-dev-afee-cms`**.
For debugging, open that component's **Failures**, **Transaction search**, or
**Application Map**. Use `cloud_RoleName`/`AppRoleName` to distinguish apps.
Website-to-CMS requests are correlated; follow an operation ID across both apps.
See the [CMS debugging queries](../agentic-contoso-cms/README.md#debugging-with-application-insights).
Browser telemetry is disabled; local runs do not send telemetry.
GitHub variables contain deployment identifiers and non-secret settings; no
GitHub secrets are required with OIDC. CMS passwords and keys remain in Key Vault.

## Public sharing and licensing

These repositories are intended for public forking and fictional workshop data.

- Use fictional data and original or appropriately licensed assets.
- Do not include customer code, confidential architecture, identifiers,
  engagement records, internal-only materials, credentials, or personal data.
- Keep secrets outside source control and provide placeholder examples only.
- Confirm applicable sharing requirements, select a repository license, and
  include required dependency/asset notices before publication.

No license has been selected yet.

## Next implementation milestone

Keep the initial catalog and details working end to end. Add filters, images,
or support links only as a separate, bounded feature agreed with the CMS owner.
