# Hospital Management System (`hospital-management`)

[![.NET CI](https://github.com/DoDucDat642004/hospital-management/actions/workflows/ci.yml/badge.svg)](https://github.com/DoDucDat642004/hospital-management/actions/workflows/ci.yml)

Role-based hospital management web application built with **ASP.NET Core MVC (.NET 9.0)**, **Entity Framework Core**, and **ASP.NET Core Identity**, originally forked from [LeHongQuanMarble/FinalProject-DotnetMVC](https://github.com/LeHongQuanMarble/FinalProject-DotnetMVC) and hardened for security, billing accuracy, and full service completion. See [`NOTICE.md`](NOTICE.md) for upstream fork attribution and licensing scope.

## Core Modules & Hardened Domain Logic

- **Identity & Access Control (`Controllers/AccountController.cs`, `AccountManagementController.cs`)**:
  - Supports `Admin`, `Doctor`, `Staff`, and `Patient` roles via ASP.NET Core Identity cookies.
  - Anonymous self-registration is strictly pinned to the `Patient` role, login brute-force lockout (`lockoutOnFailure: true`) is enforced, avatar uploads validate file size (`<= 5 MiB`) and raster magic bytes, and all state-changing `[HttpPost]` actions enforce `[ValidateAntiForgeryToken]`.
- **Medical Billing & Health Insurance (`Services/BillingService.cs`, `Models/Entities/Bill.cs`)**:
  - Computes patient copay responsibility after health insurance (`BHYT`, default `80%` coverage for insured patients, stored as normalized `decimal(5,4)` ratios in `[0, 1]`) as `patientResponsibility = TotalAmount - (TotalAmount * InsuranceCoverage)`.
  - Preserves cumulative `PaidAmount` across partial payments and invoice edits without double-counting, executes atomic invoice + line-item creation (`AddBillWithEncryptionAsync` supporting both `dbo.sp_AddBillWithEncryption` and transactional `INSERT ... OUTPUT INSERTED.Id`), enforces three-column optimistic concurrency (`[ConcurrencyCheck]` on `PaidAmount`, `TotalAmount`, and `InsuranceCoverage`) with atomic `Appointment.IsPaidByPatient` rollback on conflict, and updates `DueAmount` and payment status deterministically.
- **Clinical & Administrative Operations (`Services/`)**:
  - Complete service implementations across `AppointmentService`, `PrescriptionService`, `TestService` (laboratory orders & results), `StaffPayrollService`, and `DoctorService` (`0` unimplemented stubs), plus `@Json.Serialize`-encoded Razor script data.

## Configuration

Supply secrets and connection settings through environment variables (see [`.env.example`](.env.example)) or `dotnet user-secrets` (never commit real credentials or patient PII):

| Setting Key (Environment Variable) | Purpose |
| --- | --- |
| `ConnectionStrings__DefaultConnectionString` | SQL Server connection string |
| `EmailSettings__From` / `EmailSettings__SmtpServer` / `EmailSettings__Port` | Outbound notification SMTP endpoint (`MailKit 4.18.1`) |
| `EmailSettings__Username` / `EmailSettings__Password` | SMTP authentication credentials |
| `Authentication__Google__ClientId` / `Authentication__Google__ClientSecret` | Optional Google OAuth 2.0 sign-in (registered only when present) |
| `SeedDemoData` | Optional boolean (`false` in production; demo account seeding runs only in Development or when explicitly enabled) |

## Build, Run & Automated Regression Tests

Requires the **.NET 9.0 SDK**:

```bash
git clone https://github.com/DoDucDat642004/hospital-management.git
cd hospital-management

# 1. Restore and compile with zero-warning enforcement
dotnet build Tests/HospitalManagement.Tests/HospitalManagement.Tests.csproj -warnaserror

# 2. Run the 10-test offline security, CSRF, BHYT billing, and SQLite concurrency suite
dotnet run --project Tests/HospitalManagement.Tests/HospitalManagement.Tests.csproj

# 3. Run the full 16-test suite (10 offline + 6 live SQL Server 2022 EF Core migration & multi-connection concurrency checks)
#    Spins up an ephemeral mcr.microsoft.com/mssql/server:2022-latest container via Docker/Podman (or uses TEST_SQLSERVER_CONNECTION_STRING)
bash Tests/run-sqlserver-integration.sh

# 4. Apply EF Core migrations and launch locally (requires configured SQL Server)
dotnet ef database update
dotnet run --project HospitalManagement.csproj
```

Automated compilation (`-warnaserror`) and the full 16-test regression suite (backed by a live `mcr.microsoft.com/mssql/server:2022-latest` service container) run on every push and pull request via [`.github/workflows/ci.yml`](.github/workflows/ci.yml).

## Pre-Publish Security Notice

Historical `bin/` / `obj/` build outputs and early configuration secrets were purged across all Git commits via `git filter-repo`, with all runtime credentials externalized to environment variables.
