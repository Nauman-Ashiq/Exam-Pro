/*
    ExamPro: one-way import of the legacy ExamProDB data into the live database (ExamProCurrentDb).

    - Reads from [ExamProDB]; never modifies it.
    - Only INSERTs into [ExamProCurrentDb]; never updates or deletes existing rows.
    - Idempotent: rows that already exist (same Id, same roll number, same question text) are skipped,
      so running it twice changes nothing the second time.
    - Original ids are kept (IDENTITY_INSERT) when they are free, so imported records can be traced
      back to ExamProDB.
    - Admin accounts are NOT imported: ExamProDB stores hashes in an unknown legacy format with a
      separate salt, which the PBKDF2 PasswordHasher cannot verify. Use "reset-admin" instead.

    Run (after the API has applied its migrations at least once):
        sqlcmd -S "(localdb)\MSSQLLocalDB" -E -b -i ExamPro.Api\Data\Sql\ImportFromExamProDB.sql

    Mapping
        Students.StudentId/RollNumber/FullName/Department/Semester(int)/IsActive
            -> Students.Id/RollNumber/FullName/Department/Semester(text)/IsActive
        Questions + Subjects.SubjectName
            -> Questions (Subject = subject name, Topic = subject code,
                          Difficulty Easy/Medium/Hard -> Basic/Intermediate/Advanced)
        Examinations + Subjects.SubjectName
            -> Exams (unpublished; publish it in the admin console to issue an access code)
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;
-- LOOP JOIN hints: nested loops need no memory grant, so the import also runs on a
-- LocalDB instance that is short of memory (hash joins on nvarchar(max) can wait indefinitely).
-- MAX_GRANT_PERCENT keeps any remaining sort small enough to be granted at once (it spills to tempdb).

IF DB_ID(N'ExamProDB') IS NULL
BEGIN
    RAISERROR(N'Source database ExamProDB was not found.', 16, 1);
    RETURN;
END;

USE [ExamProCurrentDb];

IF OBJECT_ID(N'dbo.Students') IS NULL OR OBJECT_ID(N'dbo.Questions') IS NULL OR OBJECT_ID(N'dbo.Exams') IS NULL
BEGIN
    RAISERROR(N'Target schema is missing. Start ExamPro.Api once so it applies its migrations, then run this script again.', 16, 1);
    RETURN;
END;

BEGIN TRANSACTION;

DECLARE @students int, @questions int, @exams int;

---------------------------------------------------------------- Students
SET IDENTITY_INSERT [dbo].[Students] ON;

INSERT INTO [dbo].[Students] ([Id], [FullName], [RollNumber], [Department], [Semester], [IsActive])
SELECT s.StudentId,
       LTRIM(RTRIM(s.FullName)),
       LTRIM(RTRIM(s.RollNumber)),
       LTRIM(RTRIM(s.Department)),
       CAST(s.Semester AS nvarchar(20)),
       s.IsActive
FROM [ExamProDB].[dbo].[Students] s
WHERE NOT EXISTS (SELECT 1 FROM [dbo].[Students] t WHERE t.Id = s.StudentId)
  AND NOT EXISTS (SELECT 1 FROM [dbo].[Students] t WHERE t.RollNumber = LTRIM(RTRIM(s.RollNumber)))
OPTION (LOOP JOIN, MAXDOP 1, MAX_GRANT_PERCENT = 1);
SET @students = @@ROWCOUNT;

SET IDENTITY_INSERT [dbo].[Students] OFF;

---------------------------------------------------------------- Questions
SET IDENTITY_INSERT [dbo].[Questions] ON;

INSERT INTO [dbo].[Questions]
    ([Id], [Text], [OptionA], [OptionB], [OptionC], [OptionD], [CorrectOption], [Subject], [Topic], [Difficulty], [IsActive])
SELECT q.QuestionId,
       q.QuestionText,
       q.OptionA, q.OptionB, q.OptionC, q.OptionD,
       UPPER(q.CorrectOption),
       ISNULL(sub.SubjectName, N''),
       ISNULL(sub.SubjectCode, N''),
       CASE LOWER(LTRIM(RTRIM(q.DifficultyLevel)))
            WHEN N'easy'   THEN N'Basic'
            WHEN N'medium' THEN N'Intermediate'
            WHEN N'hard'   THEN N'Advanced'
            ELSE N'Basic' END,
       q.IsActive
FROM [ExamProDB].[dbo].[Questions] q
LEFT JOIN [ExamProDB].[dbo].[Subjects] sub ON sub.SubjectId = q.SubjectId
WHERE UPPER(q.CorrectOption) IN (N'A', N'B', N'C', N'D')
  AND NOT EXISTS (SELECT 1 FROM [dbo].[Questions] t WHERE t.Id = q.QuestionId)
  AND NOT EXISTS (SELECT 1 FROM [dbo].[Questions] t WHERE t.[Text] = q.QuestionText)
OPTION (LOOP JOIN, MAXDOP 1, MAX_GRANT_PERCENT = 1);
SET @questions = @@ROWCOUNT;

SET IDENTITY_INSERT [dbo].[Questions] OFF;

---------------------------------------------------------------- Exams
SET IDENTITY_INSERT [dbo].[Exams] ON;

INSERT INTO [dbo].[Exams]
    ([Id], [Title], [Subject], [QuestionCount], [DurationMinutes], [MarksPerQuestion], [PassingPercentage],
     [IsPublished], [AccessCode], [CreatedAtUtc])
SELECT e.ExamId,
       e.Title,
       LEFT(ISNULL(sub.SubjectName, N''), 100),
       e.TotalQuestions,
       e.DurationMinutes,
       e.MarksPerQuestion,
       e.PassingPercentage,
       0,       -- publish from the admin console; that issues the access code
       N'',
       e.CreatedAt
FROM [ExamProDB].[dbo].[Examinations] e
LEFT JOIN [ExamProDB].[dbo].[Subjects] sub ON sub.SubjectId = e.SubjectId
WHERE NOT EXISTS (SELECT 1 FROM [dbo].[Exams] t WHERE t.Id = e.ExamId)
  AND NOT EXISTS (SELECT 1 FROM [dbo].[Exams] t WHERE t.Title = e.Title)
OPTION (LOOP JOIN, MAXDOP 1, MAX_GRANT_PERCENT = 1);
SET @exams = @@ROWCOUNT;

SET IDENTITY_INSERT [dbo].[Exams] OFF;

---------------------------------------------------------------- Audit
INSERT INTO [dbo].[AuditLogs] ([AtUtc], [Actor], [Action], [Details], [IpAddress])
VALUES (SYSUTCDATETIME(), N'server-console', N'Data.ImportFromExamProDB',
        CONCAT(N'Imported ', @students, N' student(s), ', @questions, N' question(s), ', @exams, N' exam(s) from ExamProDB'),
        N'local');

COMMIT TRANSACTION;

PRINT CONCAT(N'Imported ', @students, N' student(s), ', @questions, N' question(s), ', @exams, N' exam(s).');
