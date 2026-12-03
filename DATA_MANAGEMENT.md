# ExamCore — Data Management module

Administrators manage every record from the WinForms admin console. Nothing needs Swagger, Postman or
SQL Server Management Studio. The API still does all database work, so every lab PC that points at the
same server sees the same data immediately.

Sidebar (admin console):

| Section | Page | What it does |
|---|---|---|
| MENU | Students | Add, edit, search/filter (department, status), **multi-select** bulk activate / deactivate / delete, import, export (all or selected). 200 rows per page. |
| | Question bank | Add, edit (incl. **explanation**), filter by subject and difficulty, bulk actions, import, export. 200 rows per page. |
| | Exams | Create/edit exams with **question difficulty** and an **availability window** (opens / closes), publish, access codes. |
| | Results | Existing results page (CSV export, allow retake) plus a link to the Export Center. |
| DATA | **Data management** | Dashboard: totals, active counts and "added this week" for students, questions, exams, results, subjects, categories, departments and administrators; imports run, records imported, failed rows and duplicates; recent imports. Tiles open the matching page. |
| | **Import center** | Import students or MCQs (Excel/CSV/JSON wizard), add single records, download templates. |
| | **Export center** | Export any dataset to Excel, CSV, JSON or PDF with search, subject, category, difficulty, department, status, exam, roll number and date filters, with a live preview. |
| | **Import history** | Every import: ID, file, type, date, entity, total / inserted / invalid / duplicate / skipped rows, status. Details and error reports per import. |
| | **Catalog** | Subjects, categories, difficulty levels, departments and classes with record counts; rename or merge (updates every record, and exams that draw from a renamed subject). |
| SYSTEM | Audit log, Administrators | Unchanged. Imports, bulk actions and renames are written to the audit log. |

### Entities

Implemented for the entities that exist in the database: Students, Questions, Exams, Results (exam
sessions), Administrators, Import batches. Subjects, categories (the question "Topic" column),
departments and classes (the student "Semester" column) are values stored on those records, so the
Catalog manages them as lists with counts and rename/merge rather than as separate tables. Difficulty
levels are fixed: **Basic, Intermediate, Advanced**. Imports also accept Easy / Normal / Hard (and
Medium, Beginner, Expert…).

"Exam schedules" are the exam's availability window: an exam is shown to students, and can be started,
only between *Opens at* and *Closes at* (when set). A student already sitting the exam can always finish.
Question selection is configured per exam by subject + difficulty; questions are drawn at random from
that pool (pinning specific questions to an exam is not part of this release).

---

## Importing students

1. **Import center → Import students** (or *Students → Import*).
2. **Select file** — `.xlsx`, `.csv` or `.json`. Download a template from the same screen if needed.
3. **Analyze** — the file is read in the background (the window stays responsive).
4. **Validate** — the server checks every row. Nothing is saved yet.
5. **Preview** — cards show rows detected / valid / invalid / duplicates / will be inserted / will be
   skipped. Filter to *Invalid rows* to see the problem for each row (with its row number in the file).
   You can:
   - edit a cell in the grid to fix it, then press **Re-validate**;
   - **Skip selected** rows you do not want;
   - download an **Error report** (Excel or CSV) of every row that will not be imported;
   - press **Back** or **Cancel** to stop without saving anything.
6. **Import** — all valid rows are inserted in **one transaction** (all or nothing).
7. **Results** — counts, the import ID, and the rows that were skipped.

Columns (any order; common spellings such as *Roll Number*, *Name*, *E-mail*, *Semester*, *Dept* are recognised):

| Column | Required | Rules |
|---|---|---|
| RollNumber | yes | Unique. Letters, digits, `- _ / .` (no spaces), max 50. |
| FullName | yes | Max 150. |
| Email | no | Valid address, unique among students. |
| Class | no | Class / semester / section, max 20. |
| Department | no | Max 100. |
| Status | no | Active / Inactive (empty = Active). |

Checked automatically: missing required fields, invalid email/roll formats, invalid status, duplicate
roll numbers or emails **inside the file**, and roll numbers or emails **already in the database**.

### Several student files at once (with exclusions)

