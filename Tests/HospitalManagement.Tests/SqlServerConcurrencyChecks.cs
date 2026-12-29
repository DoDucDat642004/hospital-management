using HospitalManagement.Controllers;
using HospitalManagement.Data;
using HospitalManagement.Data.Repositories;
using HospitalManagement.Models.Entities;
using HospitalManagement.Models.ViewModels;
using HospitalManagement.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Linq.Expressions;

internal sealed class BarrierRepository<T> : IRepository<T> where T : class
{
    private readonly Repository<T> _inner;
    private readonly Func<Task> _afterReadBarrier;

    public BarrierRepository(Repository<T> inner, Func<Task> afterReadBarrier)
    {
        _inner = inner;
        _afterReadBarrier = afterReadBarrier;
    }

    public ApplicationDbContext Context() => _inner.Context();
    public Task<IEnumerable<T>> GetAllAsync() => _inner.GetAllAsync();
    public Task<IEnumerable<T>> GetAsync(
        Expression<Func<T, bool>>? filter = null,
        Func<IQueryable<T>, IOrderedQueryable<T>>? orderBy = null,
        string includeProperties = "") => _inner.GetAsync(filter!, orderBy!, includeProperties);

    public async Task<T> GetByIdAsync(object id)
    {
        var entity = await _inner.GetByIdAsync(id);
        await _afterReadBarrier();
        return entity;
    }

    public Task<T> GetFirstOrDefaultAsync(
        Expression<Func<T, bool>>? filter = null,
        string includeProperties = "") => _inner.GetFirstOrDefaultAsync(filter!, includeProperties);
    public Task AddAsync(T entity) => _inner.AddAsync(entity);
    public Task UpdateAsync(T entity) => _inner.UpdateAsync(entity);
    public Task DeleteAsync(object id) => _inner.DeleteAsync(id);
    public Task DeleteAsync(T entity) => _inner.DeleteAsync(entity);
    public Task<bool> AnyAsync(Expression<Func<T, bool>> filter) => _inner.AnyAsync(filter);
    public Task SaveAsync() => _inner.SaveAsync();
    public IQueryable<T> Query() => _inner.Query();
}

internal static class SqlServerConcurrencyChecks
{
    private const string EnvVar = "TEST_SQLSERVER_CONNECTION_STRING";

