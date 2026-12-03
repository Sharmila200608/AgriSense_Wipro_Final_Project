# AgriSense – Farm Field Advisory

Logs soil and weather data per field and gives crop advisories. Roles: **Farmer, Agronomist, Admin**.

ASP.NET Core MVC front end → **Ocelot gateway** → 4 Web API microservices (each with its own SQL Server database) → Service Bus / Redis / Azure Functions / Key Vault.

```mermaid
flowchart LR
  B[Browser] --> W[MVC Web :5080<br/>Razor, Bootstrap, Chart.js, Ajax]
  W -->|JWT forwarded| G[Ocelot Gateway :5100]
  G --> A[Auth :5101<br/>AuthDb]
  G --> F[Field :5102<br/>FieldDb: farms, fields, crops, soil tests, activities, yield<br/>view + stored proc + trigger]
  G --> S[Sensor :5103<br/>SensorDb: weather readings, CSV import]
  G --> V[Advisory :5104<br/>AdvisoryDb: advisories EN + TA<br/>RAG agent over crop guides]
  F -- SoilTestAdded --> Q{{Azure Service Bus<br/>queue soiltestadded}} --> V
  F --- R[(Redis: crops list)]
  FN[Azure Functions<br/>timer + durable] -->|weather ingest| S
  FN -->|reads API key| KV[(Azure Key Vault<br/>WeatherApiKey)]
  FN -->|list fields| F
```

---

## 1. Prerequisites (Windows)

- .NET SDK 10
- SQL Server Express (or Docker: `docker compose up -d sql`)
- EF tools: `dotnet tool install --global dotnet-ef`
- Optional: Azure Functions Core Tools and Azurite (for the Function), Redis, an Azure Service Bus namespace

## 2. Database (EF Core Code First migrations)

Each service owns its database: `AgriSenseAuthDb`, `AgriSenseFieldDb`, `AgriSenseSensorDb`, `AgriSenseAdvisoryDb`.

Create the migrations once, then commit the generated `Migrations` folders:

```powershell
dotnet ef migrations add InitialCreate --project src/AgriSense.Auth --output-dir Migrations
dotnet ef migrations add InitialCreate --project src/AgriSense.Field --output-dir Migrations
dotnet ef migrations add InitialCreate --project src/AgriSense.Sensor --output-dir Migrations
dotnet ef migrations add InitialCreate --project src/AgriSense.Advisory --output-dir Migrations
```

(`migrations.bat` runs the same four commands.)

On startup every service calls `Migrate()` when migrations exist (otherwise `EnsureCreated()`). The Field service then applies the SQL view `vw_FieldSummary`, the stored procedure `sp_FieldReport` and the trigger `trg_SoilTests_UpdateField` (`Data/Seeder.cs`, class `SqlObjects`) and seeds demo data.

If you ran an older build without migrations, drop the databases first:

```powershell
dotnet ef database drop --project src/AgriSense.<Service> --force
```

Note: the Field project sets `<RootNamespace>AgriSense.FieldApi</RootNamespace>` so the generated migration namespace does not clash with the `Field` entity.

## 3. Run

```powershell
.\run-all.bat        # builds the solution and starts Auth, Field, Sensor, Advisory, Gateway and Web
```

Open http://localhost:5080. Or use Docker: copy `.env.example` to `.env`, then `docker compose up --build`.

Tests: `dotnet test tests/AgriSense.Tests` (or `test.bat`) — xUnit, 37 tests, in-memory SQLite.
CI: `.github/workflows/ci.yml` builds and tests on every push.

| Role | Email | Password |
|---|---|---|
| Admin | admin@agrisense.local | Admin@12345 |
| Agronomist | agronomist@agrisense.local | Demo@12345 |
| Farmer | farmer@agrisense.local | Demo@12345 |
| Farmer 2 | farmer2@agrisense.local | Demo@12345 |

Demo passwords are seeded only because `Seed:*` is set in the development `appsettings.json`. Do not use them anywhere real.

## 4. Testing the API

Everything goes through the gateway at `http://localhost:5100`.

- **VS Code:** install the REST Client extension (`code --install-extension humao.rest-client`), open `api.http` and click *Send Request*. Run the login request first; the token is reused by the others.
- **Postman:** import `postman/AgriSense-M2.postman_collection.json`, or call `POST http://localhost:5100/api/auth/login` with `{ "email": "...", "password": "..." }` and use the returned `token` as a Bearer token.
- **Browser (no token needed):** `http://localhost:5100/api/public/stats`, `http://localhost:5104/health`.

Useful checks: no token → 401; another farmer's field → 404; a Farmer reviewing an advisory → 403; soil test with pH 15 → 400.

---

## 5. Project 45 spec checklist

