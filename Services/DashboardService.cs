using HospitalManagement.Data;
using HospitalManagement.Models.ViewModels;
using HospitalManagement.Services.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace HospitalManagement.Services
{
    public class DashboardService : IDashboardService
    {
        private readonly ApplicationDbContext _context;

        public DashboardService(ApplicationDbContext context)
        {
            _context = context ?? throw new ArgumentNullException(nameof(context));
        }

        public async Task<DashboardViewModel> GetDashboardDataAsync()
        {
            var today = DateTime.Today;
            var tomorrow = today.AddDays(1);
            var monthStart = new DateTime(today.Year, today.Month, 1);
            var nextMonthStart = monthStart.AddMonths(1);
            var sixMonthsAgo = monthStart.AddMonths(-5);

            var totalPatients = await _context.Patients
                .AsNoTracking()
                .CountAsync(p => p.IsActive);

            var totalDoctors = await _context.Doctors
                .AsNoTracking()
                .CountAsync(d => d.IsActive);

            var totalAppointments = await _context.Appointments
                .AsNoTracking()
                .CountAsync(a => a.IsActive);

            var todayAppointments = await _context.Appointments
                .AsNoTracking()
                .CountAsync(a => a.IsActive && a.AppointmentDate >= today && a.AppointmentDate < tomorrow);

            var totalRevenue = await _context.Bills
                .AsNoTracking()
                .SumAsync(b => (decimal?)b.PaidAmount) ?? 0m;

            var monthlyRevenue = await _context.Bills
                .AsNoTracking()
                .Where(b => b.BillDate >= monthStart && b.BillDate < nextMonthStart)
                .SumAsync(b => (decimal?)b.PaidAmount) ?? 0m;

            var revenueByMonthRows = await _context.Bills
                .AsNoTracking()
                .Where(b => b.BillDate >= sixMonthsAgo)
                .GroupBy(b => new { b.BillDate.Year, b.BillDate.Month })
                .Select(g => new
                {
                    g.Key.Year,
                    g.Key.Month,
                    Total = g.Sum(x => x.PaidAmount)
                })
                .OrderBy(x => x.Year)
                .ThenBy(x => x.Month)
                .ToListAsync();

            var revenueByMonth = revenueByMonthRows.ToDictionary(
                x => $"{x.Year:D4}-{x.Month:D2}",
                x => x.Total);

            var recentAppointments = await _context.Appointments
                .AsNoTracking()
                .Where(a => a.IsActive)
                .OrderByDescending(a => a.AppointmentDate)
                .ThenByDescending(a => a.AppointmentTime)
                .Take(10)
                .Select(a => new AppointmentViewModels
                {
                    Id = a.Id,
                    PatientId = a.PatientId,
                    PatientName = a.Patient != null
                        ? ((a.Patient.FirstName ?? string.Empty) + " " + (a.Patient.LastName ?? string.Empty)).Trim()
                        : string.Empty,
                    DoctorId = a.DoctorId,
                    DoctorName = a.Doctor != null
                        ? ((a.Doctor.FirstName ?? string.Empty) + " " + (a.Doctor.LastName ?? string.Empty)).Trim()
                        : string.Empty,
                    AppointmentDate = a.AppointmentDate,
                    AppointmentTime = a.AppointmentTime,
                    Reason = a.Reason ?? string.Empty,
                    Notes = a.Notes ?? string.Empty,
                    Status = a.Status ?? string.Empty,
                    CreatedAt = a.CreatedAt,
                    HasMedicalRecord = a.MedicalRecord != null,
                    IsPaid = a.IsPaidByPatient
                })
                .ToListAsync();

            var departmentRows = await _context.Appointments
                .AsNoTracking()
                .Where(a => a.IsActive
                    && a.Doctor != null
                    && a.Doctor.Department != null
                    && a.Doctor.Department.Name != null
                    && a.Doctor.Department.Name.Trim() != string.Empty)
                .GroupBy(a => a.Doctor!.Department!.Name.Trim())
                .Select(g => new
                {
                    Department = g.Key,
                    Count = g.Count()
                })
                .OrderByDescending(x => x.Count)
                .ThenBy(x => x.Department)
                .ToListAsync();

            var appointmentsByDepartment = departmentRows.ToDictionary(
                x => x.Department,
                x => x.Count);

            var genderRows = await _context.Patients
                .AsNoTracking()
                .Where(p => p.IsActive
                    && p.Gender != null
                    && p.Gender.Trim() != string.Empty)
                .GroupBy(p => p.Gender!.Trim())
                .Select(g => new
                {
                    Gender = g.Key,
                    Count = g.Count()
                })
                .OrderByDescending(x => x.Count)
                .ThenBy(x => x.Gender)
                .ToListAsync();

            var patientsByGender = genderRows.ToDictionary(
                x => x.Gender,
                x => x.Count);

            return new DashboardViewModel
            {
                TotalPatients = totalPatients,
                TotalDoctors = totalDoctors,
                TotalAppointments = totalAppointments,
                TodayAppointments = todayAppointments,
                TotalRevenue = totalRevenue,
                MonthlyRevenue = monthlyRevenue,
                RecentAppointments = recentAppointments,
                AppointmentsByDepartment = appointmentsByDepartment,
                PatientsByGender = patientsByGender,
                RevenueByMonth = revenueByMonth
            };
        }
    }
}
