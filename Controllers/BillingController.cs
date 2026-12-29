using HospitalManagement.Services.Interfaces;
using HospitalManagement.Models.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Threading.Tasks;
using X.PagedList.Extensions;

namespace HospitalManagement.Controllers
{
    [Authorize(Policy = "BillingControllerAccess")]
    public class BillingController : Controller
    {
        private readonly IBillingService _billingService;
        private readonly IPatientService _patientService;
        private readonly IMedicalRecordService _medicalRecordService;

        public BillingController(
            IBillingService billingService,
            IPatientService patientService,
            IMedicalRecordService medicalRecordService)
        {
            _billingService = billingService;
            _patientService = patientService;
            _medicalRecordService = medicalRecordService;
        }

        public async Task<IActionResult> ListPatient(int? page, string? keyword)
        {
            int pageNumber = page ?? 1;
            int pageSize = 5;

            var patients = await _patientService.GetAllPatientsAsync();

            if (!string.IsNullOrEmpty(keyword))
            {
                keyword = keyword.ToLower();
                patients = patients.Where(u =>
                    !string.IsNullOrEmpty(u.FullName) && u.FullName.ToLower().Contains(keyword)
                );
            }

            ViewBag.Keyword = keyword;

            var pagedList = patients.ToPagedList(pageNumber, pageSize);
            return View(pagedList);

        }

        public async Task<IActionResult> ListMedicalRecord(int patientId, int? page, string? keyword)
        {
            int pageNumber = page ?? 1;
            int pageSize = 5;

            var medicalRecords = await _medicalRecordService.GetMedicalRecordsByPatientIdAsync(patientId);

            if (!string.IsNullOrEmpty(keyword))
            {
                keyword = keyword.ToLower();
                medicalRecords = medicalRecords.Where(u =>
                    (!string.IsNullOrEmpty(u.PatientName) && u.PatientName.ToLower().Contains(keyword)) ||
                    (!string.IsNullOrEmpty(u.DoctorName) && u.DoctorName.ToLower().Contains(keyword))
                );
            }

            ViewBag.Keyword = keyword;

            var pagedList = medicalRecords.ToPagedList(pageNumber, pageSize);
            return View(pagedList);
        }

        public async Task<IActionResult> Bill(int medicalRecordId)
        {
            var bill = await _billingService.GetBillByMedicalRecordIdAsync(medicalRecordId);
            if (bill == null)
            {
                TempData["ErrorMessage"] = "Không tìm thấy hóa đơn cho hồ sơ này.";
                var record = await _medicalRecordService.GetMedicalRecordByIdAsync(medicalRecordId);
                if (record != null)
                {
                    return RedirectToAction("ListMedicalRecord", new { patientId = record.PatientId });
                }
                return RedirectToAction("ListPatient");
            }

            return View(bill);
        }



        public async Task<IActionResult> Details(int id)
        {
            var bill = await _billingService.GetBillByIdAsync(id);
            if (bill == null)
            {
                return NotFound();
            }
            return View(bill);
        }

        [HttpGet]
        public async Task<IActionResult> CreateFromMedicalRecord(int medicalRecordId)
        {
            var bill = await _billingService.CreateBillFromMedicalRecordAsync(medicalRecordId);
            if (bill == null)
            {
                return NotFound();
            }
            return View("CreateFromMedicalRecord", bill);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]

        public async Task<IActionResult> CreateFromMedicalRecord(BillCreateViewModel model)
        {
            if (!ModelState.IsValid)
                return View(model);

            await _billingService.AddBillWithEncryptionAsync(model);
            return RedirectToAction("ListMedicalRecord", new { patientId = model.PatientId });
        }


        [HttpGet]
        public async Task<IActionResult> Pay(int id)
        {
            var bill = await _billingService.GetBillByIdAsync(id);
            if (bill == null) return NotFound();
            return View("Pay", bill);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Pay(PaymentInput model)
        {
            var current = await _billingService.GetBillByIdAsync(model.Id);
            if (current == null) return NotFound();

            if (current.DueAmount <= 0m || current.PaymentStatus == "Paid")
            {
                TempData["Error"] = "Hóa đơn đã được thanh toán đầy đủ.";
                return RedirectToAction(nameof(Pay), new { id = current.Id });
            }

            if (model.PaidAmount != current.PaidAmount || model.DueAmount != current.DueAmount)
            {
                TempData["Error"] = "Hóa đơn đã thay đổi. Kiểm tra số dư trước khi tiếp tục.";
                return RedirectToAction(nameof(Pay), new { id = current.Id });
            }

            if (model.PaymentAmount <= 0m || model.PaymentAmount > current.DueAmount ||
                decimal.Round(model.PaymentAmount, 2) != model.PaymentAmount)
            {
                ModelState.AddModelError(nameof(model.PaymentAmount),
                    $"Nhập số tiền lớn hơn 0, không quá {current.DueAmount:C} và tối đa hai chữ số thập phân.");
            }
            if (model.PaymentMethod is not ("Cash" or "Card" or "Bank Transfer"))
            {
                ModelState.AddModelError(nameof(model.PaymentMethod), "Phương thức thanh toán không hợp lệ.");
            }
            if (!ModelState.IsValid) return View("Pay", current);

            try
            {
                await _billingService.ApplyPaymentAsync(current.Id, model.PaymentAmount, model.PaymentMethod);
            }
            catch (Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException)
            {
                TempData["Error"] = "Hóa đơn đã thay đổi. Kiểm tra số dư trước khi tiếp tục.";
                return RedirectToAction(nameof(Pay), new { id = current.Id });
            }

            TempData["Success"] = "Thanh toán thành công.";
            return RedirectToAction(nameof(Bill), new { medicalRecordId = current.MedicalRecordId });
        }

        public async Task<IActionResult> Edit(int id)
        {
            var bill = await _billingService.GetBillByIdAsync(id);
            if (bill == null)
            {
                return NotFound();
            }
            return View(bill);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(BillViewModel model)
        {
            if (ModelState.IsValid)
            {
                try
                {
                    await _billingService.UpdateBillAsync(model);
                }
                catch (Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException)
                {
                    TempData["Error"] = "Hóa đơn đã thay đổi. Kiểm tra số dư trước khi tiếp tục.";
                    return RedirectToAction(nameof(Edit), new { id = model.Id });
                }
                var updatedBill = await _billingService.GetBillByIdAsync(model.Id);
                return RedirectToAction(nameof(Bill), new { medicalRecordId = updatedBill?.MedicalRecordId ?? model.MedicalRecordId });
            }
            return View(model);
        }

        public async Task<IActionResult> Delete(int id)
        {
            var bill = await _billingService.GetBillByIdAsync(id);
            if (bill == null)
            {
                return NotFound();
            }
            return View(bill);
        }

        [HttpPost, ActionName("Delete")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteConfirmed(int id)
        {
            try
            {
                await _billingService.DeleteBillAsync(id);
                TempData["Success"] = "Đã xóa hóa đơn thành công.";
            }
            catch (Exception ex)
            {
                TempData["Error"] = $"Không thể xóa hóa đơn: {ex.Message}";
            }

            return RedirectToAction(nameof(ListPatient));
        }

    }
}