`ExamPro.WinForms.exe --import-students [--dry-run] [--exclude ROLL]... [--report report.txt] FILE...`
merges any number of Excel/CSV/JSON files into **one** import (one transaction, one Import History
entry). Roll numbers are compared after trimming, removing spaces, unifying dash characters and ignoring
letter case; they are stored exactly as written. The same student in several files is imported once
(first file wins; optional fields are filled from later copies only when empty). A roll number that
appears with genuinely different names is reported as a **conflict** and not imported. Roll numbers
already in the database are left unchanged. The roll-number format is learned from the files (e.g.
`99999999-999`); rows that do not match it, or lack a roll number or name, are skipped and listed. A
*Course* column is stored as the student's Department; columns with no matching field (e.g. *Father
Name*, *Sr. No.*) are not stored. `--dry-run` shows the report without saving.

## Importing 1000 MCQs

Same wizard: **Import center → Import questions**. A 1000-question Excel file is read, validated and
saved in well under a second on the test machine (read 36–63 ms, validate 48–92 ms, save 266–389 ms).
One file may hold up to 20,000 rows.

| Column | Required | Rules |
|---|---|---|
| QuestionText | yes | Max 4000 characters. |
| OptionA, OptionB, OptionC, OptionD | yes | All four required and all different. |
| CorrectAnswer | yes | A, B, C or D. Also accepted: 1–4, "Option B", or the exact text of the correct option. |
| Subject | no | Exams draw questions by subject. |
| Category | no | Category / topic inside the subject. |
| Difficulty | no | Basic / Intermediate / Advanced (Easy / Normal / Hard accepted). Empty = Basic. |
| Explanation | no | Shown to administrators only, never to students. |

*Marks* is not a column: marks are set per exam ("Marks per question"). A *Marks* column in a file is
listed as ignored in the preview.

Duplicates: a question is a duplicate when another question in the **same subject** has the same text
(ignoring case, extra spaces and a trailing `?`/`.`). Duplicates in the file and against the existing
bank are both reported and skipped, so importing the same file twice never doubles the bank. The preview
also warns when that exact file was imported before.

## Exporting examination results

**Export center** → *Data:* **Examination results** → choose filters (exam, started from/to dates,
search, include voided) → *Format:* Excel, CSV, JSON or PDF → **Export**. The grid shows exactly what
will be exported. Other result exports:

- **Individual student results** — enter the roll number.
- **Overall examination report** — per exam: attempts, completed, in progress, average / highest /
  lowest percentage, passed, failed, pass rate.

Exports never contain passwords, password hashes or exam access codes. Student and question exports use
the same column names as the import templates, so an export can be edited and imported again.

## Templates

Ready-made files are in [`templates/`](templates):

| File | Contents |
|---|---|
| `examcore-questions-template.xlsx` / `.csv` | Header row + one example question. The Excel file has an *Instructions* sheet describing every column. |
| `examcore-questions-sample.xlsx` / `.csv` / `.json` | 20 example MCQs across the existing subjects. |
| `examcore-students-template.xlsx` / `.csv` | Header row + one example student, plus *Instructions*. |
| `examcore-students-sample.xlsx` / `.csv` / `.json` | 10 example students. |

The same files can be downloaded from the Import Center or the import wizard. Fill in one record per
row, keep the header row, save, and import. Excel: the first visible worksheet is imported (the
*Instructions* sheet is ignored). Old `.xls` files must be saved as `.xlsx` first (the app says so).
SQL files are deliberately not accepted: running SQL from a file could damage the database.

---

## Deleting an exam

**Exams → select an exam → Delete** (red button after *Copy code*). A confirmation asks
"Delete exam?"; for a published exam or one with student attempts an extra warning must be ticked first.
`DELETE api/exams/{id}`:

| Situation | What happens | Response |
|---|---|---|
| Nobody has attempted it (Draft or Published) | The exam is removed. | 200 `Deleted` |
| Students have attempted it (results exist, incl. voided) | **Soft delete**: unpublished, access code removed, hidden from the Exams list, dashboard and student portal. The row stays, so every attempt and result is preserved; Results show the title as "… (deleted)". | 200 `Archived` |
| A student is sitting it right now | Nothing changes (unpublish it and wait for them to finish). | 409 |
| Unknown or already deleted | — | 404 |

Every deletion is written to the Audit log (`Exam.Delete`, with who and when). The soft delete uses the
nullable column `Exams.DeletedAtUtc` (migration `ExamSoftDelete`, additive). There is no 403: the API
has no sign-in tokens (removed earlier on request), so the endpoint is as open as the other admin endpoints.

