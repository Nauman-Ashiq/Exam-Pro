# ExamPro – Computer-Based Examination System

Exam system for the university computer lab: a central API server and one Windows desktop client
that holds both the **student exam portal** and the **administration console**.

## Architecture
- `ExamPro.Api`: ASP.NET Core 8 Web API. It owns the SQL Server database and the correct answers, picks the questions for each attempt and grades it.
- `ExamPro.WinForms`: .NET 8 Windows Forms client.
  - Student portal (default): sign in with a roll number, choose a published exam, enter the access code, sit the exam full screen.
  - Admin console (`--admin`, or "Sign in to the admin console" on the portal): dashboard, students, question bank (with CSV import), exams, results (CSV export), audit log, administrators.
- SQL Server database (LocalDB by default): `ExamProCurrentDb`.

## Requirements
- Visual Studio 2022 (17.8+) or the .NET 8 SDK
- SQL Server, SQL Server Express or LocalDB

## Setup
1. Open `ExamPro.sln`.
2. In `ExamPro.Api/appsettings.json`, set the `ExamPro` connection string.
3. Run `ExamPro.Api`. It listens on `http://localhost:5000` (see `Properties/launchSettings.json`); Swagger is at `/swagger` in Development.
   On startup it applies EF Core migrations. A database created by an older version (with `EnsureCreated`) is detected
   and upgraded in place: the existing tables are kept and only new columns/tables are added.
4. Lab PCs: set the server address in `ExamPro.WinForms/appsettings.json` (`ApiBaseUrl`, with trailing slash),
   or per computer with the `EXAMPRO_API_URL` environment variable.
5. Run `ExamPro.WinForms`.

## First use
1. Open the admin console. On a new database it asks you to create the first administrator account.
2. Add students (or keep existing ones) and questions (one by one, or **Import CSV** – use **CSV template** for the column layout).
3. Create an exam, optionally limited to one subject, then **Publish** it. Publishing issues a 6-character **access code**;
   announce it in the lab. Students cannot start the exam without it.

## Exam rules implemented
- Questions are drawn at random on the server for each attempt; correct answers never reach the client.
- Answers autosave after every click (saved one at a time, latest choice wins). Each attempt has a secret session token;
  only the computer holding it can save or submit.
- One attempt per student per exam. If a PC crashes, the student signs in again and **resumes** the same attempt with
  saved answers and the remaining time. Resuming on another PC locks out the old one.
- Time is enforced by the server. Attempts whose time ran out are auto-submitted by the server.
- **Allow retake** (Results page) voids an attempt so the student may sit the exam again. Nothing is deleted.
- Keyboard: A–D or 1–4 choose an answer, Left/Right move between questions.

## Security notes
- Admin passwords are stored as PBKDF2-SHA256 hashes; sign-in tokens (8 h) and session tokens are stored hashed.
- Sign-in and student lookup are rate limited per IP. Admin actions and exam events are written to the audit log.
- The API serves plain HTTP on the lab network. For anything beyond an isolated lab network, put it behind HTTPS.
- A normal fullscreen WinForms window cannot reliably block Alt+Tab, Ctrl+Alt+Del, Task Manager, or other Windows escape routes.
  For a managed lab, configure Windows Assigned Access or Shell Launcher. Do not attempt to disable Windows security shortcuts in application code.

## Self-tests
```
ExamPro.WinForms.exe --test
```
Runs offline client checks (progress tracker, error messages, CSV import/export, every screen renders). Nothing is written to the server.
`--test --live ROLL EXAMID [CODE]` additionally starts (or resumes) a real attempt for that student on the server.
