# Attribution and Licensing Notice (`QLBenhVIen` / `hospital-management`)

## 1. Upstream Repository Attribution

This project originated as a fork of **`LeHongQuanMarble/FinalProject-DotnetMVC`** on GitHub (initial imported commit `baa89b0`).

- The upstream repository at the point of fork did not include an open-source `LICENSE` file. Under default copyright principles, original upstream code remains copyright of its respective upstream author(s).
- This repository does **not** claim to relicense upstream source files under a blanket open-source license without explicit permission from the upstream copyright holder.

## 2. Scope of Downstream Modifications (`doducdat`)

Subsequent engineering changes authored by **Đỗ Đức Đạt (`doducdat`)** include:

- Externalization of configuration secrets (`appsettings.json`, `.env.example`) and removal of tracked build outputs (`bin/`, `obj/`).
- Role-based access control hardening (`Patient`-pinned self-registration, login lockout, `[ValidateAntiForgeryToken]` enforcement, magic-byte avatar validation).
- Health insurance (`BHYT`) normalized `decimal(5,4)` copay calculation, cumulative installment accounting, three-column optimistic concurrency (`[ConcurrencyCheck]` on `PaidAmount`, `TotalAmount`, `InsuranceCoverage`), and `AddBillWithEncryptionAsync` T-SQL / EF Core transaction safety.
- Clinical and payroll service completions (`AppointmentService`, `PrescriptionService`, `TestService`, `StaffPayrollService`, `DoctorService`) and the 16-test offline + live SQL Server 2022 concurrency verification suite (`Tests/HospitalManagement.Tests/`).

## 3. Bundled Third-Party Frontend Libraries

Static client-side libraries under `wwwroot/lib/` retain their respective upstream licenses in place:

- `wwwroot/lib/bootstrap/LICENSE` (MIT License)
- `wwwroot/lib/jquery/LICENSE.txt` (MIT License)
- `wwwroot/lib/jquery-validation/LICENSE.md` (MIT License)
- `wwwroot/lib/jquery-validation-unobtrusive/LICENSE.txt` (Apache License 2.0)
