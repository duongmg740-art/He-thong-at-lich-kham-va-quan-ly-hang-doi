using ClinicQueue.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace ClinicQueue.Api.Data;

public static class DatabaseSeeder
{
    public static async Task SeedAsync(ClinicDbContext db, CancellationToken cancellationToken)
    {
        await db.Database.EnsureCreatedAsync(cancellationToken);
        if (await db.Doctors.AnyAsync(cancellationToken))
        {
            return;
        }

        var doctors = new[]
        {
            new Doctor
            {
                Name = "BS. Nguyễn Minh Anh",
                Specialty = "Tim mạch",
                Room = "P. 201",
                Description = "Khám và tư vấn các bệnh lý tim mạch."
            },
            new Doctor
            {
                Name = "BS. Trần Quốc Bảo",
                Specialty = "Nội tổng quát",
                Room = "P. 305",
                Description = "Khám sức khỏe tổng quát cho người lớn."
            },
            new Doctor
            {
                Name = "BS. Lê Thu Hà",
                Specialty = "Nhi khoa",
                Room = "P. 108",
                Description = "Chăm sóc sức khỏe trẻ em và tư vấn dinh dưỡng."
            }
        };

        db.Doctors.AddRange(doctors);
        await db.SaveChangesAsync(cancellationToken);

        var today = DateTime.Today;
        foreach (var doctor in doctors)
        {
            for (var day = 1; day <= 7; day++)
            {
                foreach (var hour in new[] { 9, 11, 14 })
                {
                    db.AppointmentSlots.Add(new AppointmentSlot
                    {
                        DoctorId = doctor.Id,
                        Doctor = doctor,
                        StartsAt = today.AddDays(day).AddHours(hour),
                        Capacity = 5
                    });
                }
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}
