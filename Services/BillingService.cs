using Microsoft.Data.SqlClient;
using HospitalManagement.Models.Entities;
using HospitalManagement.Models.ViewModels;
using HospitalManagement.Services.Interfaces;
using HospitalManagement.Data.Repositories;
using HospitalManagement.Data;
using Microsoft.EntityFrameworkCore;
using System.Data;

namespace HospitalManagement.Services
{
    public class BillingService : IBillingService
    {
        public const decimal DefaultInsuranceCoverage = 0.8m;

        private readonly ApplicationDbContext _context;
        private readonly IRepository<Bill> _billRepo;
        private readonly IRepository<BillItem> _billItemRepo;
        private readonly IRepository<Patient> _patientRepo;
        private readonly IRepository<MedicalRecord> _medicalRecordRepo;
        private readonly IRepository<Appointment> _appointmentRepo;
        private readonly IRepository<Prescription> _prescriptionRepo;
        private readonly IRepository<PrescriptionItem> _prescriptionItemRepo;
        private readonly IRepository<Medication> _medicationRepo;
        private readonly IRepository<Test> _testRepo;
        private readonly IHttpContextAccessor _httpContextAccessor;

        public BillingService(
            ApplicationDbContext context,
            IRepository<Bill> billRepo,
            IRepository<BillItem> billItemRepo,
            IRepository<Patient> patientRepo,
            IRepository<MedicalRecord> medicalRecordRepo,
            IRepository<Appointment> appointmentRepo,
            IRepository<Prescription> prescriptionRepo,
            IRepository<PrescriptionItem> prescriptionItemRepo,
            IRepository<Medication> medicationRepo,
            IRepository<Test> testRepo,
            IHttpContextAccessor httpContextAccessor)
        {
            _context = context;
            _billRepo = billRepo;
            _billItemRepo = billItemRepo;
            _patientRepo = patientRepo;
            _medicalRecordRepo = medicalRecordRepo;
            _appointmentRepo = appointmentRepo;
            _prescriptionRepo = prescriptionRepo;
            _prescriptionItemRepo = prescriptionItemRepo;
            _medicationRepo = medicationRepo;
            _testRepo = testRepo;
            _httpContextAccessor = httpContextAccessor;
        }