| Spec item | Where |
|---|---|
| **M1** Field and crop registration | `FieldsController`, `CropsController` → Field service (`Field` N–M `Crop`, `Farm` 1–N `Field`) |
| Soil-test entry | `SoilTestsController` → `POST /api/soiltests` (validated: pH 0–14, no future date, NPK and moisture ranges) |
| CSV import of weather readings | `WeatherController.Import` → Sensor `POST /api/weather/import` (`WeatherCsv`: header check, line-numbered errors, duplicate skip, import history) |
| Activity log (sowing, irrigation) + CSV export | `ActivitiesController` → Field service |
| Yield report | `YieldController` → `GET /api/yield/report` (kg and kg/acre per field) |
| **M2** Field, Sensor and Advisory services | `src/AgriSense.Field`, `Sensor`, `Advisory` (plus `Auth`, `Gateway`) |
| SoilTestAdded event generates an advisory | Field publishes → Service Bus queue `soiltestadded` → `SoilTestConsumer` → `AdvisoryHandler` (idempotent). Local fallback when `ServiceBus:ConnectionString` is empty: direct HTTP to `/internal/events/soiltestadded` (not a real broker) |
| Timer Function pulls daily weather | `src/AgriSense.Functions`: `WeatherTimer` (06:00 UTC) → durable `WeatherOrchestrator` (fan-out per field) → Sensor `/api/weather/ingest`. Providers: `Demo` (labelled fake), `OpenMeteo`, `OpenWeatherMap` |
| **M3** Flag for regional-language advisories | `Features:RegionalLanguageAdvisories` → Tamil advisories + English/தமிழ் toggle (section 7) |
| Weather API key in Key Vault | `WeatherKeyProvider` (managed identity → secret `WeatherApiKey`) (section 8) |
| **M4** RAG over crop guides; agent recommends irrigation and fertiliser | `Advisory/Agent/` (BM25 retrieval over `CropGuides/*.md`, rules + optional Claude summary), page **Ask Agent** (section 9) |

## 6. General M1 / M2 checklist

| Requirement | Where |
|---|---|
| MVC, layout, partial views, Tag Helpers | `Views/Shared/_Layout`, `_Kpi`, `Fields/_FieldRows`; custom `TagHelpers/StatusBadgeTagHelper` |
| ≥5 entities, 1–N and N–M, Code First + migrations | `Field/Data/Models.cs` (`AppDb`), `Migrations` folders |
| Repository + service layer, SOLID, DI | `Field/Services/Services.cs` (`IRepository<T>`, `IFarmService`, `IFieldService`, …), registered in `Field/Program.cs` |
| Validation: annotations (client + server), custom attribute, `IValidatableObject`, Remote | `NotFutureDateAttribute` (+ jQuery adapter in `site.js`), `AgriActivity.Validate`, `[Remote]` on `Farm.Name` → `FarmsController.CheckName` |
| Custom/attribute routing + route constraint | `[HttpGet("farms/{id:int:min(1)}")]` in `FarmsController` |
| Cookie/Session + custom action filter | auth cookie, Session `PrevPage`; `Controllers/Filters.cs` (`LogActionFilter`, `GlobalExceptionFilter`) |
| Ajax | Fields live search (`/Fields/Search`), field report (`/Fields/Report`), remote validation |
| SQL view, stored procedure, trigger, indexes | `SqlObjects` in `Field/Data/Seeder.cs`; indexes in `AppDb.OnModelCreating` |
| C# features | generics (`Repository<T>`), LINQ, events (`SoilTestSaved`), exceptions, CSV import/export file I/O |
| xUnit tests (≥10) | `tests/AgriSense.Tests/Tests.cs` — 37 tests: ownership rules, services, event publishing, validation, CSV parsing, advisory engine, RAG agent |
| ≥3 Web API services, own DB each | Auth, Field, Sensor, Advisory |
| Ocelot gateway; MVC consumes it | `Gateway/ocelot.json`, `Web/Services/ApiClient.cs` |
| JWT, ≥3 roles, validation, secure headers | `Shared/Shared.cs` (`AddAgriJwt`, `ValidationFilter`, `UseAgriSecureHeaders`); Razor output encoding in the Web app |
| Redis cache for a frequently-read list | `GET /api/crops` (header `X-Cache: HIT/MISS`; in-memory fallback when `Redis:Connection` is empty) |
| Dockerfile per service | `src/*/Dockerfile`, `docker-compose.yml` |
| Postman collection | `postman/AgriSense-M2.postman_collection.json` |

---

## 7. M3 – Regional-language advisories (feature flag)

