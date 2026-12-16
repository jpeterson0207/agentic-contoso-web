# Agentic Contoso Web

The public-facing website for Contoso, a fictional company with an outdoor-gear catalog and
support portal used to practice AI-assisted engineering.

This is a teaching environment, not a production reference architecture or a
demonstration of unattended software delivery.

## Status

A deliberately small ASP.NET Core Razor Pages website targeting .NET 10. It
calls Umbraco's published Content Delivery API on the server and renders a
product catalog and product details. No React, npm, database, Docker, editorial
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
- Company overview at `/`, with navigation and a product search form.
- Catalog and search results at `/catalog`, using 12 products per page.
- Product detail pages with name, description, category, SKU, and USD price.
- One CMS-provided primary image per catalog card and product detail page.
- Published content only, including direct detail URLs.
- Product counts from the CMS and previous/next navigation when needed.
- Clear empty, missing-content, and API-failure states.
- Focused tests and independent acceptance scenarios.
- Verified local setup and instructions for connecting to the CMS.

Advanced filtering, galleries, support documents, CI, and workshop templates are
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
Details use Umbraco GUIDs, not names or slugs. A CMS 404 becomes a friendly website
404. Unreachable CMS responses, timeouts, and invalid responses show an unavailable
message with HTTP 503 rather than silently pretending the catalog is empty.

Calls are server-to-server, so no additional browser CORS configuration is needed.
There is no website content cache: refresh after publishing CMS edits. Pages use
normal Razor HTML encoding; product descriptions are plain text, not raw HTML.

### Landing page and product search

The home route `/` presents the fictional company overview without a CMS call.
Both home and catalog search forms submit `GET /catalog?q=...`. Search matches
the trimmed query as one case-insensitive substring in product name, SKU,
description, or category (any field may match). It covers all published products,
not just the 12 visible cards. There is no fuzzy or technical-specification search.

For this small sample, the website reads all published product pages through
the existing API before filtering and paging the matches. Search is bounded to
120 products (at most ten 12-product API requests) and a 10-second overall
retrieval deadline; the existing five-second per-request timeout also applies.
An exceeded bound, incomplete/changing pages, invalid data, or API failure uses
the logged HTTP 503 path, never partial results or a healthy empty result.
This per-search linear scan has no persistent catalog copy and is not a
production search index or a snapshot across concurrent CMS publications.

Blank/whitespace queries browse the normal catalog. New submissions start at
page 1; previous/next and detail-return links retain query and page number.
No matches returns 200 with a reset link; invalid/out-of-range pages return 404.
Product detail URLs remain `/products/{id:guid}`. Product fields and publication
rules remain CMS-owned; the landing copy makes no real-world company claims.

Images come from the optional `properties.productImage.url` field. Relative URLs
are resolved against `Cms:BaseUrl`, not the website address; absolute HTTP(S)
URLs without credentials are also supported. Invalid image URLs use the existing
logged HTTP 503 path for invalid CMS data.
Images are not links and fit inside square, responsive areas without cropping.
Cards use empty alternative text because adjacent text identifies the product;
detail images use the product name. Missing images reserve the same space with
"Image unavailable". A small inline error handler shows that message if loading
fails (with JavaScript disabled, the browser's image/alternative-text behavior
applies). No gallery or image proxy is added.

The CMS owns publication enforcement at its API boundary. The website must not
use editorial credentials or draft-preview access for public content requests.
Verify that unpublished content cannot appear through page rendering, any
public website endpoints, or caching if introduced.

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
pwsh -File .\scripts\Test-Website.ps1
```

After a Release build, run optional-image and URL-resolution fixtures without
starting services or contacting the CMS:

```powershell
dotnet build .\src\Contoso.Web --configuration Release
pwsh -File .\scripts\Test-Website.ps1 -ImageFixturesOnly
```

The smoke check compares the actual website to the running CMS and checks
published detail pages, the seeded unpublished draft, and a missing product.
It does not create, edit, publish, or delete CMS content.
It also checks the landing page, catalog-wide search, query pagination, and
detail-return navigation. Live search pagination checks require more than 12
published products matching `a`, within the 120-product sample bound.

Run focused search, page-rendering, failure, and retrieval-limit fixtures without
starting services or contacting the CMS:

```powershell
dotnet run --file .\scripts\Test-CatalogSearch.cs --configuration Release
dotnet run --file .\scripts\Test-TechnicalDetails.cs --configuration Release
```

Optionally pass the already-running CMS URL to also check the compiled catalog
client against live published data without starting a website service:

```powershell
dotnet run --file .\scripts\Test-CatalogSearch.cs --configuration Release -- http://localhost:5000/
```

```text
src\Contoso.Web\Pages\       Catalog and detail Razor pages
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
Deploy the CMS before the website. The website deployment checks `/catalog`, so a CMS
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
