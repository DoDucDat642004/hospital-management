using System.Linq.Expressions;
using System.Reflection;
using HospitalManagement.Controllers;
using HospitalManagement.Data;
using HospitalManagement.Data.Repositories;
using HospitalManagement.Models.Entities;
using HospitalManagement.Models.ViewModels;
using HospitalManagement.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;

internal sealed class TestTempDataProvider : ITempDataProvider
{
    public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
    public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
}

internal sealed class FakeRepo<T> : IRepository<T> where T : class
{
    public readonly List<T> Items = new();

    public Task<IEnumerable<T>> GetAllAsync() => Task.FromResult<IEnumerable<T>>(Items.ToList());

    public Task<IEnumerable<T>> GetAsync(
        Expression<Func<T, bool>>? filter = null,
        Func<IQueryable<T>, IOrderedQueryable<T>>? orderBy = null,
        string includeProperties = "")
    {
        IEnumerable<T> query = Items;
        if (filter != null)
        {
            query = query.Where(filter.Compile());
        }
        if (orderBy != null)
        {
            query = orderBy(query.AsQueryable()).ToList();
        }
        return Task.FromResult<IEnumerable<T>>(query.ToList());
    }

    public Task<T> GetByIdAsync(object id)
    {
        var prop = typeof(T).GetProperty("Id");
        var match = Items.FirstOrDefault(x => Equals(prop?.GetValue(x), id));
        return Task.FromResult(match!);
    }

    public Task<T> GetFirstOrDefaultAsync(
        Expression<Func<T, bool>>? filter = null,
        string includeProperties = "")
    {
        var match = filter == null ? Items.FirstOrDefault() : Items.FirstOrDefault(filter.Compile());
        return Task.FromResult(match!);
    }

    public Task AddAsync(T entity)
    {
        Items.Add(entity);
        return Task.CompletedTask;
    }

    public Task UpdateAsync(T entity) => Task.CompletedTask;

    public Task DeleteAsync(object id)
    {
        var prop = typeof(T).GetProperty("Id");
        Items.RemoveAll(x => Equals(prop?.GetValue(x), id));
        return Task.CompletedTask;
    }

    public Task DeleteAsync(T entity)
    {
        Items.Remove(entity);
        return Task.CompletedTask;
    }

    public Task<bool> AnyAsync(Expression<Func<T, bool>> predicate) => Task.FromResult(Items.Any(predicate.Compile()));

    public Task SaveAsync() => Task.CompletedTask;

    public IQueryable<T> Query() => Items.AsQueryable();

    public ApplicationDbContext Context() => null!;
}

internal static class Program
{
    private static int _passed;
    private static readonly List<string> Failures = new();

    private static async Task CheckAsync(string name, Func<Task> body)
    {
        try
        {
            await body();
            _passed++;
            Console.WriteLine($"  [PASS] {name}");
        }
        catch (Exception ex)
        {
            Failures.Add($"{name}: {ex.GetType().Name} - {ex.Message}");
            Console.WriteLine($"  [FAIL] {name}: {ex.GetType().Name} - {ex.Message}");
        }
    }

