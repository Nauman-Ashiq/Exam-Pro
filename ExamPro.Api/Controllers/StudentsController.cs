using ExamPro.Api.Contracts;
using ExamPro.Api.Data;
using ExamPro.Api.Models;
using ExamPro.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace ExamPro.Api.Controllers;

[Route("api/students")]
public class StudentsController(ExamDbContext db, AuditService audit) : ApiControllerBase
{
    /// <summary>All students (administrators), optionally filtered.</summary>
    [HttpGet]
    public async Task<IEnumerable<StudentDto>> Get(
        [FromQuery] string? search = null,
        [FromQuery] string? department = null,
        [FromQuery] bool? active = null,
        [FromQuery] DateTime? createdFromUtc = null,
        [FromQuery] DateTime? createdToUtc = null)
    {
        var query = db.Students.AsNoTracking();
        if (active.HasValue) query = query.Where(s => s.IsActive == active.Value);
        if (!string.IsNullOrWhiteSpace(department)) query = query.Where(s => s.Department == department.Trim());
        if (createdFromUtc.HasValue) query = query.Where(s => s.CreatedAtUtc >= createdFromUtc.Value);
        if (createdToUtc.HasValue) query = query.Where(s => s.CreatedAtUtc < createdToUtc.Value);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(s => s.FullName.Contains(term) || s.RollNumber.Contains(term) || s.Email.Contains(term) || s.Department.Contains(term));
        }

