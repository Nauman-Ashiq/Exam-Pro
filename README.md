# ExamCore – Computer-Based Examination System

The app is called **ExamCore** on screen. The solution, projects, executable (`ExamPro.WinForms.exe`), connection-string
key and database (`ExamProCurrentDb`) keep their original `ExamPro` names so existing installs and data keep working.

Exam system for the university computer lab: a central API server and one Windows desktop client
that holds both the **student exam portal** and the **administration console**.

## Architecture
- `ExamPro.Api`: ASP.NET Core 8 Web API. It owns the SQL Server database and the correct answers, picks the questions for each attempt and grades it.
- `ExamPro.WinForms`: .NET 8 Windows Forms client.
  - Student portal (default): sign in with a roll number, choose a published exam, enter the access code, sit the exam full screen.
  - Admin console (`--admin`, or "Sign in to the admin console" on the portal): dashboard, students, question bank, exams, results, audit log, administrators,
    and the **Data Management** module — Import Center (Excel/CSV/JSON with preview and validation), Export Center (Excel/CSV/JSON/PDF),
    Import History and Catalog. See [DATA_MANAGEMENT.md](DATA_MANAGEMENT.md); templates are in [templates/](templates).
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
- Answers autosave after every click (saved one at a time, latest choice wins). An attempt is identified by its
  session id plus the student's roll number (no token or special header).
- One attempt per student per exam. If a PC crashes, the student signs in again and **resumes** the same attempt with
  saved answers and the remaining time.
- Time is enforced by the server. Attempts whose time ran out are auto-submitted by the server.
- The exam window cannot be closed or minimized until the exam is submitted: Alt+F4, Escape, the taskbar's
  "Close window", Win+Down and Win+M are all blocked. The only ways out are **Submit exam** or the timer running out.
  (Windows itself still allows Ctrl+Alt+Del, Task Manager and shutdown; see Security notes. The attempt then resumes on sign-in.)
- After submitting, students see only a confirmation ("Your exam has been submitted", how many questions were answered).
  No marks, percentage or pass/fail are shown; results are available to administrators on the Results page.
  The server never sends marks to the student's PC either: `api/sessions/submit` returns only a receipt (status,
  answered count, total, submission time). Grading still happens and is stored; only the admin-only Results
  endpoints return scores.
- **Allow retake** (Results page) voids an attempt so the student may sit the exam again. Nothing is deleted.
- Keyboard: A–D or 1–4 choose an answer, Left/Right move between questions, R marks/unmarks the question for review.
- **Mark for review** is a reminder for the student only (amber dot in the question navigator). It is kept in memory
  on this PC and is not sent to the server; it does not affect grading.

## Branding
- **App logo:** the UORMSSN (Students Skills Networks Society) community logo, which built ExamCore: executable,
  window and taskbar icon, and the logo on the student portal, exam header, admin sign-in and admin sidebar.
- **Institution mark:** the University of Rasul, Mandi Bahauddin crest: student portal (bottom of the left panel),
  exam header (next to the app logo) and in the admin console.
- Artwork lives in `ExamPro.WinForms/Assets` and is embedded in the executable (`Ui/Brand.cs`). The crest is
  used without its motto ring, which is unreadable at these sizes and near-white (invisible on light backgrounds).

## Animations
- Question changes slide in the direction of travel (Next: out left / in from right; Previous: reversed; navigator
  jumps: shorter, subtler slide). The new question is loaded **before** the animation starts; only cached snapshots
  are animated, on an overlay, so navigation and answer saving are never delayed. Clicks during an animation finish
  it and go straight to the real control. Clicks or key repeats faster than ~120 ms skip the animation entirely.
- Option selection, buttons, status tags, notifications and windows fade/animate with one shared ~60 FPS UI-thread
  clock (`Ui/Animation.cs`); it only runs while something is animating.
- Animations follow the Windows setting *Settings → Accessibility → Visual effects → Animation effects*; when it is
  off, everything switches instantly.

## Security notes
- **No token authentication.** The API issues and checks no bearer or session tokens; every endpoint (including the
  admin endpoints and Swagger) works directly. The admin console still asks for a username and password, which
  `POST /api/admin/login` checks, but anyone who can reach the API can call the admin endpoints. Keep the API on an
  isolated lab network.
- Admin passwords are stored as PBKDF2-SHA256 hashes.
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

```
ExamPro.WinForms.exe --ui-test [screenshotFolder]
```
Also checks that the exam window refuses every close/minimize route and that the submit confirmation shows no marks.
Drives the real exam window against a built-in local fake server (random 80–350 ms save delay): rapid Next/Previous,
navigator jumps, answering and changing answers while saves are in flight, review markers, a 20-question soak, and the
portal step transition. Checks that no answer is lost, the server ends with the latest choice, navigation makes no API
calls, and the UI thread never stalls for 100 ms or more. Saving screenshots slows the UI thread, so run the timing checks without a folder.
