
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
    // GET: api/students
    // Admin: Get all students
    [HttpGet, AdminOnly]
    public async Task<IEnumerable<StudentDto>> Get() =>
        await db.Students.OrderBy(s => s.FullName)
            .Select(s => new StudentDto(
                s.Id,
                s.FullName,
                s.RollNumber,
                s.Department,
                s.Semester,
                s.IsActive))
            .ToListAsync();


    // POST: api/students/lookup
    // Student portal sign-in by roll number
    [HttpPost("lookup"), EnableRateLimiting("public")]
    public async Task<IActionResult> Lookup(StudentLookupRequest request)
    {
        var roll = Clean(request.RollNumber);

        if (roll.Length == 0)
            return Fail(400, "Please enter your roll number.");

        var student = await db.Students
            .Where(s => s.RollNumber == roll && s.IsActive)
            .Select(s => new StudentDto(
                s.Id,
                s.FullName,
                s.RollNumber,
                s.Department,
                s.Semester,
                s.IsActive))
            .FirstOrDefaultAsync();

        return student is null
            ? Fail(404, "No active student was found with this roll number.")
            : Ok(student);
    }


    // POST: api/students
    // Admin: Create one student
    [HttpPost, AdminOnly]
    public async Task<IActionResult> Create(SaveStudentRequest request)
    {
        var error = Validate(request);

        if (error != null)
            return Fail(400, error);

        var roll = Clean(request.RollNumber);

        if (await db.Students.AnyAsync(s => s.RollNumber == roll))
            return Fail(409, "This roll number already exists.");

        var student = new Student
        {
            FullName = Clean(request.FullName),
            RollNumber = roll,
            Department = Clean(request.Department),
            Semester = Clean(request.Semester)
        };

        db.Students.Add(student);
        await db.SaveChangesAsync();

        audit.Record(
            "Student.Create",
            $"#{student.Id} {student.RollNumber} {student.FullName}"
        );

        await db.SaveChangesAsync();

        return Ok(ToDto(student));
    }


    // POST: api/students/bulk
    // Admin: Import multiple students using JSON array
    [HttpPost("bulk"), AdminOnly]
    public async Task<IActionResult> BulkCreate(
        [FromBody] List<SaveStudentRequest>? requests)
    {
        if (requests == null || requests.Count == 0)
            return Fail(400, "Please provide a list of students.");

        if (requests.Count > 1000)
            return Fail(400, "Maximum 1000 students allowed per upload.");

        // Step 1: Validate all uploaded students
        for (int i = 0; i < requests.Count; i++)
        {
            var error = Validate(requests[i]);

            if (error != null)
                return Fail(400, $"Student at position {i + 1}: {error}");
        }

        // Step 2: Get uploaded roll numbers
        var incomingRolls = requests
            .Select(s => Clean(s.RollNumber))
            .Distinct()
            .ToList();

        // Step 3: Find existing students in database
        var existingRolls = await db.Students
            .Where(s => incomingRolls.Contains(s.RollNumber))
            .Select(s => s.RollNumber)
            .ToListAsync();

        var existingSet = new HashSet<string>(
            existingRolls,
            StringComparer.OrdinalIgnoreCase
        );

        var insertedStudents = new List<Student>();
        var skippedRollNumbers = new List<string>();

        // Step 4: Process uploaded students
        foreach (var request in requests)
        {
            var roll = Clean(request.RollNumber);

            // Skip existing or duplicate roll numbers
            if (!existingSet.Add(roll))
            {
                skippedRollNumbers.Add(roll);
                continue;
            }

            var student = new Student
            {
                FullName = Clean(request.FullName),
                RollNumber = roll,
                Department = Clean(request.Department),
                Semester = Clean(request.Semester)
            };

            db.Students.Add(student);
            insertedStudents.Add(student);
        }

        // Step 5: Save new students
        await db.SaveChangesAsync();

        // Step 6: Record audit information
        foreach (var student in insertedStudents)
        {
            audit.Record(
                "Student.BulkCreate",
                $"#{student.Id} {student.RollNumber} {student.FullName}"
            );
        }

        await db.SaveChangesAsync();

        // Step 7: Return import summary
        return Ok(new
        {
            success = true,
            totalReceived = requests.Count,
            inserted = insertedStudents.Count,
            skipped = skippedRollNumbers.Count,
            skippedRollNumbers
        });
    }


    // PUT: api/students/{id}
    // Admin: Update student
    [HttpPut("{id:int}"), AdminOnly]
    public async Task<IActionResult> Update(
        int id,
        SaveStudentRequest request)
    {
        var error = Validate(request);

        if (error != null)
            return Fail(400, error);

        var student = await db.Students.FindAsync(id);

        if (student is null)
            return Fail(404, "Student not found.");

        var roll = Clean(request.RollNumber);

        if (await db.Students.AnyAsync(
            s => s.RollNumber == roll && s.Id != id))
        {
            return Fail(
                409,
                "Another student already uses this roll number."
            );
        }

        student.FullName = Clean(request.FullName);
        student.RollNumber = roll;
        student.Department = Clean(request.Department);
        student.Semester = Clean(request.Semester);

        audit.Record(
            "Student.Update",
            $"#{student.Id} {student.RollNumber} {student.FullName}"
        );

        await db.SaveChangesAsync();

        return Ok(ToDto(student));
    }


    // DELETE: api/students/{id}
    // Admin: Deactivate student
    [HttpDelete("{id:int}"), AdminOnly]
    public Task<IActionResult> Deactivate(int id) =>
        SetActive(id, false);


    // POST: api/students/{id}/activate
    // Admin: Activate student
    [HttpPost("{id:int}/activate"), AdminOnly]
    public Task<IActionResult> Activate(int id) =>
        SetActive(id, true);


    // Activate / Deactivate helper
    private async Task<IActionResult> SetActive(int id, bool active)
    {
        var student = await db.Students.FindAsync(id);

        if (student is null)
            return Fail(404, "Student not found.");

        student.IsActive = active;

        audit.Record(
            active ? "Student.Activate" : "Student.Deactivate",
            $"#{student.Id} {student.RollNumber}"
        );

        await db.SaveChangesAsync();

        return NoContent();
    }


    // Validate student information
    private static string? Validate(SaveStudentRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.FullName) ||
            string.IsNullOrWhiteSpace(request.RollNumber))
        {
            return "Full name and roll number are required.";
        }

        if (Clean(request.RollNumber).Length > 50)
            return "Roll number must be 50 characters or fewer.";

        if (Clean(request.FullName).Length > 150)
            return "Full name must be 150 characters or fewer.";

        return null;
    }


    // Convert Student model to DTO
    private static StudentDto ToDto(Student s) =>
        new(
            s.Id,
            s.FullName,
            s.RollNumber,
            s.Department,
            s.Semester,
            s.IsActive
        );
}
