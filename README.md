# ExamPro – Computer-Based Examination System

A starter adaptation for the university computer lab.

## Architecture
- `ExamPro.Api`: ASP.NET Core Web API. It owns the database and correct answers.
- `ExamPro.WinForms`: Windows Forms administrator application.
- SQL Server database: `ExamProDb`.

## Requirements
- Visual Studio 2022
- .NET 8 SDK
- SQL Server / SQL Server Express / LocalDB

## Setup
1. Open `ExamPro.sln` in Visual Studio.
2. In `ExamPro.Api/appsettings.json`, update the SQL Server connection string.
3. Set `ExamPro.Api` as startup project and run it.
4. Note the API URL shown in the terminal (for example `https://localhost:7001/`).
5. Open `ExamPro.WinForms/ApiClient.cs` and set `BaseUrl` to that exact URL, including the trailing slash.
6. Set `ExamPro.WinForms` as startup project and run it.

The API creates the database schema automatically on first startup using `EnsureCreated`. For a real deployment, use EF Core migrations instead.

## Included in this version
- Admin dashboard
- Add/list/deactivate students
- Add/list/deactivate MCQs
- Create and publish exams
- Configurable question count (default requirement: 20)
- Random question selection for each exam session
- Server-side answer evaluation
- Answer autosave endpoint
- API health endpoint

## Important limitations
This is a functional starter, not a production-ready examination platform. Authentication, role-based authorization, secure HTTPS deployment, audit logs, reporting/export, import of bulk MCQs, and the complete student-facing WinForms exam screen still need to be implemented and tested.

A normal fullscreen WinForms window cannot reliably block Alt+Tab, Ctrl+Alt+Del, Task Manager, or other Windows escape routes. For a managed lab, configure Windows Assigned Access or Shell Launcher through the lab administrator. Do not attempt to disable Windows security shortcuts in application code.
