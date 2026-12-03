using ExamPro.Api.Contracts;
using ExamPro.Api.Data;
using ExamPro.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ExamPro.Api.Controllers;

/// <summary>
/// Import Center: validate (preview) and commit file imports, and the import history.
/// The admin console reads Excel/CSV/JSON files and posts the rows here.
/// </summary>
[Route("api/import")]
[RequestSizeLimit(64 * 1024 * 1024)]
public class ImportController(ExamDbContext db, ImportService imports) : ApiControllerBase
{
    /// <summary>Validates every row without saving anything.</summary>
    [HttpPost("preview")]
    public async Task<IActionResult> Preview(ImportRequest request, CancellationToken ct)
    {
        try { return Ok(await imports.PreviewAsync(request, ct)); }
        catch (ImportException ex) { return Fail(ex.StatusCode, ex.Message); }
    }

    /// <summary>Re-validates and inserts all valid rows in one transaction; invalid and duplicate rows are skipped.</summary>
    [HttpPost("commit")]
    public async Task<IActionResult> Commit(ImportRequest request, CancellationToken ct)
    {
        try { return Ok(await imports.CommitAsync(request, ct)); }
        catch (ImportException ex) { return Fail(ex.StatusCode, ex.Message); }
    }

    [HttpGet("history")]
    public async Task<IEnumerable<ImportBatchDto>> History(
        [FromQuery] string? entity = null, [FromQuery] DateTime? fromUtc = null, [FromQuery] DateTime? toUtc = null,
        [FromQuery] int take = 500)
    {
        var query = db.ImportBatches.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(entity)) query = query.Where(b => b.EntityType == entity.Trim());
        if (fromUtc.HasValue) query = query.Where(b => b.AtUtc >= fromUtc.Value);
        if (toUtc.HasValue) query = query.Where(b => b.AtUtc < toUtc.Value);

        var rows = await query.OrderByDescending(b => b.Id).Take(Math.Clamp(take, 1, 5000)).ToListAsync();
        return rows.Select(ImportService.ToDto);
    }

    [HttpGet("history/{id:int}")]
    public async Task<IActionResult> HistoryDetail(int id)
    {
        var batch = await db.ImportBatches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id);
        if (batch is null) return Fail(404, "Import not found.");
        return Ok(new ImportBatchDetailDto(ImportService.ToDto(batch), ImportService.ReadErrors(batch.ErrorReport)));
    }
}