| Setting | Where | Effect |
|---|---|---|
| `Features:RegionalLanguageAdvisories` (`true`/`false`) | `appsettings.json` of **Advisory** and **Web**; env var `Features__RegionalLanguageAdvisories`; docker-compose `REGIONAL_ADVISORIES` | **On:** every new advisory is stored in English and Tamil (`TitleTa`, `RecommendationTa`, `ReasoningTa`). `GET /api/advisories?lang=ta` returns the Tamil text. The Advisories page shows an **English / தமிழ்** toggle (choice kept in cookie `agri_lang`). **Off:** English only, toggle hidden, `lang=ta` ignored. |

Notes:

- Advisories created before the flag was turned on have no Tamil text; the API falls back to English (`language: "en"`) and the page shows a small note.
- The Tamil text is a rule-based translation of the fixed advisory messages. Have an agronomist or Tamil speaker review it before real use.
- Check: `GET http://localhost:5104/health` shows `regionalLanguage: true/false`. Add a soil test, open **Advisories**, click **தமிழ்**.

## 8. M3 – Weather API key in Azure Key Vault

The timer/durable Function uses provider **OpenWeatherMap** when `WEATHER_PROVIDER=OpenWeatherMap`. The API key is never in code or `appsettings.json`: `WeatherKeyProvider` reads it from Key Vault (managed identity, secret `WeatherApiKey`), caches it in memory and never logs it. When `KEYVAULT_URI` is empty (local development only) it falls back to `WEATHER_API_KEY` in the git-ignored `local.settings.json`.

### Run the Function locally

```powershell
# terminal 1: storage emulator (keep its data outside the project)
mkdir C:\azurite-data
azurite --silent --location C:\azurite-data

# terminal 2: the services
.\run-all.bat

# terminal 3: the Function
cd src/AgriSense.Functions
func start

# terminal 4: trigger one run
Invoke-RestMethod -Method Post http://localhost:7071/api/refresh-weather
```

Live readings appear on the **Weather** page with source `OpenWeatherMap (live)`.

### Create the vault in Azure

```bash
RG=agrisense-rg; LOC=centralindia; KV=agrisense-kv-<unique>; FUNC=agrisense-func; STG=agrisensefuncstg<unique>
az group create -n $RG -l $LOC
az keyvault create -n $KV -g $RG -l $LOC --enable-rbac-authorization true

# permission for yourself to add secrets
ME=$(az ad signed-in-user show --query id -o tsv)
KVID=$(az keyvault show -n $KV --query id -o tsv)
az role assignment create --assignee $ME --role "Key Vault Secrets Officer" --scope $KVID
az keyvault secret set --vault-name $KV --name WeatherApiKey --value "<your-openweathermap-key>"

# Function App whose managed identity may only READ secrets
az storage account create -n $STG -g $RG -l $LOC --sku Standard_LRS
az functionapp create -n $FUNC -g $RG --storage-account $STG --consumption-plan-location $LOC \
  --runtime dotnet-isolated --runtime-version 10 --functions-version 4 --assign-identity [system]
PID=$(az functionapp identity show -n $FUNC -g $RG --query principalId -o tsv)
az role assignment create --assignee $PID --role "Key Vault Secrets User" --scope $KVID

az functionapp config appsettings set -n $FUNC -g $RG --settings \
  KEYVAULT_URI=https://$KV.vault.azure.net/ WEATHER_SECRET_NAME=WeatherApiKey WEATHER_PROVIDER=OpenWeatherMap \
  FIELD_SERVICE_URL=<field url> SENSOR_SERVICE_URL=<sensor url> INTERNAL_API_KEY=<internal key>
cd src/AgriSense.Functions && func azure functionapp publish $FUNC
```

(`--runtime-version` depends on the region; check with `az functionapp list-runtimes`.)

To run locally against the vault: `az login`, then set `KEYVAULT_URI` in `local.settings.json` (your account needs *Key Vault Secrets User*).

### Other secrets from the same vault (optional)

Set `KeyVault__Uri` on Auth, Field, Sensor and Advisory. `AddAgriKeyVault()` then overrides appsettings and environment values with these secrets (use `--` instead of `:`):

| Secret name | Replaces |
|---|---|
| `Jwt--Key` | `Jwt:Key` (all services must use the same value) |
| `Internal--ApiKey` | `Internal:ApiKey` |
| `ServiceBus--ConnectionString` | `ServiceBus:ConnectionString` |
| `ConnectionStrings--Default` | the service's SQL connection string |
| `Agent--AnthropicApiKey` | `Agent:AnthropicApiKey` |

## 9. M4 – RAG over crop guides + advisory agent

**Ask Agent** (menu) → pick a field → irrigation and fertiliser recommendations, with the guide passages used as sources.

How it works (Advisory service, `Agent/`):

1. **Guides:** Markdown files in `CropGuides/` (rice, maize, tomato, groundnut,