## Question selection by roll number

When a student starts an exam, the server picks that attempt's questions. Students whose roll number
starts with **26** receive questions **only** from *Fundamentals of C++* — subject `OOP C++`, chapters
Ch 1–12 (400 questions). Every other student (23…, 24…, 25…, anything else) gets the exam's normal
pool: its subject and difficulty settings, i.e. all categories of that subject (or the whole bank for an
"All subjects" exam).

- Applied on the server when a **new** attempt is generated, using the roll number stored in the
  database; the request from the student's PC cannot change it. Resumed attempts keep their questions.
- Questions are still chosen at random, with no repeats within one attempt.
- If an exam asks for more questions than the Fundamentals pool has, 26-students get a clear
  "not enough Fundamentals of C++ questions" message (other students are unaffected).
- The audit log notes `questions from Fundamentals of C++ only` on those students' `Session.Start` entries.
- Nothing is assigned per student; no student or question record is changed.

The rule lives in `ExamPro.Api/appsettings.json`, section `RollNumberQuestionRule` (prefix, subject, the
list of category names, and `Enabled`). Restart the API after changing it; at startup it logs how many
active questions are in the restricted pool. If the section is incomplete (e.g. no categories), the rule
switches itself off with a warning rather than restricting anyone by mistake. If chapters are renamed in
the Catalog, update the category names here too.

## Clearing the entire question bank

**Question bank → Clear question bank** (red button). It works on **every question in the database**,
not the rows on screen or the selection. The dialog first shows the totals for the whole bank (active,
inactive, used in previous exam attempts, never used) and warns if published exams would be left without
active questions. Choose one option and type `CLEAR` to confirm:

| Option | Effect |
|---|---|
| **Deactivate all questions** (recommended) | Every active question becomes inactive. Nothing is deleted; questions can be activated again. |
| **Permanently delete unused questions** | Questions never used by an exam attempt are deleted (asks once more; cannot be undone). Questions used by attempts are **never** deleted — they are deactivated instead. |

The operation runs in the API (`GET api/questions/bank-summary`, `POST api/questions/clear` with
`mode` = `DeactivateAll` or `DeleteUnused` and `confirm` = `true`) inside one transaction, blocks
question imports while it runs, and is written to the audit log (`Question.ClearBank` with the counts).
Afterwards a summary shows how many questions were deleted, deactivated and skipped (already inactive),
and the question bank reloads; the dashboard statistics update the next time the Dashboard is opened.
Exam results, answers, students and exam history are not touched.

## Database changes (migration `DataManagementModule`)

Additive only — nothing is dropped, renamed or reset; existing rows keep their data.

| Table | Added | Existing rows get |
|---|---|---|
| Students | `Email nvarchar(200)` (+ index), `CreatedAtUtc datetime2 NULL` | `''`, `NULL` |
| Questions | `Explanation nvarchar(max)`, `CreatedAtUtc datetime2 NULL` | `''`, `NULL` |
| Exams | `Difficulty nvarchar(20)`, `AvailableFromUtc`, `AvailableUntilUtc datetime2 NULL` | `''` (any), `NULL` (always open) |
| ImportBatches | new table (import history and error reports) | — |

The API applies it automatically the next time it starts. A backup was taken first:
`db-backups/ExamProCurrentDb-before-data-module-20261202.bak`. "Added this week" counts records created
from now on (older records have no creation date).

Referential integrity: deleting a student or question **permanently** is refused when it is used by an
exam attempt (deactivate instead), so results always stay complete.

## Tests

`ExamPro.WinForms.exe --test` (offline, 72 checks) covers the Excel/CSV/JSON readers and writers,
Excel files with shared strings, PDF output, templates and rendering of every screen.

`ExamPro.WinForms.exe --data-test` (42 checks) runs the full workflow against the server in
`EXAMPRO_API_URL` — **use a test copy of the database**, it adds records: add one student, import 100
students from Excel, CSV with invalid/duplicate rows, add one MCQ, import 1000 MCQs from Excel, JSON
import with duplicates and invalid rows, preview without saving, skipping rows, exporting the question
bank to Excel and results to CSV, exam schedule and difficulty selection, edit/delete with integrity
checks, bulk actions, catalog rename, import history.

`ExamPro.WinForms.exe --write-templates <folder>` regenerates the template files.
