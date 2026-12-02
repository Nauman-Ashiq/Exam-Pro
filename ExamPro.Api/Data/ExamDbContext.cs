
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
    public DbSet<AdminToken> AdminTokens => Set<AdminToken>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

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

        modelBuilder.Entity<Exam>(e =>
        {
            e.Property(x => x.MarksPerQuestion).HasPrecision(18, 2);
            e.Property(x => x.PassingPercentage).HasPrecision(5, 2).HasDefaultValue(50m);
            e.Property(x => x.Subject).HasMaxLength(100).HasDefaultValue("");
            e.Property(x => x.AccessCode).HasMaxLength(12).HasDefaultValue("");
            e.HasIndex(x => x.AccessCode);
        });

        modelBuilder.Entity<ExamSession>(e =>
        {
            e.Property(x => x.Score).HasPrecision(18, 2);
            e.Property(x => x.AccessToken).HasMaxLength(64).HasDefaultValue("");
            e.HasIndex(x => x.AccessToken);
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

        modelBuilder.Entity<AdminToken>(e =>
        {
            // Token holds the SHA-256 hex hash of the bearer token, never the token itself.
            e.Property(x => x.Token).HasMaxLength(64);
            e.HasIndex(x => x.Token).IsUnique();
            e.HasIndex(x => x.AdminId);
            e.HasIndex(x => x.ExpiresAtUtc);
            e.HasOne<Admin>()
                .WithMany()
                .HasForeignKey(x => x.AdminId)
                .OnDelete(DeleteBehavior.Cascade);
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
