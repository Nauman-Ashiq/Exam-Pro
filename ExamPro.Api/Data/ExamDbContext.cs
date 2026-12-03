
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
    public DbSet<Admin> Admins => Set<Admin>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<ImportBatch> ImportBatches => Set<ImportBatch>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Student>(e =>
        {
            e.HasIndex(x => x.RollNumber).IsUnique();
            e.Property(x => x.Email).HasMaxLength(200).HasDefaultValue("");
            // Not unique in SQL: existing rows all have "" (uniqueness of non-empty emails is checked in code).
            e.HasIndex(x => x.Email);
        });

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

        modelBuilder.Entity<Question>()
            .Property(x => x.Explanation)
            .HasDefaultValue("");

        modelBuilder.Entity<Exam>(e =>
        {
            e.Property(x => x.MarksPerQuestion).HasPrecision(18, 2);
            e.Property(x => x.PassingPercentage).HasPrecision(5, 2).HasDefaultValue(50m);
            e.Property(x => x.Subject).HasMaxLength(100).HasDefaultValue("");
            e.Property(x => x.AccessCode).HasMaxLength(12).HasDefaultValue("");
            e.HasIndex(x => x.AccessCode);
            e.Property(x => x.Difficulty).HasMaxLength(20).HasDefaultValue("");
        });

        modelBuilder.Entity<ExamSession>(e =>
        {
            e.Property(x => x.Score).HasPrecision(18, 2);
            // Not unique: older databases may already hold repeat attempts.
            // One attempt per student per exam is enforced when starting.
            e.HasIndex(x => new { x.ExamId, x.StudentId });
        });

        modelBuilder.Entity<Admin>(e =>
        {
            e.Property(x => x.Username).HasMaxLength(64);
            e.HasIndex(x => x.Username).IsUnique();
            e.Property(x => x.PasswordSalt).HasMaxLength(256);
            e.Property(x => x.FullName).HasMaxLength(200).HasDefaultValue("");
            e.Property(x => x.Email).HasMaxLength(200).HasDefaultValue("");
            e.Property(x => x.Role).HasMaxLength(50).HasDefaultValue("Administrator");
        });

        modelBuilder.Entity<ImportBatch>(e =>
        {
            e.Property(x => x.Actor).HasMaxLength(100);
            e.Property(x => x.EntityType).HasMaxLength(30);
            e.Property(x => x.FileName).HasMaxLength(260);
            e.Property(x => x.FileType).HasMaxLength(10);
            e.Property(x => x.FileHash).HasMaxLength(64);
            e.Property(x => x.Status).HasMaxLength(30);
            e.Property(x => x.Message).HasMaxLength(500);
            e.HasIndex(x => x.AtUtc);
            e.HasIndex(x => new { x.EntityType, x.FileHash });
        });

        modelBuilder.Entity<AuditLog>(e =>
        {
            e.Property(x => x.Actor).HasMaxLength(100);
            e.Property(x => x.Action).HasMaxLength(100);
            e.Property(x => x.IpAddress).HasMaxLength(64);
            e.HasIndex(x => x.AtUtc);
        });
    }
}
