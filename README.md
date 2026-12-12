# SplitX — Room Expense Tracker API (.NET 8)

Backend REST API for shared room expense tracking, split calculations, monthly analytics, settlements, and email/push notifications.

---

## 3-Tier Architecture

| Tier | Project(s) | Responsibilities |
|---|---|---|
| **1. Presentation / API Tier** | `AppExpenseTrackerApi` | HTTP controllers, FluentValidation request validators, JWT auth + device-binding middleware, global exception handling, Serilog request logging, Swagger, and Hangfire dashboard. |
| **2. Business Logic Tier** | `Application` (`Services.csproj`, `Services.*`) | Business services (`ExpenseService`, `RoomService`, `SettlementService`, `MemberService`), balance/split calculators, mappers, bounded in-memory caching (`AppCacheStore`), fixed-window rate limiting (`RateLimitService`), and background jobs. |
| **3. Data Access & Domain Tier** | `Infrastructure` & `Domain` (+ `ExpenseTrakcerHepler`) | EF Core `AppDbContext`, Dapper stored-procedure queries, repositories (`RoomRepository`, `ExpensesRepository`, `MemberRepository`, `SettlementRepository`, `RoomInvitationRepository`), `UnitOfWork`, domain entities/DTOs, and shared IST/cache helpers. |

---

## Key Design Notes

- **Write-time immutable splits:** Expense shares are calculated and persisted in `ExpenseSplits` on add/update so historical ledgers remain accurate when members join or leave later.
- **Single-server caching (`IAppCacheStore`):** Bounded `MemoryCache` (`SizeLimit = 20,000`) with striped epoch guards to prevent stale DB reads from overwriting concurrent invalidations. `MonthlyExpensesTrend` caches completed past months for 12h while keeping the current month live.
- **Rate limiting (`RateLimitService`):** Isolated bounded `MemoryCache` (`SizeLimit = 50,000`) with lock-synchronized fixed windows.
- **Auth & Security:** JWT Bearer tokens with optional HMAC device-fingerprint binding (`DeviceBindingMiddleware` + `X-Device-Fingerprint`), room-membership verification across room/expense endpoints, and masked 500 error messages outside `Development`.

---

## Configuration

Required settings (via `appsettings.json`, user secrets, or environment variables):

- `ConnectionStrings:DefaultConnection` — SQL Server connection string
- `Jwt:Key` (or `Jwt__Key`) — HMAC-SHA256 signing key (startup fails fast if missing)
- `Jwt:Issuer`, `Jwt:Audience` — Optional overrides (defaults: `AppExpenseTrackerApi`, `AppExpenseTrackerUsers`)
- `HangfireSettings:User` / `HangfireSettings:Password` (or `HangfireSettings__*`) — Required to enable `/hangfire` dashboard
- `SmtpSettings:*` — SMTP credentials for password resets, room invites, and settlement emails
- `FrontendSettings:BaseUrl` — Frontend origin used in email links

---

## Build & Run

```powershell
# Restore & build
dotnet build AppExpenseTrackerApi/AppExpenseTrackerApi.csproj

# Run API locally
dotnet run --project AppExpenseTrackerApi/AppExpenseTrackerApi.csproj
```

Docker build:

```powershell
docker build -t splitx-api .
```
