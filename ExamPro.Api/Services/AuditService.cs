using ExamPro.Api.Data;
using ExamPro.Api.Models;
using ExamPro.Api.Security;

namespace ExamPro.Api.Services;

/// <summary>Writes audit entries. Entries are added to the current DbContext and saved with the caller's SaveChanges.</summary>
public sealed class AuditService(ExamDbContext db, IHttpContextAccessor http)
{
    public void Record(string action, string details, string? actor = null)
    {
        var context = http.HttpContext;
        db.AuditLogs.Add(new AuditLog
        {
            AtUtc = DateTime.UtcNow,
            Actor = Truncate(actor ?? context?.GetAdmin()?.Username ?? "anonymous", 100),
            Action = Truncate(action, 100),
            Details = details,
            IpAddress = Truncate(context?.Connection.RemoteIpAddress?.ToString() ?? "", 64)
        });
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}