        private static decimal NormalizeCoverage(decimal coverage)
        {
            if (coverage < 0m || coverage > 1m)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(coverage),
                    "Tỷ lệ bảo hiểm y tế phải nằm trong khoảng từ 0 đến 1.");
            }
            return coverage;
        }

        private static decimal ComputeNetPayable(decimal totalAmount, decimal insuranceCoverage)
        {
            return Math.Round(totalAmount * (1m - insuranceCoverage), 2);
        }

        private static string ResolvePaymentStatus(decimal paidAmount, decimal dueAmount)
        {
            if (paidAmount <= 0m) return "Unpaid";
            return dueAmount > 0m ? "Partial" : "Paid";
        }

        public async Task<int> CreateBillAsync(BillCreateViewModel model, int medicalRecordId)
        {
            var record = await _medicalRecordRepo.GetByIdAsync(medicalRecordId);
            if (record == null)
            {
                throw new InvalidOperationException($"Không tìm thấy hồ sơ bệnh án với ID = {medicalRecordId}");
            }

            var coverage = NormalizeCoverage(model.HasInsurance ? model.InsuranceCoverage : 0m);

            var bill = new Bill
            {
                PatientId = model.PatientId,
                MedicalRecordId = medicalRecordId,
                BillDate = DateTime.Now,
                InsuranceCoverage = coverage,
                PaymentStatus = "Unpaid",
                PaymentMethod = "Unknown",
                BillItems = new List<BillItem>()
            };

            foreach (var item in model.Items ?? Enumerable.Empty<BillItemCreateViewModel>())
            {
                var subtotal = item.UnitPrice * item.Quantity;
                bill.BillItems.Add(new BillItem
                {
                    ItemName = item.ItemName,
                    ItemType = item.ItemType,
                    Quantity = item.Quantity,
                    UnitPrice = item.UnitPrice,
                    Subtotal = subtotal
                });
            }

            bill.TotalAmount = bill.BillItems.Sum(i => i.Subtotal);
            bill.DueAmount = ComputeNetPayable(bill.TotalAmount, bill.InsuranceCoverage);

            await _billRepo.AddAsync(bill);
            await _billRepo.SaveAsync();

            record.Bill = bill;
            await _medicalRecordRepo.UpdateAsync(record);
            await _medicalRecordRepo.SaveAsync();

            return bill.Id;
        }

        public Task<int> CreateBillAsync(BillCreateViewModel model)
        {
            return CreateBillAsync(model, model.MedicalRecordId);
        }

        public async Task UpdateBillAsync(BillViewModel model)
        {
            var bill = await _billRepo.GetByIdAsync(model.Id);
            if (bill == null) throw new InvalidOperationException("Bill not found");

            // Edit may be submitted from an old tab. Only Pay records a receipt.
            if (model.PaidAmount != bill.PaidAmount ||
                model.InsuranceCoverage != bill.InsuranceCoverage)
            {
                throw new DbUpdateConcurrencyException("Hóa đơn đã thay đổi. Vui lòng tải lại.");
            }
            var netPayable = ComputeNetPayable(bill.TotalAmount, bill.InsuranceCoverage);
            bill.DueAmount = Math.Max(0m, netPayable - bill.PaidAmount);
            bill.PaymentStatus = ResolvePaymentStatus(bill.PaidAmount, bill.DueAmount);

            if (bill.PaymentStatus == "Paid")
            {
                await MarkAppointmentPaidAsync(bill.MedicalRecordId);
            }

            await _billRepo.UpdateAsync(bill);
            await _billRepo.SaveAsync();
        }

        public async Task<IEnumerable<BillViewModel>> GetAllBillsAsync()
        {
            var bills = await _billRepo.GetAsync(
                includeProperties: "Patient,BillItems,MedicalRecord");

            return bills.Select(MapToViewModel).ToList();
        }

        public async Task<IEnumerable<BillViewModel>> GetBillsByPatientIdAsync(int patientId)
        {
            var bills = await _billRepo.GetAsync(
                filter: b => b.PatientId == patientId,
                includeProperties: "Patient,BillItems,MedicalRecord");

            return bills.Select(MapToViewModel).ToList();
        }

        public async Task<BillViewModel> GetBillByIdAsync(int id)
        {
            var bill = await _billRepo.GetFirstOrDefaultAsync(
                filter: b => b.Id == id,
                includeProperties: "Patient,BillItems,MedicalRecord");

            return bill == null ? null! : MapToViewModel(bill);
        }

        private static BillViewModel MapToViewModel(Bill bill)
        {
            return new BillViewModel
            {
                Id = bill.Id,
                PatientId = bill.PatientId,
                PatientName = $"{bill.Patient?.FirstName} {bill.Patient?.LastName}".Trim(),
                MedicalRecordId = bill.MedicalRecordId,
                BillDate = bill.BillDate,
                TotalAmount = bill.TotalAmount,
                PaidAmount = bill.PaidAmount,
                DueAmount = bill.DueAmount,
                InsuranceCoverage = bill.InsuranceCoverage,
                PaymentStatus = bill.PaymentStatus,
                PaymentMethod = bill.PaymentMethod,
                Items = (bill.BillItems ?? Enumerable.Empty<BillItem>()).Select(bi => new BillItemViewModel
                {
                    Id = bi.Id,
                    BillId = bi.BillId,
                    ItemName = bi.ItemName,
                    ItemType = bi.ItemType,
                    Quantity = bi.Quantity,
                    UnitPrice = bi.UnitPrice,
                    Subtotal = bi.Subtotal
                }).ToList()
            };
        }

        public async Task<BillCreateViewModel> CreateBillFromMedicalRecordAsync(int medicalRecordId)
        {
            var existingBill = await _billRepo.GetFirstOrDefaultAsync(
                b => b.MedicalRecordId == medicalRecordId);

            if (existingBill != null)
            {
                throw new InvalidOperationException("Hồ sơ này đã có bill, không thể tạo thêm.");
            }

            var record = await _medicalRecordRepo.GetByIdAsync(medicalRecordId);
            if (record == null) throw new InvalidOperationException("Không tìm thấy hồ sơ bệnh án.");

            var patient = await _patientRepo.GetByIdAsync(record.PatientId);
            if (patient == null) throw new InvalidOperationException("Không tìm thấy bệnh nhân.");

            var appointment = await _appointmentRepo.GetByIdAsync(record.AppointmentId);
            if (appointment == null) throw new InvalidOperationException("Không tìm thấy cuộc hẹn.");

            var doctor = appointment.Doctor ?? await _appointmentRepo.Context().Doctors.FindAsync(appointment.DoctorId);
            if (doctor == null) throw new InvalidOperationException("Không tìm thấy bác sĩ cho cuộc hẹn.");

            var prescriptions = await _prescriptionRepo.GetAsync(p => p.MedicalRecordId == medicalRecordId);
            var tests = await _testRepo.GetAsync(t => t.MedicalRecordId == medicalRecordId, includeProperties: "Service");

            var items = new List<BillItemCreateViewModel>
            {
                new BillItemCreateViewModel
                {
                    ItemName = "Phí khám",
                    ItemType = "Khám",
                    Quantity = 1,
                    UnitPrice = doctor.ConsultationFee
                }
            };

            foreach (var p in prescriptions)
            {
                var pItems = await _prescriptionItemRepo.GetAsync(i => i.PrescriptionId == p.Id);
                if (pItems == null) continue;

                foreach (var pi in pItems)
                {
                    var med = await _medicationRepo.GetByIdAsync(pi.MedicationId);
                    if (med == null) continue;

                    items.Add(new BillItemCreateViewModel
                    {
                        ItemName = med.Name,
                        ItemType = "Thuốc",
                        Quantity = pi.Quantity,
                        UnitPrice = med.UnitPrice
                    });
                }
            }

            foreach (var test in tests)
            {
                if (test.Service == null)
                {
                    test.Service = await _testRepo.Context().Services.FindAsync(test.ServiceId);
                    if (test.Service == null) continue;
                }

                items.Add(new BillItemCreateViewModel
                {
                    ItemName = test.Service.Name,
                    ItemType = "Dịch vụ",
                    Quantity = 1,
                    UnitPrice = test.Service.Price
                });
            }

            return new BillCreateViewModel
            {
                PatientId = patient.Id,
                PatientName = $"{patient.FirstName} {patient.LastName}".Trim(),
                HasInsurance = patient.HasInsurance,
                InsuranceCoverage = patient.HasInsurance ? DefaultInsuranceCoverage : 0m,
                InsuranceProvider = patient.InsuranceProvider,
                InsurancePolicyNumber = patient.InsurancePolicyNumber,
                Items = items,
                MedicalRecordId = medicalRecordId
            };
        }

        public async Task DeleteBillAsync(int id)
        {
            var bill = await _billRepo.GetFirstOrDefaultAsync(
                filter: b => b.Id == id,
                includeProperties: "BillItems");

            if (bill == null) throw new InvalidOperationException("Bill not found");

            foreach (var item in bill.BillItems.ToList())
            {
                await _billItemRepo.DeleteAsync(item);
            }

            await _billRepo.DeleteAsync(bill);
            await _billRepo.SaveAsync();
        }

        public async Task ApplyPaymentAsync(int billId, decimal newPaidAmount, string paymentMethod)
        {
            var bill = await _billRepo.GetByIdAsync(billId);
            if (bill == null) throw new InvalidOperationException("Bill not found");
            if (newPaidAmount <= 0m) throw new InvalidOperationException("Invalid payment amount");

            var discountedTotal = ComputeNetPayable(bill.TotalAmount, bill.InsuranceCoverage);
            var remaining = Math.Max(0m, discountedTotal - bill.PaidAmount);

            if (newPaidAmount > remaining)
            {
                throw new InvalidOperationException($"Số tiền vượt quá số còn lại: {remaining}");
            }

            bill.PaidAmount += newPaidAmount;
            bill.DueAmount = Math.Max(0m, discountedTotal - bill.PaidAmount);
            bill.PaymentMethod = paymentMethod;
            bill.PaymentStatus = ResolvePaymentStatus(bill.PaidAmount, bill.DueAmount);

            if (bill.PaymentStatus == "Paid")
            {
                await MarkAppointmentPaidAsync(bill.MedicalRecordId);
            }

            await _billRepo.UpdateAsync(bill);
            await _billRepo.SaveAsync();
        }

        private async Task MarkAppointmentPaidAsync(int medicalRecordId)
        {
            var record = await _medicalRecordRepo.GetByIdAsync(medicalRecordId);
            if (record == null) return;

            var appointment = await _appointmentRepo.GetByIdAsync(record.AppointmentId);
            if (appointment != null)
            {
                appointment.IsPaidByPatient = true;
                await _appointmentRepo.UpdateAsync(appointment);
            }
        }

        public async Task<decimal> CalculateTotalRevenueAsync()
        {
            var bills = await _billRepo.GetAllAsync();
            return bills.Sum(b => b.PaidAmount);
        }

        public async Task<decimal> CalculateMonthlyRevenueAsync()
        {
            var now = DateTime.Now;
            var bills = await _billRepo.GetAsync(
                b => b.BillDate.Year == now.Year && b.BillDate.Month == now.Month);
            return bills.Sum(b => b.PaidAmount);
        }

        public async Task<BillViewModel> GetBillByMedicalRecordIdAsync(int medicalRecordId)
        {
            var bill = await _billRepo.GetFirstOrDefaultAsync(
                filter: b => b.MedicalRecordId == medicalRecordId,
                includeProperties: "Patient,BillItems,MedicalRecord");

            return bill == null ? null! : MapToViewModel(bill);
        }

        public async Task<int> AddBillWithEncryptionAsync(BillCreateViewModel model)
        {
            var coverage = NormalizeCoverage(model.HasInsurance ? model.InsuranceCoverage : 0m);
            var items = model.Items ?? new List<BillItemCreateViewModel>();
            var total = items.Sum(i => i.UnitPrice * i.Quantity);
            var due = ComputeNetPayable(total, coverage);

            var connection = _context.Database.GetDbConnection();
            var shouldClose = connection.State != ConnectionState.Open;
            if (shouldClose)
            {
                await connection.OpenAsync();
            }

            try
            {
                await using var transaction = await connection.BeginTransactionAsync();
                bool hasCustomProc = false;
                await using (var probeCmd = connection.CreateCommand())
                {
                    probeCmd.Transaction = transaction;
                    probeCmd.CommandText = "SELECT CASE WHEN OBJECT_ID(N'dbo.sp_AddBillWithEncryption', N'P') IS NOT NULL THEN 1 ELSE 0 END;";
                    hasCustomProc = Convert.ToInt32(await probeCmd.ExecuteScalarAsync()) == 1;
                }

                int billId;
                await using (var cmd = connection.CreateCommand())
                {
                    cmd.Transaction = transaction;
                    cmd.Parameters.AddRange(new[]
                    {
                        new SqlParameter("@PatientId", model.PatientId),
                        new SqlParameter("@MedicalRecordId", model.MedicalRecordId),
                        new SqlParameter("@BillDate", DateTime.Now),
                        new SqlParameter("@TotalAmount", SqlDbType.Decimal) { Precision = 18, Scale = 2, Value = total },
                        new SqlParameter("@PaidAmount", SqlDbType.Decimal) { Precision = 18, Scale = 2, Value = 0m },
                        new SqlParameter("@DueAmount", SqlDbType.Decimal) { Precision = 18, Scale = 2, Value = due },
                        new SqlParameter("@InsuranceCoverage", SqlDbType.Decimal) { Precision = 5, Scale = 4, Value = coverage },
                        new SqlParameter("@PaymentStatus", "Unpaid"),
                        new SqlParameter("@PaymentMethod", "Unknown")
                    });

                    if (hasCustomProc)
                    {
                        cmd.CommandText = "sp_AddBillWithEncryption";
                        cmd.CommandType = CommandType.StoredProcedure;
                        var outId = new SqlParameter("@NewBillId", SqlDbType.Int) { Direction = ParameterDirection.Output };
                        cmd.Parameters.Add(outId);
                        await cmd.ExecuteNonQueryAsync();
                        billId = Convert.ToInt32(outId.Value);
                    }
                    else
                    {
                        cmd.CommandText = @"
                            INSERT INTO Bills (
                                PatientId, MedicalRecordId, BillDate, TotalAmount,
                                PaidAmount, DueAmount, InsuranceCoverage, PaymentStatus, PaymentMethod
                            )
                            OUTPUT INSERTED.Id
                            VALUES (
                                @PatientId, @MedicalRecordId, @BillDate, @TotalAmount,
                                @PaidAmount, @DueAmount, @InsuranceCoverage, @PaymentStatus, @PaymentMethod
                            );";
                        billId = Convert.ToInt32(await cmd.ExecuteScalarAsync());
                    }
                }

                foreach (var item in items)
                {
                    await using var itemCmd = connection.CreateCommand();
                    itemCmd.Transaction = transaction;
                    itemCmd.CommandText = @"
                        INSERT INTO BillItems (BillId, ItemName, ItemType, Quantity, UnitPrice, Subtotal)
                        VALUES (@BillId, @ItemName, @ItemType, @Quantity, @UnitPrice, @Subtotal);";
                    itemCmd.Parameters.AddRange(new[]
                    {
                        new SqlParameter("@BillId", billId),
                        new SqlParameter("@ItemName", item.ItemName),
                        new SqlParameter("@ItemType", item.ItemType),
                        new SqlParameter("@Quantity", item.Quantity),
                        new SqlParameter("@UnitPrice", SqlDbType.Decimal) { Precision = 18, Scale = 2, Value = item.UnitPrice },
                        new SqlParameter("@Subtotal", SqlDbType.Decimal) { Precision = 18, Scale = 2, Value = item.Quantity * item.UnitPrice }
                    });

                    await itemCmd.ExecuteNonQueryAsync();
                }

                await transaction.CommitAsync();
                return billId;
            }
            finally
            {
                if (shouldClose && connection.State == ConnectionState.Open)
                {
                    await connection.CloseAsync();
                }
            }
        }
    }
}