    private static ApplicationDbContext CreateDbContext(string connectionString)
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(connectionString)
            .Options;
        return new ApplicationDbContext(options);
    }

    private static BillingService CreateBillingService(
        ApplicationDbContext db,
        IRepository<Bill>? customBillRepo = null)
    {
        return new BillingService(
            db,
            customBillRepo ?? new Repository<Bill>(db),
            new Repository<BillItem>(db),
            new Repository<Patient>(db),
            new Repository<MedicalRecord>(db),
            new Repository<Appointment>(db),
            new Repository<Prescription>(db),
            new Repository<PrescriptionItem>(db),
            new Repository<Medication>(db),
            new Repository<Test>(db),
            null!);
    }

    private static async Task<(Patient Patient, Appointment Appointment, MedicalRecord Record)> SeedClinicalGraphAsync(
        ApplicationDbContext db,
        string tag)
    {
        var dept = new Department
        {
            Name = $"Khoa Nội {tag}",
            Description = "Khoa kiểm thử tích hợp SQL Server",
            IsActive = true
        };
        db.Departments.Add(dept);
        await db.SaveChangesAsync();

        var doctor = new Doctor
        {
            FirstName = "Minh",
            LastName = "Tran",
            Gender = "Male",
            PhoneNumber = "0901234567",
            Email = $"dr.{tag}@hospital.vn",
            Specialization = "Nội tổng quát",
            Qualifications = "CKI",
            Biography = "Bác sĩ điều trị",
            ConsultationFee = 300_000m,
            DepartmentId = dept.Id,
            IsActive = true
        };
        var patient = new Patient
        {
            FirstName = "Hoa",
            LastName = "Le",
            DateOfBirth = new DateTime(1992, 5, 10),
            Gender = "Female",
            PhoneNumber = "0912345678",
            Email = $"pt.{tag}@hospital.vn",
            Address = "TP.HCM",
            EmergencyContactName = "Nam Le",
            EmergencyContactPhone = "0987654321",
            BloodGroup = "O+",
            HasInsurance = true,
            InsuranceProvider = "BHYT VN",
            InsurancePolicyNumber = $"GD479{tag}",
            IsActive = true
        };
        db.Doctors.Add(doctor);
        db.Patients.Add(patient);
        await db.SaveChangesAsync();

        var appointment = new Appointment
        {
            PatientId = patient.Id,
            DoctorId = doctor.Id,
            AppointmentDate = DateTime.Today,
            AppointmentTime = new TimeSpan(9, 30, 0),
            Reason = "Khám định kỳ",
            Notes = "",
            Status = "Completed",
            IsPaidByPatient = false,
            IsPaidToDoctor = false
        };
        db.Appointments.Add(appointment);
        await db.SaveChangesAsync();

        var record = new MedicalRecord
        {
            PatientId = patient.Id,
            AppointmentId = appointment.Id,
            Diagnosis = "Viêm họng cấp",
            Treatment = "Điều trị ngoại trú",
            Notes = "Theo dõi 5 ngày",
            RecordDate = DateTime.Today
        };
        db.MedicalRecords.Add(record);
        await db.SaveChangesAsync();

        return (patient, appointment, record);
    }

    public static async Task RunIfConfiguredAsync(
        Func<string, Func<Task>, Task> checkAsync,
        Action<object?, object?, string> assertEqual,
        Action<bool, string> assertTrue)
    {
        var baseConnectionString = Environment.GetEnvironmentVariable(EnvVar);
        if (string.IsNullOrWhiteSpace(baseConnectionString))
        {
            Console.WriteLine($"  [INFO] Skipping live SQL Server suite ({EnvVar} not set).");
            return;
        }

        var dbName = $"QLBenhVien_Verify_{Guid.NewGuid():N}"[..30];
        var builder = new SqlConnectionStringBuilder(baseConnectionString)
        {
            InitialCatalog = dbName,
            MultipleActiveResultSets = true,
            TrustServerCertificate = true
        };
        var testConnStr = builder.ConnectionString;

        Console.WriteLine($"Running Live SQL Server EF Core Migration & Concurrency Suite against [{dbName}]...");

        try
        {
            await checkAsync("11. SQL Server EF Core MigrateAsync applies all 3 migrations with READ_COMMITTED_SNAPSHOT", async () =>
            {
                await using var db = CreateDbContext(testConnStr);
                var pendingBefore = (await db.Database.GetPendingMigrationsAsync()).ToList();
                assertEqual(3, pendingBefore.Count, "Fresh SQL Server database must list 3 pending migrations");

                await db.Database.MigrateAsync();

                var pendingAfter = (await db.Database.GetPendingMigrationsAsync()).ToList();
                var appliedAfter = (await db.Database.GetAppliedMigrationsAsync()).ToList();
                assertEqual(0, pendingAfter.Count, "Zero pending migrations after MigrateAsync");
                assertEqual(3, appliedAfter.Count, "All 3 migrations recorded in __EFMigrationsHistory");

                await using var conn = new SqlConnection(testConnStr);
                await conn.OpenAsync();

                await using var snapshotCmd = conn.CreateCommand();
                snapshotCmd.CommandText = "SELECT CAST(is_read_committed_snapshot_on AS int) FROM sys.databases WHERE name = DB_NAME();";
                var rcsi = Convert.ToInt32(await snapshotCmd.ExecuteScalarAsync());
                assertEqual(1, rcsi, "EF Core SQL Server database must enable READ_COMMITTED_SNAPSHOT");

                await using var tablesCmd = conn.CreateCommand();
                tablesCmd.CommandText = "SELECT COUNT(*) FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_TYPE = 'BASE TABLE';";
                var tableCount = Convert.ToInt32(await tablesCmd.ExecuteScalarAsync());
                assertTrue(tableCount >= 23, $"Expected at least 23 base tables including __EFMigrationsHistory, got {tableCount}");
            });

            await checkAsync("12. SQL Server DbInitializer seeds RBAC roles, demo clinical graph, and decimal(5,4) BHYT bills", async () =>
            {
                var services = new ServiceCollection();
                services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
                services.AddDbContext<ApplicationDbContext>(o => o.UseSqlServer(testConnStr));
                services.AddIdentity<ApplicationUser, IdentityRole>()
                    .AddEntityFrameworkStores<ApplicationDbContext>()
                    .AddDefaultTokenProviders();

                await using var provider = services.BuildServiceProvider();
                using (var scope = provider.CreateScope())
                {
                    await DbInitializer.Initialize(scope.ServiceProvider, seedDemoAccounts: true);
                }

                await using var verifyDb = CreateDbContext(testConnStr);
                var roles = await verifyDb.Roles.Select(r => r.Name).OrderBy(n => n).ToListAsync();
                assertEqual("Admin,Doctor,Patient,Staff", string.Join(",", roles), "Seeded RBAC roles");
                assertEqual(5, await verifyDb.Departments.CountAsync(), "Seeded departments");
                assertTrue(await verifyDb.Doctors.CountAsync() >= 3, "Seeded doctors");
                assertTrue(await verifyDb.Patients.CountAsync() >= 5, "Seeded patients");

                var bills = await verifyDb.Bills.AsNoTracking().ToListAsync();
                assertTrue(bills.All(b => b.InsuranceCoverage >= 0m && b.InsuranceCoverage <= 1m),
                    "All seeded bills must store normalized decimal(5,4) coverage ratios in [0, 1]");
                assertTrue(bills.All(b => b.MedicalRecordId > 0),
                    "All seeded bills must satisfy FK_Bills_MedicalRecords_MedicalRecordId");
            });

            await checkAsync("13. SQL Server AddBillWithEncryptionAsync commits Bill + BillItems atomically (fallback & stored procedure) and enforces unique MedicalRecordId", async () =>
            {
                await using var db = CreateDbContext(testConnStr);
                var (patient, _, record) = await SeedClinicalGraphAsync(db, "enc");
                var service = CreateBillingService(db);

                var createVm = new BillCreateViewModel
                {
                    PatientId = patient.Id,
                    MedicalRecordId = record.Id,
                    HasInsurance = true,
                    InsuranceCoverage = 0.8m,
                    Items = new List<BillItemCreateViewModel>
                    {
                        new() { ItemName = "Phí khám", ItemType = "Khám", Quantity = 1, UnitPrice = 300_000m },
                        new() { ItemName = "Xét nghiệm máu", ItemType = "Dịch vụ", Quantity = 1, UnitPrice = 200_000m }
                    }
                };

                var billId = await service.AddBillWithEncryptionAsync(createVm);
                assertTrue(billId > 0, "AddBillWithEncryptionAsync must return generated SQL Server IDENTITY Id");

                var saved = await db.Bills.Include(b => b.BillItems).AsNoTracking().SingleAsync(b => b.Id == billId);
                assertEqual(500_000.00m, saved.TotalAmount, "Persisted TotalAmount decimal(18,2)");
                assertEqual(0.8000m, saved.InsuranceCoverage, "Persisted InsuranceCoverage decimal(5,4)");
                assertEqual(100_000.00m, saved.DueAmount, "Persisted DueAmount after 80% BHYT");
                assertEqual(2, saved.BillItems.Count, "Persisted child BillItems");

                bool duplicateRejected = false;
                try
                {
                    await service.AddBillWithEncryptionAsync(createVm);
                }
                catch (SqlException ex) when (ex.Number is 2601 or 2627)
                {
                    duplicateRejected = true;
                }
                assertTrue(duplicateRejected, "IX_Bills_MedicalRecordId must reject duplicate bill for same MedicalRecord");

                await db.Database.ExecuteSqlRawAsync(@"
                    CREATE PROCEDURE dbo.sp_AddBillWithEncryption
                        @PatientId INT,
                        @MedicalRecordId INT,
                        @BillDate DATETIME2,
                        @TotalAmount DECIMAL(18,2),
                        @PaidAmount DECIMAL(18,2),
                        @DueAmount DECIMAL(18,2),
                        @InsuranceCoverage DECIMAL(5,4),
                        @PaymentStatus NVARCHAR(50),
                        @PaymentMethod NVARCHAR(50),
                        @NewBillId INT OUTPUT
                    AS
                    BEGIN
                        SET NOCOUNT ON;
                        INSERT INTO Bills (
                            PatientId, MedicalRecordId, BillDate, TotalAmount,
                            PaidAmount, DueAmount, InsuranceCoverage, PaymentStatus, PaymentMethod
                        )
                        VALUES (
                            @PatientId, @MedicalRecordId, @BillDate, @TotalAmount,
                            @PaidAmount, @DueAmount, @InsuranceCoverage, @PaymentStatus, @PaymentMethod
                        );
                        SET @NewBillId = CAST(SCOPE_IDENTITY() AS INT);
                    END;");

                var (patientSp, _, recordSp) = await SeedClinicalGraphAsync(db, "enc_sp");
                var spBillId = await service.AddBillWithEncryptionAsync(new BillCreateViewModel
                {
                    PatientId = patientSp.Id,
                    MedicalRecordId = recordSp.Id,
                    HasInsurance = true,
                    InsuranceCoverage = 0.75m,
                    Items = new List<BillItemCreateViewModel>
                    {
                        new() { ItemName = "Phí khám chuyên khoa", ItemType = "Khám", Quantity = 1, UnitPrice = 400_000m }
                    }
                });
                var savedSp = await db.Bills.Include(b => b.BillItems).AsNoTracking().SingleAsync(b => b.Id == spBillId);
                assertEqual(0.7500m, savedSp.InsuranceCoverage, "Stored-procedure path preserves exact decimal(5,4) scale");
                assertEqual(100_000.00m, savedSp.DueAmount, "Stored-procedure path computes exact 25% co-pay");
                assertEqual(1, savedSp.BillItems.Count, "Stored-procedure path persists child BillItems in same transaction");
            });

            await checkAsync("14. SQL Server 6-way parallel ApplyPaymentAsync race allows 1 winner and rejects 5 concurrent contenders", async () =>
            {
                int billId;
                int appointmentId;
                await using (var seedDb = CreateDbContext(testConnStr))
                {
                    var (patient, appointment, record) = await SeedClinicalGraphAsync(seedDb, "race6");
                    appointmentId = appointment.Id;
                    var bill = new Bill
                    {
                        PatientId = patient.Id,
                        MedicalRecordId = record.Id,
                        BillDate = DateTime.UtcNow,
                        TotalAmount = 1_000_000m,
                        InsuranceCoverage = 0.8m,
                        PaidAmount = 0m,
                        DueAmount = 200_000m,
                        PaymentStatus = "Unpaid",
                        PaymentMethod = "Unknown"
                    };
                    seedDb.Bills.Add(bill);
                    await seedDb.SaveChangesAsync();
                    billId = bill.Id;
                }

                const int contenders = 6;
                int readyCount = 0;
                var allLoaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

                var tasks = Enumerable.Range(0, contenders).Select(i => Task.Run(async () =>
                {
                    await using var workerDb = CreateDbContext(testConnStr);
                    var barrierRepo = new BarrierRepository<Bill>(
                        new Repository<Bill>(workerDb),
                        async () =>
                        {
                            if (Interlocked.Increment(ref readyCount) == contenders)
                            {
                                allLoaded.TrySetResult();
                            }
                            await allLoaded.Task.WaitAsync(TimeSpan.FromSeconds(15));
                        });
                    var workerService = CreateBillingService(workerDb, barrierRepo);
                    await workerService.ApplyPaymentAsync(billId, 50_000m, i % 2 == 0 ? "Cash" : "Card");
                })).ToArray();

                int winners = 0;
                int conflicts = 0;
                foreach (var t in tasks)
                {
                    try
                    {
                        await t;
                        winners++;
                    }
                    catch (DbUpdateConcurrencyException)
                    {
                        conflicts++;
                    }
                }

                assertEqual(1, winners, "Exactly one concurrent SQL Server cashier transaction must win");
                assertEqual(contenders - 1, conflicts, "All losing concurrent cashiers must fail with DbUpdateConcurrencyException");

                await using var verifyDb = CreateDbContext(testConnStr);
                var afterRace = await verifyDb.Bills.AsNoTracking().SingleAsync(b => b.Id == billId);
                assertEqual(50_000.00m, afterRace.PaidAmount, "Winning installment preserved without double-counting");
                assertEqual(150_000.00m, afterRace.DueAmount, "Remaining DueAmount after 1 winner");
                assertEqual("Partial", afterRace.PaymentStatus, "Bill transitions to Partial");

                await CreateBillingService(verifyDb).ApplyPaymentAsync(billId, 150_000m, "Bank Transfer");
                var settledBill = await verifyDb.Bills.AsNoTracking().SingleAsync(b => b.Id == billId);
                var settledAppt = await verifyDb.Appointments.AsNoTracking().SingleAsync(a => a.Id == appointmentId);
                assertEqual(200_000.00m, settledBill.PaidAmount, "Final settled co-pay PaidAmount");
                assertEqual(0.00m, settledBill.DueAmount, "Final settled DueAmount");
                assertEqual("Paid", settledBill.PaymentStatus, "Final settled PaymentStatus");
                assertTrue(settledAppt.IsPaidByPatient, "Settling full co-pay marks Appointment.IsPaidByPatient = true in SQL Server");
            });

            await checkAsync("15. SQL Server rejects stale updates across PaidAmount, TotalAmount, InsuranceCoverage and stale BillingController.Pay", async () =>
            {
                foreach (var field in new[] { nameof(Bill.PaidAmount), nameof(Bill.TotalAmount), nameof(Bill.InsuranceCoverage) })
                {
                    int billId;
                    await using (var seedDb = CreateDbContext(testConnStr))
                    {
                        var (patient, _, record) = await SeedClinicalGraphAsync(seedDb, $"tok_{field[..4]}");
                        var bill = new Bill
                        {
                            PatientId = patient.Id,
                            MedicalRecordId = record.Id,
                            BillDate = DateTime.UtcNow,
                            TotalAmount = 500_000m,
                            InsuranceCoverage = 0.8000m,
                            PaidAmount = 0m,
                            DueAmount = 100_000m,
                            PaymentStatus = "Unpaid",
                            PaymentMethod = "Cash"
                        };
                        seedDb.Bills.Add(bill);
                        await seedDb.SaveChangesAsync();
                        billId = bill.Id;
                    }

                    await using var connA = CreateDbContext(testConnStr);
                    await using var connB = CreateDbContext(testConnStr);

                    var staleBill = await connB.Bills.SingleAsync(b => b.Id == billId);
                    var liveBill = await connA.Bills.SingleAsync(b => b.Id == billId);

                    if (field == nameof(Bill.PaidAmount))
                    {
                        liveBill.PaidAmount = 25_000m;
                        liveBill.DueAmount = 75_000m;
                    }
                    else if (field == nameof(Bill.TotalAmount))
                    {
                        liveBill.TotalAmount = 600_000m;
                        liveBill.DueAmount = 120_000m;
                    }
                    else
                    {
                        liveBill.InsuranceCoverage = 0.7500m;
                        liveBill.DueAmount = 125_000m;
                    }
                    await connA.SaveChangesAsync();

                    staleBill.PaidAmount += 10_000m;
                    staleBill.DueAmount -= 10_000m;
                    bool rejected = false;
                    try
                    {
                        await connB.SaveChangesAsync();
                    }
                    catch (DbUpdateConcurrencyException)
                    {
                        rejected = true;
                    }
                    assertTrue(rejected, $"SQL Server must reject stale update when [{field}] changed concurrently");
                }

                await using var ctrlDb = CreateDbContext(testConnStr);
                var (pt, _, rec) = await SeedClinicalGraphAsync(ctrlDb, "ctrl");
                var ctrlBill = new Bill
                {
                    PatientId = pt.Id,
                    MedicalRecordId = rec.Id,
                    BillDate = DateTime.UtcNow,
                    TotalAmount = 200_000m,
                    InsuranceCoverage = 0m,
                    PaidAmount = 50_000m,
                    DueAmount = 150_000m,
                    PaymentStatus = "Partial",
                    PaymentMethod = "Cash"
                };
                ctrlDb.Bills.Add(ctrlBill);
                await ctrlDb.SaveChangesAsync();

                var ctrl = new BillingController(CreateBillingService(ctrlDb), null!, null!)
                {
                    TempData = new TempDataDictionary(new DefaultHttpContext(), new TestTempDataProvider())
                };
                var staleInput = new PaymentInput
                {
                    Id = ctrlBill.Id,
                    PaidAmount = 0m,
                    DueAmount = 200_000m,
                    PaymentAmount = 50_000m,
                    PaymentMethod = "Cash"
                };
                var redirect = (RedirectToActionResult)await ctrl.Pay(staleInput);
                assertEqual("Pay", redirect.ActionName, "BillingController.Pay redirects stale SQL Server form");
                var unchanged = await ctrlDb.Bills.AsNoTracking().SingleAsync(b => b.Id == ctrlBill.Id);
                assertEqual(50_000.00m, unchanged.PaidAmount, "Stale form submission does not alter SQL Server PaidAmount");
            });

            await checkAsync("16. SQL Server atomically rolls back Appointment.IsPaidByPatient if Bill concurrency check fails in SaveChanges", async () =>
            {
                int billId;
                int appointmentId;
                await using (var seedDb = CreateDbContext(testConnStr))
                {
                    var (patient, appointment, record) = await SeedClinicalGraphAsync(seedDb, "txrb");
                    appointmentId = appointment.Id;
                    var bill = new Bill
                    {
                        PatientId = patient.Id,
                        MedicalRecordId = record.Id,
                        BillDate = DateTime.UtcNow,
                        TotalAmount = 200_000m,
                        InsuranceCoverage = 0m,
                        PaidAmount = 150_000m,
                        DueAmount = 50_000m,
                        PaymentStatus = "Partial",
                        PaymentMethod = "Cash"
                    };
                    seedDb.Bills.Add(bill);
                    await seedDb.SaveChangesAsync();
                    billId = bill.Id;
                }

                var enteredBarrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var allowSave = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

                var cashierTask = Task.Run(async () =>
                {
                    await using var cashierDb = CreateDbContext(testConnStr);
                    var repo = new BarrierRepository<Bill>(
                        new Repository<Bill>(cashierDb),
                        async () =>
                        {
                            enteredBarrier.TrySetResult();
                            await allowSave.Task.WaitAsync(TimeSpan.FromSeconds(15));
                        });
                    await CreateBillingService(cashierDb, repo).ApplyPaymentAsync(billId, 50_000m, "Card");
                });

                await enteredBarrier.Task.WaitAsync(TimeSpan.FromSeconds(15));

                await using (var editorDb = CreateDbContext(testConnStr))
                {
                    var liveBill = await editorDb.Bills.SingleAsync(b => b.Id == billId);
                    liveBill.TotalAmount = 300_000m;
                    liveBill.DueAmount = 150_000m;
                    await editorDb.SaveChangesAsync();
                }

                allowSave.TrySetResult();

                bool conflictThrown = false;
                try
                {
                    await cashierTask;
                }
                catch (DbUpdateConcurrencyException)
                {
                    conflictThrown = true;
                }
                assertTrue(conflictThrown, "Final payment against concurrently increased TotalAmount must throw DbUpdateConcurrencyException");

                await using var checkDb = CreateDbContext(testConnStr);
                var finalAppt = await checkDb.Appointments.AsNoTracking().SingleAsync(a => a.Id == appointmentId);
                var finalBill = await checkDb.Bills.AsNoTracking().SingleAsync(b => b.Id == billId);
                assertTrue(!finalAppt.IsPaidByPatient, "SQL Server implicit SaveChanges transaction must roll back Appointment.IsPaidByPatient");
                assertEqual(300_000.00m, finalBill.TotalAmount, "Updated TotalAmount preserved");
                assertEqual(150_000.00m, finalBill.PaidAmount, "Stale payment rolled back");
            });
        }
        finally
        {
            await using var cleanupDb = CreateDbContext(testConnStr);
            await cleanupDb.Database.EnsureDeletedAsync();
        }
    }
}
