# ExamPro: database, admin authentication and bug-fix notes (2026-12-02)

## What was actually wrong

| # | Problem | Root cause | Fix |
|---|---------|-----------|-----|
| 1 | "Admin columns don't match" (`AdminId`, `PasswordSalt`, `CreatedAt`...) | Two different databases exist on LocalDB. **`ExamProDB`** is a legacy database from an older design (tables `Examinations`, `ExaminationAttempts`, `Subjects`, `Results`...). Every table differs from the C# model, not only `Admins`. The API is configured for **`ExamProCurrentDb`**, whose schema already matches the model. | Kept `ExamProCurrentDb` as the live database. Legacy data copied in by `Data/Sql/ImportFromExamProDB.sql`. `ExamProDB` is untouched. |
| 2 | Missing `AdminTokens` table | Exists in `ExamProCurrentDb` (created by migration `AdminAuthResultsAudit`); missing only in `ExamProDB`. It had no foreign key and no index on `AdminId`. | New migration `AdminProfileAndTokenIntegrity`: FK `AdminTokens.AdminId -> Admins.Id` (cascade), indexes on `AdminId` and `ExpiresAtUtc`, and removal of orphan tokens. |
| 3 | "Migration files missing" | They are present (`20261130174801_InitialCreate`, `20261130174840_AdminAuthResultsAudit`) and both are recorded in `__EFMigrationsHistory`. The model and snapshot had drifted: `Admin` gained `PasswordSalt/FullName/Email/Role` (edited in Visual Studio) with no migration. | New migration adds the 4 columns. Written as guarded `IF COL_LENGTH(...) IS NULL` SQL so it is safe on any database. `has-pending-model-changes` now reports no drift. |
| 4 | Next exam session would corrupt or fail | `ExamSessions` was emptied and its identity reset to 1, but 480 `ExamSessionQuestions` rows still reference session ids 1-1021 (there is no FK). New sessions would have inherited ghost questions or hit the unique index `(ExamSessionId, QuestionId)`. | The migration reseeds the `ExamSessions` identity past every referenced id (to 1022). No rows deleted. |
| 5 | Password change did not invalidate other sessions | `ChangePassword` only replaced the hash. | All other tokens of that admin are revoked; the current session stays signed in. |
| 6 | No safe password reset | Only `POST /api/admin/setup` (first admin only) existed. | Offline console command `reset-admin` (below). No HTTP endpoint. |
| 7 | Import script stalled on this PC | LocalDB is short of memory (about 370 MB free RAM), and hash joins on `nvarchar(max)` waited forever for a memory grant. | Import uses `LOOP JOIN` / `MAX_GRANT_PERCENT` hints. |

Not changed: `PasswordHasher` (PBKDF2-SHA256, 210,000 iterations, 16-byte salt, 32-byte hash, `v1$iter$salt$hash`). It is sound. The legacy `PasswordSalt` column is **not** used: the salt is inside `PasswordHash`, and the column is set to NULL whenever a hash is written. Tokens are stored only as SHA-256 hashes.

## Files changed
- `ExamPro.Api/Models/Entities.cs`: `Admin.PasswordSalt` made nullable and documented.
- `ExamPro.Api/Data/ExamDbContext.cs`: Admin profile column lengths and defaults; AdminToken FK and indexes.
- `ExamPro.Api/Data/Migrations/20261201183420_AdminProfileAndTokenIntegrity*.cs` + snapshot (new).
- `ExamPro.Api/Controllers/AdminController.cs`: password change revokes other sessions; set-based token cleanup; `FullName` filled in.
- `ExamPro.Api/Services/AdminAccountTool.cs` (new) + `Program.cs`: `reset-admin` command.
- `ExamPro.Api/Data/Sql/ImportFromExamProDB.sql` (new): legacy data import.
- `ExamPro.Api/Data/Sql/Migration_AdminProfileAndTokenIntegrity.sql` (new): the same migration as idempotent SQL, for DBAs.

## Administrator password reset

Run on the API server, in the solution folder. The password is never put in a file or on the command line.

Interactive (hidden prompt, typed twice):
```powershell
dotnet run --project ExamPro.Api -- reset-admin --username "Muhammad Nauman"
```
Non-interactive (environment variable for this shell only, then cleared):
```powershell
$env:EXAMPRO_ADMIN_PASSWORD = Read-Host "New admin password" -AsSecureString | % { [Runtime.InteropServices.Marshal]::PtrToStringUni([Runtime.InteropServices.Marshal]::SecureStringToBSTR($_)) }
dotnet run --project ExamPro.Api -- reset-admin --username "Muhammad Nauman"
Remove-Item Env:EXAMPRO_ADMIN_PASSWORD
```
Rules: it resets an existing admin (re-activates it and revokes all its sessions). It creates an account only when there are **no** admins at all. It refuses unknown usernames otherwise, so it cannot add extra administrators. `--rename-from "<old>"` renames an existing admin instead. Every use is written to the audit log as `Admin.PasswordReset`.

## Build and run
```powershell
cd D:\FINAL_PROJECT\ExamPro_Smooth_Updated\ExamPro_Updated
dotnet build ExamPro.sln
dotnet run --project ExamPro.Api          # http://localhost:5000, Swagger at /swagger (Development)
dotnet run --project ExamPro.WinForms     # student portal
dotnet run --project ExamPro.WinForms -- --admin   # admin console
```
The API applies pending migrations on startup. Swagger needs no sign-in: every endpoint can be called directly.

> **Token authentication removed (2026-12-02).** Migration `RemoveTokenAuthentication` drops the `AdminTokens` table and
> the `ExamSessions.AccessToken` column (token hashes only; no exam data). Answer/submit requests identify the attempt by
> `sessionId` + `rollNumber`. Backup taken first: `db-backups/ExamProCurrentDb-before-token-removal-20261202.bak`.

Re-running the legacy import is safe (it skips existing rows):
```powershell
sqlcmd -S "(localdb)\MSSQLLocalDB" -E -b -i ExamPro.Api\Data\Sql\ImportFromExamProDB.sql
```

## Backups
`db-backups/ExamProDB-20261201.bak` and `db-backups/ExamProCurrentDb-20261201.bak` (taken before any change; git-ignored).
Git checkpoint: first commit in this folder.
