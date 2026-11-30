
using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ExamPro.WinForms;

public class DashboardForm : Form
{
    private TextBox txtRollNumber;
    private Button btnLogin;
    private Label lblStatus;

    private Label lblWelcome;
    private Label lblExam;
    private ComboBox cmbExams;
    private Button btnStartExam;

    private StudentRow? currentStudent;

    public DashboardForm()
    {
        Text = "ExamPro - Student Portal";
        Size = new Size(650, 450);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.White;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;

        Label lblTitle = new Label
        {
            Text = "EXAM PRO",
            Font = new Font("Segoe UI", 25, FontStyle.Bold),
            ForeColor = Color.FromArgb(35, 75, 140),
            AutoSize = true,
            Location = new Point(220, 40)
        };

        Label lblSubtitle = new Label
        {
            Text = "Student Examination System",
            Font = new Font("Segoe UI", 11),
            ForeColor = Color.Gray,
            AutoSize = true,
            Location = new Point(215, 90)
        };

        Label lblRoll = new Label
        {
            Text = "Enter Your Roll Number",
            Font = new Font("Segoe UI", 11, FontStyle.Bold),
            AutoSize = true,
            Location = new Point(145, 155)
        };

        txtRollNumber = new TextBox
        {
            Font = new Font("Segoe UI", 12),
            Size = new Size(350, 35),
            Location = new Point(145, 190)
        };

        btnLogin = new Button
        {
            Text = "LOGIN",
            Font = new Font("Segoe UI", 11, FontStyle.Bold),
            Size = new Size(350, 42),
            Location = new Point(145, 245),
            BackColor = Color.FromArgb(35, 75, 140),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
            Cursor = Cursors.Hand
        };

        btnLogin.FlatAppearance.BorderSize = 0;
        btnLogin.Click += async (s, e) => await LoginStudent();

        lblStatus = new Label
        {
            Text = "",
            Font = new Font("Segoe UI", 9),
            ForeColor = Color.Red,
            AutoSize = true,
            Location = new Point(145, 305)
        };

        lblWelcome = new Label
        {
            Text = "",
            Font = new Font("Segoe UI", 13, FontStyle.Bold),
            ForeColor = Color.FromArgb(35, 75, 140),
            AutoSize = true,
            Location = new Point(80, 155),
            Visible = false
        };

        lblExam = new Label
        {
            Text = "Select Available Examination",
            Font = new Font("Segoe UI", 11, FontStyle.Bold),
            AutoSize = true,
            Location = new Point(80, 205),
            Visible = false
        };

        cmbExams = new ComboBox
        {
            Font = new Font("Segoe UI", 11),
            Location = new Point(80, 235),
            Size = new Size(470, 35),
            DropDownStyle = ComboBoxStyle.DropDownList,
            Visible = false
        };

        btnStartExam = new Button
        {
            Text = "START EXAM",
            Font = new Font("Segoe UI", 11, FontStyle.Bold),
            Size = new Size(470, 45),
            Location = new Point(80, 295),
            BackColor = Color.FromArgb(35, 75, 140),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
            Cursor = Cursors.Hand,
            Visible = false
        };

        btnStartExam.FlatAppearance.BorderSize = 0;
        btnStartExam.Click += async (s, e) => await StartExam();

        Controls.AddRange(new Control[]
        {
            lblTitle,
            lblSubtitle,
            lblRoll,
            txtRollNumber,
            btnLogin,
            lblStatus,
            lblWelcome,
            lblExam,
            cmbExams,
            btnStartExam
        });
    }

    private async Task LoginStudent()
    {
        string rollNumber = txtRollNumber.Text.Trim();

        if (string.IsNullOrWhiteSpace(rollNumber))
        {
            lblStatus.Text = "Please enter your roll number.";
            return;
        }

        try
        {
            btnLogin.Enabled = false;
            lblStatus.ForeColor = Color.Blue;
            lblStatus.Text = "Checking student information...";

            var students =
                await ApiClient.Get<StudentRow[]>("api/students");

            currentStudent = students?.FirstOrDefault(s =>
                s.RollNumber.Equals(
                    rollNumber,
                    StringComparison.OrdinalIgnoreCase));

            if (currentStudent == null || !currentStudent.IsActive)
            {
                lblStatus.ForeColor = Color.Red;
                lblStatus.Text = "Student not found or inactive.";
                return;
            }

            lblWelcome.Text =
                $"Welcome, {currentStudent.FullName}!";

            txtRollNumber.Visible = false;
            btnLogin.Visible = false;
            lblStatus.Visible = false;

            lblWelcome.Visible = true;
            lblExam.Visible = true;
            cmbExams.Visible = true;
            btnStartExam.Visible = true;

            await LoadExams();
        }
        catch (Exception ex)
        {
            lblStatus.ForeColor = Color.Red;
            lblStatus.Text = "Unable to connect to ExamPro API.";

            MessageBox.Show(
                ex.Message,
                "Connection Error",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
        finally
        {
            btnLogin.Enabled = true;
        }
    }

    private async Task LoadExams()
    {
        try
        {
            cmbExams.Enabled = false;
            btnStartExam.Enabled = false;

            var exams =
                await ApiClient.Get<ExamRow[]>("api/exams");

            var availableExams = exams?
                .Where(e => e.IsPublished)
                .ToList();

            if (availableExams == null || availableExams.Count == 0)
            {
                MessageBox.Show(
                    "No published examinations are available.",
                    "No Exams",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);

                return;
            }

            cmbExams.DataSource = availableExams;
            cmbExams.DisplayMember = "Title";
            cmbExams.ValueMember = "Id";
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                ex.Message,
                "Unable to Load Exams",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
        finally
        {
            cmbExams.Enabled = true;
            btnStartExam.Enabled = cmbExams.Items.Count > 0;
        }
    }

    private async Task StartExam()
    {
        if (currentStudent == null ||
            cmbExams.SelectedItem is not ExamRow selectedExam)
        {
            MessageBox.Show("Please select an examination.");
            return;
        }

        try
        {
            btnStartExam.Enabled = false;
            btnStartExam.Text = "Starting Examination...";

            // No silent retry on another endpoint: a retry could create a second
            // session, and it hid the real error (e.g. "Not enough active questions").
            var result = await ApiClient.Post<ExamStartResponse>(
                "api/sessions/start",
                new
                {
                    examId = selectedExam.Id,
                    studentId = currentStudent.Id
                });

            if (result == null)
                throw new Exception("No exam response received.");

            if (result.Questions == null || result.Questions.Count == 0)
                throw new Exception("The server returned an exam with no questions.");

            using ExamForm examForm = new ExamForm(
                result.SessionId,
                result.EndsAtUtc,
                result.Questions);

            examForm.ShowDialog(this);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                ex.Message,
                "Exam Start Error",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
        finally
        {
            btnStartExam.Enabled = true;
            btnStartExam.Text = "START EXAM";
        }
    }
}
