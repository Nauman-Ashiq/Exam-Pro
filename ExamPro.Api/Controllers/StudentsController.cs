using ExamPro.Api.Contracts;
using ExamPro.Api.Data;
using ExamPro.Api.Models;
using ExamPro.Api.Security;
using ExamPro.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace ExamPro.Api.Controllers;

[Route("api/students")]
public class StudentsController(ExamDbContext db, AuditService audit) : ApiControllerBase
{
    [HttpGet, AdminOnly]
    public async Task<IEnumerable<StudentDto>> Get() =>
        await db.Students.OrderBy(s => s.FullName)
            .Select(s => new StudentDto(s.Id, s.FullName, s.RollNumber, s.Department, s.Semester, s.IsActive))
            .ToListAsync();

    /// <summary>Student portal sign-in by roll number. Returns only that student.</summary>
    [HttpPost("lookup"), EnableRateLimiting("public")]
    public async Task<IActionResult> Lookup(StudentLookupRequest request)
    {
        var roll = Clean(request.RollNumber);
        if (roll.Length == 0) return Fail(400, "Please enter your roll number.");

        var student = await db.Students
            .Where(s => s.RollNumber == roll && s.IsActive)
            .Select(s => new StudentDto(s.Id, s.FullName, s.RollNumber, s.Department, s.Semester, s.IsActive))
            .FirstOrDefaultAsync();

        return student is null
            ? Fail(404, "No active student was found with this roll number.")
            : Ok(student);
    }

    [HttpPost, AdminOnly]
    public async Task<IActionResult> Create(SaveStudentRequest request)
    {
        var error = Validate(request);
        if (error != null) return Fail(400, error);

        var roll = Clean(request.RollNumber);
        if (await db.Students.AnyAsync(s => s.RollNumber == roll))
            return Fail(409, "This roll number already exists.");

        var student = new Student
        {
            FullName = Clean(request.FullName),
            RollNumber = roll,
            // Optional fields: a missing value in the JSON arrives as null.
            Department = Clean(request.Department),
            Semester = Clean(request.Semester)
        };
        db.Students.Add(student);
        await db.SaveChangesAsync();

        audit.Record("Student.Create", $"#{student.Id} {student.RollNumber} {student.FullName}");
        await db.SaveChangesAsync();

        return Ok(ToDto(student));
    }

    [HttpPut("{id:int}"), AdminOnly]
    public async Task<IActionResult> Update(int id, SaveStudentRequest request)
    {
        var error = Validate(request);
        if (error != null) return Fail(400, error);

        var student = await db.Students.FindAsync(id);
        if (student is null) return Fail(404, "Student not found.");

        var roll = Clean(request.RollNumber);
        if (await db.Students.AnyAsync(s => s.RollNumber == roll && s.Id != id))
            return Fail(409, "Another student already uses this roll number.");

        student.FullName = Clean(request.FullName);
        student.RollNumber = roll;
        student.Department = Clean(request.Department);
        student.Semester = Clean(request.Semester);

        audit.Record("Student.Update", $"#{student.Id} {student.RollNumber} {student.FullName}");
        await db.SaveChangesAsync();
        return Ok(ToDto(student));
    }

    [HttpDelete("{id:int}"), AdminOnly]
    public Task<IActionResult> Deactivate(int id) => SetActive(id, false);

    [HttpPost("{id:int}/activate"), AdminOnly]
    public Task<IActionResult> Activate(int id) => SetActive(id, true);

    private async Task<IActionResult> SetActive(int id, bool active)
    {
        var student = await db.Students.FindAsync(id);
        if (student is null) return Fail(404, "Student not found.");
        student.IsActive = active;
        audit.Record(active ? "Student.Activate" : "Student.Deactivate", $"#{student.Id} {student.RollNumber}");
        await db.SaveChangesAsync();
        return NoContent();
    }

    private static string? Validate(SaveStudentRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.FullName) || string.IsNullOrWhiteSpace(request.RollNumber))
            return "Full name and roll number are required.";
        if (Clean(request.RollNumber).Length > 50)
            return "Roll number must be 50 characters or fewer.";
        if (Clean(request.FullName).Length > 150)
            return "Full name must be 150 characters or fewer.";
        return null;
    }

    private static StudentDto ToDto(Student s) =>
        new(s.Id, s.FullName, s.RollNumber, s.Department, s.Semester, s.IsActive);
}