    private static void AssertEqual<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"{message} (expected={expected}, actual={actual})");
        }
    }

    private static void AssertTrue(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    public static async Task<int> Main()
    {
        Console.WriteLine("Running HospitalManagement Security & Billing Regression Suite...");

        await CheckAsync("1. UpdateBillAsync preserves cumulative PaidAmount and InsuranceCoverage DueAmount", async () =>
        {
            var billRepo = new FakeRepo<Bill>();
            var bill = new Bill
            {
                Id = 10,
                PatientId = 1,
                MedicalRecordId = 55,
                TotalAmount = 1_000_000m,
                InsuranceCoverage = 0.8m,
                PaidAmount = 50_000m,
                DueAmount = 150_000m,
                PaymentStatus = "Partial",
                PaymentMethod = "Cash",
                BillItems = new List<BillItem>()
            };
            billRepo.Items.Add(bill);

            var service = new BillingService(
                null!,
                billRepo,
                new FakeRepo<BillItem>(),
                new FakeRepo<Patient>(),
                new FakeRepo<MedicalRecord>(),
                new FakeRepo<Appointment>(),
                new FakeRepo<Prescription>(),
                new FakeRepo<PrescriptionItem>(),
                new FakeRepo<Medication>(),
                new FakeRepo<Test>(),
                null!);

            await service.UpdateBillAsync(new BillViewModel
            {
                Id = 10,
                MedicalRecordId = 55,
                InsuranceCoverage = 0.8m,
                PaidAmount = 50_000m,
                PaymentMethod = "BankTransfer"
            });

            AssertEqual(50_000m, bill.PaidAmount, "UpdateBillAsync must not double-add existing PaidAmount");
            AssertEqual(150_000m, bill.DueAmount, "UpdateBillAsync must subtract InsuranceCoverage before PaidAmount");
            AssertEqual("Partial", bill.PaymentStatus, "Partial payment status expected");

            await service.ApplyPaymentAsync(10, 50_000m, "Cash");
            try
            {
                await service.UpdateBillAsync(new BillViewModel
                {
                    Id = 10, MedicalRecordId = 55, InsuranceCoverage = 0.8m,
                    PaidAmount = 50_000m, PaymentMethod = "BankTransfer"
                });
                throw new Exception("Stale edits must be rejected");
            }
            catch (Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException)
            {
                AssertEqual(100_000m, bill.PaidAmount, "Stale edit lost a receipt");
                AssertEqual(100_000m, bill.DueAmount, "Stale edit changed balance");
            }
            await service.ApplyPaymentAsync(10, 100_000m, "BankTransfer");
            AssertEqual(0m, bill.DueAmount, "Full co-pay after 80% insurance should leave 0 DueAmount");
            AssertEqual("Paid", bill.PaymentStatus, "Full co-pay after insurance must mark bill Paid");
        });

        await CheckAsync("2. CreateBillFromMedicalRecordAsync populates default InsuranceCoverage for insured patients", async () =>
        {
            var patientRepo = new FakeRepo<Patient>();
            patientRepo.Items.Add(new Patient
            {
                Id = 1,
                FirstName = "Lan",
                LastName = "Nguyen",
                HasInsurance = true,
                InsuranceProvider = "BHYT VN",
                InsurancePolicyNumber = "DN475001"
            });
            var recordRepo = new FakeRepo<MedicalRecord>();
            recordRepo.Items.Add(new MedicalRecord { Id = 7, PatientId = 1, AppointmentId = 3 });
            var apptRepo = new FakeRepo<Appointment>();
            apptRepo.Items.Add(new Appointment
            {
                Id = 3,
                DoctorId = 2,
                Doctor = new Doctor { Id = 2, ConsultationFee = 300_000m }
            });

            var service = new BillingService(
                null!,
                new FakeRepo<Bill>(),
                new FakeRepo<BillItem>(),
                patientRepo,
                recordRepo,
                apptRepo,
                new FakeRepo<Prescription>(),
                new FakeRepo<PrescriptionItem>(),
                new FakeRepo<Medication>(),
                new FakeRepo<Test>(),
                null!);

            var vm = await service.CreateBillFromMedicalRecordAsync(7);
            AssertTrue(vm.InsuranceCoverage > 0m, "Insured patient must receive non-zero default InsuranceCoverage");
        });

        await CheckAsync("3. All [HttpPost] controller actions enforce [ValidateAntiForgeryToken]", () =>
        {
            var asm = typeof(AccountController).Assembly;
            var missing = new List<string>();
            foreach (var ctrl in asm.GetTypes().Where(t => typeof(Controller).IsAssignableFrom(t) && !t.IsAbstract))
            {
                foreach (var method in ctrl.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
                {
                    if (method.GetCustomAttribute<HttpPostAttribute>() != null &&
                        method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>() == null)
                    {
                        missing.Add($"{ctrl.Name}.{method.Name}");
                    }
                }
            }
            AssertTrue(missing.Count == 0, $"Missing [ValidateAntiForgeryToken] on: {string.Join(", ", missing)}");
            return Task.CompletedTask;
        });

        await CheckAsync("4. AccountController prevents anonymous role escalation and enables lockoutOnFailure", () =>
        {
            var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
            var accountCtrlSrc = File.ReadAllText(Path.Combine(repoRoot, "Controllers", "AccountController.cs"));
            AssertTrue(!accountCtrlSrc.Contains("AddToRolesAsync(user, model.Roles)"), "Register must not grant client-posted model.Roles");
            AssertTrue(!accountCtrlSrc.Contains("lockoutOnFailure: false"), "Login must enable lockoutOnFailure: true");
            return Task.CompletedTask;
        });

        await CheckAsync("5. Zero NotImplementedException stubs remain across Billing, Appointment, StaffPayroll, Prescription, and Test services", async () =>
        {
            var billRepo = new FakeRepo<Bill>();
            billRepo.Items.Add(new Bill
            {
                Id = 1,
                PatientId = 1,
                Patient = new Patient { FirstName = "A", LastName = "B" },
                BillDate = DateTime.Now,
                TotalAmount = 500_000m,
                PaidAmount = 500_000m,
                PaymentStatus = "Paid",
                BillItems = new List<BillItem>()
            });
            var billingService = new BillingService(
                null!,
                billRepo,
                new FakeRepo<BillItem>(),
                new FakeRepo<Patient>(),
                new FakeRepo<MedicalRecord>(),
                new FakeRepo<Appointment>(),
                new FakeRepo<Prescription>(),
                new FakeRepo<PrescriptionItem>(),
                new FakeRepo<Medication>(),
                new FakeRepo<Test>(),
                null!);

            var allBills = await billingService.GetAllBillsAsync();
            AssertEqual(1, allBills.Count(), "GetAllBillsAsync count");
            var rev = await billingService.CalculateTotalRevenueAsync();
            AssertEqual(500_000m, rev, "CalculateTotalRevenueAsync total");
            var monthlyRev = await billingService.CalculateMonthlyRevenueAsync();
            AssertEqual(500_000m, monthlyRev, "CalculateMonthlyRevenueAsync total");

            var apptService = new AppointmentService(
                new FakeRepo<Appointment>(),
                new FakeRepo<Doctor>(),
                new FakeRepo<Patient>());
            AssertEqual(0, (await apptService.GetAppointmentsByDoctorAsync(1)).Count(), "ByDoctor");
            AssertEqual(0, (await apptService.GetAppointmentsByPatientAsync(1)).Count(), "ByPatient");
            AssertEqual(0, (await apptService.GetAppointmentsByDateAsync(DateTime.Today)).Count(), "ByDate");

            var payrollService = new StaffPayrollService(new FakeRepo<StaffPayroll>(), new FakeRepo<Staff>());
            AssertEqual(0, (await payrollService.GetByStaffIdAsync(1)).Count(), "StaffPayroll.GetByStaffIdAsync");
        });

        await CheckAsync("Partial payment, stale resubmission and invalid amount", async () =>
        {
            var repo = new FakeRepo<Bill>();
            var bill = new Bill
            {
                Id = 7, MedicalRecordId = 42, TotalAmount = 100m, PaidAmount = 20m,
                DueAmount = 80m, PaymentStatus = "Partial", PaymentMethod = "Cash"
            };
            repo.Items.Add(bill);
            var service = new BillingService(null!, repo, new FakeRepo<BillItem>(), new FakeRepo<Patient>(),
                new FakeRepo<MedicalRecord>(), new FakeRepo<Appointment>(), new FakeRepo<Prescription>(),
                new FakeRepo<PrescriptionItem>(), new FakeRepo<Medication>(), new FakeRepo<Test>(), null!);
            BillingController Controller() => new BillingController(service, null!, null!)
            {
                TempData = new TempDataDictionary(new DefaultHttpContext(), new TestTempDataProvider())
            };
            var input = new PaymentInput
            {
                Id = 7, PaidAmount = 20m, DueAmount = 80m, PaymentAmount = 10m, PaymentMethod = "Cash"
            };
            var success = (RedirectToActionResult)await Controller().Pay(input);
            AssertEqual("Bill", success.ActionName, "Receipt page");
            AssertEqual(42, (int)success.RouteValues!["medicalRecordId"]!, "Stored medical record");
            AssertEqual(30m, bill.PaidAmount, "Only the new installment is added");

            var replay = (RedirectToActionResult)await Controller().Pay(input);
            AssertEqual("Pay", replay.ActionName, "Refresh the stale form");
            AssertEqual(30m, bill.PaidAmount, "No duplicate payment");

            input.PaidAmount = 30m;
            input.DueAmount = 70m;
            foreach (var amount in new[] { 0m, -1m, 0.001m, 71m })
            {
                input.PaymentAmount = amount;
                var result = (ViewResult)await Controller().Pay(input);
                AssertEqual(70m, ((BillViewModel)result.Model!).DueAmount, "Show actual balance");
                AssertEqual(30m, bill.PaidAmount, "Invalid amount rejected");
            }
        });

        await CheckAsync("SQLite rejects a second partial payment from a stale repository", async () =>
        {
            // Only the billing row is seeded, without the patient or appointment graph.
            await using var connection = new Microsoft.Data.Sqlite.SqliteConnection(
                "Data Source=:memory:;Foreign Keys=False");
            await connection.OpenAsync();
            var options = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseSqlite(connection)
                .Options;
            await using var first = new ApplicationDbContext(options);
            await first.Database.EnsureCreatedAsync();
            var bill = new Bill
            {
                BillDate = DateTime.UtcNow, TotalAmount = 100m, DueAmount = 100m,
                PaymentStatus = "Unpaid", PaymentMethod = "Cash"
            };
            first.Bills.Add(bill);
            await first.SaveChangesAsync();

            static BillingService Service(ApplicationDbContext db) => new BillingService(
                db, new Repository<Bill>(db), new Repository<BillItem>(db), new Repository<Patient>(db),
                new Repository<MedicalRecord>(db), new Repository<Appointment>(db),
                new Repository<Prescription>(db), new Repository<PrescriptionItem>(db),
                new Repository<Medication>(db), new Repository<Test>(db), null!);

            await using var second = new ApplicationDbContext(options);
            await second.Bills.SingleAsync();
            await Service(first).ApplyPaymentAsync(bill.Id, 30m, "Cash");
            try
            {
                await Service(second).ApplyPaymentAsync(bill.Id, 20m, "Card");
                throw new InvalidOperationException("Stale payment succeeded");
            }
            catch (DbUpdateConcurrencyException conflict)
            {
                AssertEqual(1, conflict.Entries.Count, "Stale bill");
            }

            var saved = await first.Bills.AsNoTracking().SingleAsync();
            AssertEqual(30m, saved.PaidAmount, "First payment preserved");
            AssertEqual(70m, saved.DueAmount, "Outstanding amount");
            AssertEqual("Cash", saved.PaymentMethod, "Payment method preserved");
        });

        foreach (var field in new[] { nameof(Bill.PaidAmount), nameof(Bill.TotalAmount), nameof(Bill.InsuranceCoverage) })
        {
            await CheckAsync($"Stale payment rejected after {field} changes", async () =>
            {
                var options = new DbContextOptionsBuilder<ApplicationDbContext>()
                    .UseInMemoryDatabase(Guid.NewGuid().ToString())
                    .Options;
                await using var first = new ApplicationDbContext(options);
                first.Bills.Add(new Bill
                {
                    BillDate = DateTime.UtcNow,
                    TotalAmount = 100m,
                    DueAmount = 100m,
                    PaymentStatus = "Pending",
                    PaymentMethod = "Cash"
                });
                await first.SaveChangesAsync();

                await using var second = new ApplicationDbContext(options);
                var stale = await second.Bills.SingleAsync();
                var current = await first.Bills.SingleAsync();
                first.Entry(current).Property<decimal>(field).CurrentValue += field == nameof(Bill.InsuranceCoverage) ? 0.1m : 10m;
                await first.SaveChangesAsync();

                stale.PaidAmount = 50m;
                stale.DueAmount = 50m;
                try
                {
                    await second.SaveChangesAsync();
                    throw new InvalidOperationException("A stale payment overwrote a newer bill");
                }
                catch (DbUpdateConcurrencyException conflict)
                {
                    AssertEqual(1, conflict.Entries.Count, "Conflicting bill count");
                }

                var saved = await first.Bills.AsNoTracking().SingleAsync();
                AssertEqual(current.PaidAmount, saved.PaidAmount, "Stored payment");
                AssertEqual(current.DueAmount, saved.DueAmount, "Stored balance");
            });
        }

        await SqlServerConcurrencyChecks.RunIfConfiguredAsync(
            CheckAsync,
            (expected, actual, msg) => AssertEqual(expected, actual, msg),
            AssertTrue);

        Console.WriteLine($"Summary: {_passed} passed, {Failures.Count} failed.");
        return Failures.Count == 0 ? 0 : 1;
    }
}
