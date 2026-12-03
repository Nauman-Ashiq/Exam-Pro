using ExamPro.Api.Data;
using ExamPro.Api.Models;

namespace ExamPro.Api.Services;

/// <summary>
/// Writes audit entries. Entries are added to the current DbContext and saved with the caller's SaveChanges.
/// The actor is taken from the optional, informational "X-Actor" header the admin console sends
/// (it is not authentication and is never checked).
/// </summary>
public sealed class AuditService(ExamDbContext db, IHttpContextAccessor http)
{
    public const string ActorHeader = "X-Actor";

    public void Record(string action, string details, string? actor = null)
    {
        var context = http.HttpContext;
        db.AuditLogs.Add(new AuditLog
        {
            AtUtc = DateTime.UtcNow,
            Actor = Truncate(actor ?? HeaderActor(context) ?? "anonymous", 100),
            Action = Truncate(action, 100),
            Details = details,
            IpAddress = Truncate(context?.Connection.RemoteIpAddress?.ToString() ?? "", 64)
        });
    }

    /// <summary>The admin console user named in the X-Actor header, if any.</summary>
    public string? CurrentActor() => HeaderActor(http.HttpContext);

    private static string? HeaderActor(HttpContext? context)
    {
        var value = context?.Request.Headers[ActorHeader].ToString().Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}