        return await query.OrderBy(s => s.FullName)
            .Select(s => new StudentDto(s.Id, s.FullName, s.RollNumber, s.Department, s.Semester, s.IsActive, s.Email, s.CreatedAtUtc))
            .ToListAsync();
    }

    /// <summary>Student portal sign-in by roll number.</summary>
    [HttpPost("lookup"), EnableRateLimiting("public")]
    public async Task<IActionResult> Lookup(StudentLookupRequest request)
    {
        var roll = Clean(request.RollNumber);
        if (roll.Length == 0)
            return Fail(400, "Please enter your roll number.");

        var student = await db.Students
            .Where(s => s.RollNumber == roll && s.IsActive)
            .Select(s => new StudentDto(s.Id, s.FullName, s.RollNumber, s.Department, s.Semester, s.IsActive, "", null))
            .FirstOrDefaultAsync();

        return student is null
            ? Fail(404, "No active student was found with this roll number.")
            : Ok(student);
    }

    [HttpPost]
    public async Task<IActionResult> Create(SaveStudentRequest request)
    {
        var (student, errors) = Build(request);
        if (student is null) return Fail(400, string.Join(" ", errors));

        var conflict = await ConflictAsync(student, null);
        if (conflict != null) return Fail(409, conflict);

        student.CreatedAtUtc = DateTime.UtcNow;
        db.Students.Add(student);
        await db.SaveChangesAsync();

        audit.Record("Student.Create", $"#{student.Id} {student.RollNumber} {student.FullName}");
        await db.SaveChangesAsync();
        return Ok(ToDto(student));
    }

    /// <summary>
    /// Legacy JSON bulk insert (kept for compatibility). The admin console uses the Import Center
    /// (api/import), which previews rows and keeps an import history.
    /// </summary>
    [HttpPost("bulk")]
    public async Task<IActionResult> BulkCreate([FromBody] List<SaveStudentRequest>? requests)
    {
        if (requests == null || requests.Count == 0) return Fail(400, "Please provide a list of students.");
        if (requests.Count > 1000) return Fail(400, "Maximum 1000 students allowed per upload.");

        var built = new List<Student>();
        for (int i = 0; i < requests.Count; i++)
        {
            var (student, errors) = Build(requests[i]);
            if (student is null) return Fail(400, $"Student at position {i + 1}: {string.Join(" ", errors)}");
            built.Add(student);
        }

        var incoming = built.Select(s => s.RollNumber).Distinct().ToList();
        var existing = new HashSet<string>(
            await db.Students.Where(s => incoming.Contains(s.RollNumber)).Select(s => s.RollNumber).ToListAsync(),
            StringComparer.OrdinalIgnoreCase);

        var inserted = new List<Student>();
        var skipped = new List<string>();
        var now = DateTime.UtcNow;
        foreach (var student in built)
        {
            if (!existing.Add(student.RollNumber)) { skipped.Add(student.RollNumber); continue; }
            student.CreatedAtUtc = now;
            db.Students.Add(student);
            inserted.Add(student);
        }

        await db.SaveChangesAsync();
        audit.Record("Student.BulkCreate", $"{inserted.Count} student(s) created, {skipped.Count} skipped");
        await db.SaveChangesAsync();

        return Ok(new { success = true, totalReceived = requests.Count, inserted = inserted.Count, skipped = skipped.Count, skippedRollNumbers = skipped });
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, SaveStudentRequest request)
    {
        var (updated, errors) = Build(request);
        if (updated is null) return Fail(400, string.Join(" ", errors));

        var student = await db.Students.FindAsync(id);
        if (student is null) return Fail(404, "Student not found.");

        var conflict = await ConflictAsync(updated, id);
        if (conflict != null) return Fail(409, conflict);

        student.FullName = updated.FullName;
        student.RollNumber = updated.RollNumber;
        student.Department = updated.Department;
        student.Semester = updated.Semester;
        student.Email = updated.Email;

        audit.Record("Student.Update", $"#{student.Id} {student.RollNumber} {student.FullName}");
        await db.SaveChangesAsync();
        return Ok(ToDto(student));
    }

    /// <summary>Deactivates a student (kept for history; they can no longer sign in).</summary>
    [HttpDelete("{id:int}")]
    public Task<IActionResult> Deactivate(int id) => SetActive(id, false);

    [HttpPost("{id:int}/activate")]
    public Task<IActionResult> Activate(int id) => SetActive(id, true);

    /// <summary>
    /// Permanently deletes a student. Refused when the student has any exam attempt, so results
    /// are never orphaned; deactivate those students instead.
    /// </summary>
    [HttpDelete("{id:int}/permanent")]
    public async Task<IActionResult> DeletePermanently(int id)
    {
        var student = await db.Students.FindAsync(id);
        if (student is null) return Fail(404, "Student not found.");

        int attempts = await db.ExamSessions.CountAsync(s => s.StudentId == id);
        if (attempts > 0)
            return Fail(409, $"{student.FullName} has {attempts} exam attempt(s) on record, so the student cannot be deleted. Deactivate the student instead.");

        db.Students.Remove(student);
        audit.Record("Student.Delete", $"#{student.Id} {student.RollNumber} {student.FullName}");
        await db.SaveChangesAsync();
        return NoContent();
    }

    [HttpPost("bulk/deactivate")]
    public Task<IActionResult> BulkDeactivate(BulkIdsRequest request) => BulkSetActive(request, false);

    [HttpPost("bulk/activate")]
    public Task<IActionResult> BulkActivate(BulkIdsRequest request) => BulkSetActive(request, true);

    /// <summary>Deletes the selected students that have no exam attempts; the others are skipped and reported.</summary>
    [HttpPost("bulk/delete")]
    public async Task<IActionResult> BulkDelete(BulkIdsRequest request)
    {
        var ids = Ids(request);
        if (ids.Count == 0) return Fail(400, "Select at least one student.");

        await using var tx = await db.Database.BeginTransactionAsync();
        var withAttempts = await db.ExamSessions.Where(s => ids.Contains(s.StudentId)).Select(s => s.StudentId).Distinct().ToListAsync();
        var deletable = ids.Except(withAttempts).ToList();
        int deleted = await db.Students.Where(s => deletable.Contains(s.Id)).ExecuteDeleteAsync();

        var messages = new List<string>();
        if (withAttempts.Count > 0)
            messages.Add($"{withAttempts.Count} student(s) have exam attempts and were not deleted (deactivate them instead).");
        audit.Record("Student.BulkDelete", $"{deleted} deleted, {withAttempts.Count} kept (have attempts)");
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return Ok(new BulkResultDto(ids.Count, deleted, ids.Count - deleted, messages));
    }

    private async Task<IActionResult> BulkSetActive(BulkIdsRequest request, bool active)
    {
        var ids = Ids(request);
        if (ids.Count == 0) return Fail(400, "Select at least one student.");
        int updated = await db.Students.Where(s => ids.Contains(s.Id) && s.IsActive != active)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, active));
        audit.Record(active ? "Student.BulkActivate" : "Student.BulkDeactivate", $"{updated} of {ids.Count} student(s)");
        await db.SaveChangesAsync();
        return Ok(new BulkResultDto(ids.Count, updated, ids.Count - updated, Array.Empty<string>()));
    }

    private async Task<IActionResult> SetActive(int id, bool active)
    {
        var student = await db.Students.FindAsync(id);
        if (student is null) return Fail(404, "Student not found.");

        student.IsActive = active;
        audit.Record(active ? "Student.Activate" : "Student.Deactivate", $"#{student.Id} {student.RollNumber}");
        await db.SaveChangesAsync();
        return NoContent();
    }

    internal static List<int> Ids(BulkIdsRequest? request) =>
        (request?.Ids ?? new List<int>()).Distinct().Take(20_000).ToList();

    private static (Student? Student, List<string> Errors) Build(SaveStudentRequest r) =>
        RecordRules.BuildStudent(new RecordRules.StudentInput(r.FullName, r.RollNumber, r.Department, r.Semester, r.Email));

    private async Task<string?> ConflictAsync(Student student, int? ignoreId)
    {
        if (await db.Students.AnyAsync(s => s.RollNumber == student.RollNumber && s.Id != ignoreId))
            return ignoreId is null ? "This roll number already exists." : "Another student already uses this roll number.";
        if (student.Email.Length > 0 && await db.Students.AnyAsync(s => s.Email == student.Email && s.Id != ignoreId))
            return "Another student already uses this email address.";
        return null;
    }

    private static StudentDto ToDto(Student s) =>
        new(s.Id, s.FullName, s.RollNumber, s.Department, s.Semester, s.IsActive, s.Email, s.CreatedAtUtc);
}
