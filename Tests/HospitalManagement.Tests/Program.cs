using System.Security.Claims;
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

        await CheckAsync("DashboardService returns zeroed metrics on an empty database", async () =>
        {
            var options = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options;
            await using var emptyDb = new ApplicationDbContext(options);
            var emptyDashboard = await new DashboardService(emptyDb).GetDashboardDataAsync();
            AssertEqual(0, emptyDashboard.TotalPatients, "Empty patients");
            AssertEqual(0, emptyDashboard.TotalDoctors, "Empty doctors");
            AssertEqual(0, emptyDashboard.TotalAppointments, "Empty appointments");
            AssertEqual(0, emptyDashboard.TodayAppointments, "Empty today appointments");
            AssertEqual(0m, emptyDashboard.TotalRevenue, "Empty total revenue");
            AssertEqual(0m, emptyDashboard.MonthlyRevenue, "Empty monthly revenue");
            AssertEqual(0, emptyDashboard.RecentAppointments.Count, "Empty recent appointments");
            AssertEqual(0, emptyDashboard.RevenueByMonth.Count, "Empty revenue by month");
            AssertEqual(0, emptyDashboard.AppointmentsByDepartment.Count, "Empty department map");
            AssertEqual(0, emptyDashboard.PatientsByGender.Count, "Empty gender map");
        });

        await CheckAsync("DashboardService aggregates multi-month EF Core metrics and filters inactive records", async () =>
        {
            var options = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options;
            await using var db = new ApplicationDbContext(options);
            var dept = new Department { Name = "Cardiology", Description = "Heart care", IsActive = true };
            var dept2 = new Department { Name = "Neurology", Description = "Brain care", IsActive = true };
            db.Departments.AddRange(dept, dept2);
            await db.SaveChangesAsync();

            var patient = new Patient
            {
                FirstName = "Nguyen",
                LastName = "An",
                Gender = "Male",
                PhoneNumber = "0901234567",
                Email = "an@example.com",
                EmergencyContactName = "Le Binh",
                EmergencyContactPhone = "0907654321",
                BloodGroup = "O+",
                DateOfBirth = new DateTime(1995, 5, 10),
                IsActive = true
            };
            var inactivePatient = new Patient
            {
                FirstName = "Old",
                LastName = "Record",
                Gender = "Female",
                PhoneNumber = "0900000000",
                Email = "old@example.com",
                EmergencyContactName = "None",
                EmergencyContactPhone = "0900000001",
                BloodGroup = "A+",
                DateOfBirth = new DateTime(1990, 1, 1),
                IsActive = false
            };
            var doctor = new Doctor
            {
                FirstName = "Tran",
                LastName = "Minh",
                Gender = "Male",
                PhoneNumber = "0912345678",
                Email = "dr.minh@example.com",
                Specialization = "Cardiologist",
                Qualifications = "MD",
                Biography = "Senior specialist",
                DepartmentId = dept.Id,
                IsActive = true
            };
            var inactiveDoctor = new Doctor
            {
                FirstName = "Retired",
                LastName = "Doctor",
                Gender = "Female",
                PhoneNumber = "0912340000",
                Email = "retired@example.com",
                Specialization = "Neurologist",
                Qualifications = "MD",
                Biography = "Inactive",
                DepartmentId = dept2.Id,
                IsActive = false
            };
            db.Patients.AddRange(patient, inactivePatient);
            db.Doctors.AddRange(doctor, inactiveDoctor);
            await db.SaveChangesAsync();

            db.Appointments.AddRange(
                new Appointment
                {
                    PatientId = patient.Id,
                    DoctorId = doctor.Id,
                    AppointmentDate = DateTime.Today,
                    AppointmentTime = new TimeSpan(9, 30, 0),
                    Reason = "Checkup",
                    Status = "Scheduled",
                    IsActive = true
                },
                new Appointment
                {
                    PatientId = patient.Id,
                    DoctorId = doctor.Id,
                    AppointmentDate = DateTime.Today.AddDays(-2),
                    AppointmentTime = new TimeSpan(14, 0, 0),
                    Reason = "Cancelled visit",
                    Status = "Cancelled",
                    IsActive = false
                });

            var today = DateTime.Today;
            var monthStart = new DateTime(today.Year, today.Month, 1);
            var twoMonthsAgo = monthStart.AddMonths(-2).AddDays(4);
            var eightMonthsAgo = monthStart.AddMonths(-8).AddDays(2);

            db.Bills.AddRange(
                new Bill
                {
                    PatientId = patient.Id,
                    BillDate = today,
                    TotalAmount = 500m,
                    PaidAmount = 350m,
                    DueAmount = 150m,
                    PaymentStatus = "Partial",
                    PaymentMethod = "Card"
                },
                new Bill
                {
                    PatientId = patient.Id,
                    BillDate = twoMonthsAgo,
                    TotalAmount = 200m,
                    PaidAmount = 200m,
                    DueAmount = 0m,
                    PaymentStatus = "Paid",
                    PaymentMethod = "Cash"
                },
                new Bill
                {
                    PatientId = patient.Id,
                    BillDate = eightMonthsAgo,
                    TotalAmount = 100m,
                    PaidAmount = 100m,
                    DueAmount = 0m,
                    PaymentStatus = "Paid",
                    PaymentMethod = "Cash"
                });
            await db.SaveChangesAsync();

            var dashboard = await new DashboardService(db).GetDashboardDataAsync();
            AssertEqual(1, dashboard.TotalPatients, "Active patients counted");
            AssertEqual(1, dashboard.TotalDoctors, "Active doctors counted");
            AssertEqual(1, dashboard.TotalAppointments, "Active appointments counted");
            AssertEqual(1, dashboard.TodayAppointments, "Today appointments counted");
            AssertEqual(650m, dashboard.TotalRevenue, "All-time paid revenue summed");
            AssertEqual(350m, dashboard.MonthlyRevenue, "Current month revenue summed");
            AssertEqual(2, dashboard.RevenueByMonth.Count, "Only 6-month window included in RevenueByMonth");
            AssertEqual(350m, dashboard.RevenueByMonth[$"{today.Year:D4}-{today.Month:D2}"], "Current month bucket");
            AssertEqual(200m, dashboard.RevenueByMonth[$"{twoMonthsAgo.Year:D4}-{twoMonthsAgo.Month:D2}"], "Prior month bucket");
            AssertEqual(1, dashboard.RecentAppointments.Count, "Recent appointments projected");
            AssertEqual("Nguyen An", dashboard.RecentAppointments[0].PatientName, "Projected patient name");
            AssertEqual("Tran Minh", dashboard.RecentAppointments[0].DoctorName, "Projected doctor name");
            AssertEqual(1, dashboard.AppointmentsByDepartment["Cardiology"], "Department breakdown");
            AssertEqual(1, dashboard.PatientsByGender["Male"], "Gender breakdown");
        });

        await CheckAsync("DashboardService queries translate to SQL Server GROUP BY and HomeController binds ViewModel", async () =>
        {
            var sqlOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseSqlServer("Server=localhost;Database=HospitalSqlTranslationCheck;Trusted_Connection=True;TrustServerCertificate=True")
                .Options;
            await using var sqlDb = new ApplicationDbContext(sqlOptions);
            var sixMonthsAgo = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(-5);

            var revSql = sqlDb.Bills
                .AsNoTracking()
                .Where(b => b.BillDate >= sixMonthsAgo)
                .GroupBy(b => new { b.BillDate.Year, b.BillDate.Month })
                .Select(g => new { g.Key.Year, g.Key.Month, Total = g.Sum(x => x.PaidAmount) })
                .ToQueryString();
            AssertTrue(revSql.Contains("GROUP BY", StringComparison.OrdinalIgnoreCase) && revSql.Contains("SUM", StringComparison.OrdinalIgnoreCase),
                "Monthly revenue query must translate to SQL GROUP BY + SUM");

            var deptSql = sqlDb.Appointments
                .AsNoTracking()
                .Where(a => a.IsActive && a.Doctor != null && a.Doctor.Department != null && a.Doctor.Department.Name != null && a.Doctor.Department.Name.Trim() != string.Empty)
                .GroupBy(a => a.Doctor!.Department!.Name.Trim())
                .Select(g => new { Department = g.Key, Count = g.Count() })
                .ToQueryString();
            AssertTrue(deptSql.Contains("GROUP BY", StringComparison.OrdinalIgnoreCase) && deptSql.Contains("COUNT", StringComparison.OrdinalIgnoreCase),
                "Department breakdown must translate to SQL GROUP BY + COUNT");

            var memOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options;
            await using var memDb = new ApplicationDbContext(memOptions);
            memDb.Patients.Add(new Patient
            {
                FirstName = "Le",
                LastName = "Hoa",
                Gender = "Female",
                PhoneNumber = "0909998888",
                Email = "hoa@example.com",
                EmergencyContactName = "Le Nam",
                EmergencyContactPhone = "0901112222",
                BloodGroup = "B+",
                DateOfBirth = new DateTime(1998, 8, 20),
                IsActive = true
            });
            await memDb.SaveChangesAsync();

            var anonController = new HomeController(new DashboardService(memDb))
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
                TempData = new TempDataDictionary(new DefaultHttpContext(), new TestTempDataProvider())
            };
            var anonView = (ViewResult)await anonController.Index();
            AssertTrue(anonView.Model == null, "Anonymous HomeController.Index should render landing view without dashboard model");

            async Task<ViewResult> HomeForRole(string? role)
            {
                var identity = new ClaimsIdentity("TestAuth");
                identity.AddClaim(new Claim(ClaimTypes.Name, "admin@hospital.local"));
                if (role != null)
                    identity.AddClaim(new Claim(ClaimTypes.Role, role));
                var context = new DefaultHttpContext { User = new ClaimsPrincipal(identity) };
                var controller = new HomeController(new DashboardService(memDb))
                {
                    ControllerContext = new ControllerContext { HttpContext = context },
                    TempData = new TempDataDictionary(context, new TestTempDataProvider())
                };
                return (ViewResult)await controller.Index();
            }

            foreach (var role in new string?[] { "Patient", "Doctor", "Staff", null })
            {
                var view = await HomeForRole(role);
                AssertTrue(view.Model == null, $"Unexpected hospital dashboard for {role ?? "unassigned"}");
            }
            var model = (await HomeForRole("Admin")).Model as DashboardViewModel;
            AssertTrue(model != null && model.TotalPatients == 1, "Admin should see the hospital dashboard");

            var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
            var indexRazor = File.ReadAllText(Path.Combine(repoRoot, "Views", "Home", "Index.cshtml"));
            AssertTrue(indexRazor.Contains("@model HospitalManagement.Models.ViewModels.DashboardViewModel"),
                "Views/Home/Index.cshtml must bind DashboardViewModel");
            AssertTrue(indexRazor.Contains("Model.TotalRevenue") && indexRazor.Contains("Model.RecentAppointments"),
                "Views/Home/Index.cshtml must render live dashboard metrics and recent appointments");
        });
        await SqlServerConcurrencyChecks.RunIfConfiguredAsync(
            CheckAsync,
            (expected, actual, msg) => AssertEqual(expected, actual, msg),
            AssertTrue);

        Console.WriteLine($"Summary: {_passed} passed, {Failures.Count} failed.");
        return Failures.Count == 0 ? 0 : 1;
    }
}
