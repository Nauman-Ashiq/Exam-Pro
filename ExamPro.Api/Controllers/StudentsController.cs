using ExamPro.Api.Contracts;
using ExamPro.Api.Data;
using ExamPro.Api.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ExamPro.Api.Controllers;

[ApiController]
[Route("api/students")]
public class StudentsController(ExamDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<IEnumerable<StudentDto>> Get() =>
        await db.Students.OrderBy(s => s.FullName)
            .Select(s => new StudentDto(s.Id, s.FullName, s.RollNumber, s.Department, s.Semester, s.IsActive))
            .ToListAsync();

    [HttpPost]
    public async Task<IActionResult> Create(SaveStudentRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.FullName) || string.IsNullOrWhiteSpace(request.RollNumber))
            return BadRequest("Full name and roll number are required.");

        if (await db.Students.AnyAsync(s => s.RollNumber == request.RollNumber.Trim()))
            return Conflict("This roll number already exists.");

        var student = new Student
        {
            FullName = request.FullName.Trim(),
            RollNumber = request.RollNumber.Trim(),
            // Optional fields: a missing value in the JSON arrives as null.
            Department = request.Department?.Trim() ?? "",
            Semester = request.Semester?.Trim() ?? ""
        };
        db.Students.Add(student);
        await db.SaveChangesAsync();
        return Ok(new StudentDto(student.Id, student.FullName, student.RollNumber,
            student.Department, student.Semester, student.IsActive));
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Deactivate(int id)
    {
        var student = await db.Students.FindAsync(id);
        if (student is null) return NotFound();
        student.IsActive = false;
        await db.SaveChangesAsync();
        return NoContent();
    }
}
