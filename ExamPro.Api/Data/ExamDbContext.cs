
using ExamPro.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace ExamPro.Api.Data;

public class ExamDbContext(DbContextOptions<ExamDbContext> options)
    : DbContext(options)
{
    public DbSet<Student> Students => Set<Student>();
    public DbSet<Question> Questions => Set<Question>();
    public DbSet<Exam> Exams => Set<Exam>();
    public DbSet<ExamSession> ExamSessions => Set<ExamSession>();
    public DbSet<ExamSessionQuestion> ExamSessionQuestions => Set<ExamSessionQuestion>();
    public DbSet<StudentAnswer> StudentAnswers => Set<StudentAnswer>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Student>()
            .HasIndex(x => x.RollNumber)
            .IsUnique();

        modelBuilder.Entity<ExamSessionQuestion>()
            .HasIndex(x => new { x.ExamSessionId, x.QuestionId })
            .IsUnique();

        modelBuilder.Entity<StudentAnswer>()
            .HasIndex(x => new { x.ExamSessionId, x.QuestionId })
            .IsUnique();

        modelBuilder.Entity<Question>()
            .Property(x => x.CorrectOption)
            .HasMaxLength(1);

        modelBuilder.Entity<Question>()
            .Property(x => x.Difficulty)
            .HasMaxLength(20)
            .HasDefaultValue("Basic");
    }
}
