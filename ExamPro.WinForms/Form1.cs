using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using ExamPro.WinForms.Ui;

namespace ExamPro.WinForms
{
    /// <summary>
    /// Administrator sign-in. On a fresh installation (no administrator yet) the same
    /// screen creates the first administrator account.
    /// </summary>
    public partial class FormLogin : Form
    {
        private readonly Label lblHeading;
        private readonly Label lblIntro;
        private readonly ThemedTextBox txtUsername;
        private readonly ThemedTextBox txtPassword;
        private readonly Label lblConfirm;
        private readonly ThemedTextBox txtConfirm;
        private readonly StatusBanner banner;
        private readonly ThemedButton btnSignIn;
        private readonly ThemedButton btnCancel;

        private bool setupMode;

        public AdminLoginResult? Session { get; private set; }

        public FormLogin()
        {
            InitializeComponent();
            Theme.ApplyWindowDefaults(this);

            Text = $"{Brand.AppName} - Administrator Sign In";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            WindowFader.FadeInOnShow(this, 180);
            MaximizeBox = false;
            MinimizeBox = false;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            ClientSize = Size.Empty;
            Padding = Theme.S(24, 24, 24, 24);

            int width = Theme.S(380);
            var card = new CardPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = Theme.S(36, 32, 36, 28), Margin = new Padding(0) };
            var stack = UiFactory.Stack(width);

            var brand = UiFactory.Row();
            brand.Controls.Add(new LogoMark(44) { Margin = new Padding(0, 0, Theme.S(10), 0) });
            var brandText = UiFactory.Stack();
            brandText.AddRow(UiFactory.Label(Brand.AppName, Theme.H3, Theme.Text));
            brandText.AddRow(UiFactory.Label("Administration console", Theme.Small, Theme.TextMuted));
            brand.Controls.Add(brandText);
            stack.AddRow(brand, stretch: false).Margin = new Padding(0, 0, 0, Theme.S(24));

            lblHeading = stack.AddRow(UiFactory.Label("Sign in", Theme.H1, Theme.Text));
            lblIntro = stack.AddRow(UiFactory.Paragraph("Use your administrator account to manage students, questions, exams and results.", Theme.Body, Theme.TextMuted, width));
            lblIntro.Margin = new Padding(0, 0, 0, Theme.S(20));

            stack.AddRow(UiFactory.FieldLabel("Username"));
            txtUsername = stack.AddRow(new ThemedTextBox { MaxLength = 64 });
            stack.AddRow(UiFactory.FieldLabel("Password"));
            txtPassword = stack.AddRow(new ThemedTextBox { UseSystemPasswordChar = true, MaxLength = 128 });
            lblConfirm = stack.AddRow(UiFactory.FieldLabel("Confirm password"));
            txtConfirm = stack.AddRow(new ThemedTextBox { UseSystemPasswordChar = true, MaxLength = 128 });
            lblConfirm.Visible = txtConfirm.Visible = false;

            banner = stack.AddRow(new StatusBanner());

            var buttons = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Margin = new Padding(0, Theme.S(6), 0, 0), BackColor = Color.Transparent };
            buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            btnCancel = new ThemedButton("Back", ButtonVariant.Secondary) { Dock = DockStyle.Fill, Margin = new Padding(0, 0, Theme.S(6), 0) };
            btnSignIn = new ThemedButton("Sign in") { Dock = DockStyle.Fill, Margin = new Padding(Theme.S(6), 0, 0, 0) };
            buttons.Controls.Add(btnCancel, 0, 0);
            buttons.Controls.Add(btnSignIn, 1, 0);
            stack.AddRow(buttons);

            // Institution footer
            var university = UiFactory.Row();
            university.Margin = new Padding(0, Theme.S(20), 0, 0);
            university.Controls.Add(new UniversityMark(30) { Margin = new Padding(0, 0, Theme.S(8), 0) });
            var universityText = UiFactory.Stack();
            universityText.AddRow(UiFactory.Label(Brand.UniversityName, Theme.SmallStrong, Theme.TextSecondary), stretch: false);
            universityText.AddRow(UiFactory.Label($"Server: {ApiClient.BaseUrl}", Theme.Small, Theme.TextMuted), stretch: false);
            university.Controls.Add(universityText);
            stack.AddRow(university, stretch: false);

            card.Controls.Add(stack);
            card.Location = new Point(Padding.Left, Padding.Top); // AutoSize forms only pad docked children
            Controls.Add(card);

            AcceptButton = btnSignIn;
            CancelButton = btnCancel;
            btnCancel.DialogResult = DialogResult.Cancel;
            btnSignIn.Click += (_, _) => AsyncUi.Run(this, SubmitAsync);
            Shown += (_, _) => AsyncUi.Run(this, CheckSetupAsync);
        }

        private async Task CheckSetupAsync()
        {
            txtUsername.Focus();
            try
            {
                var status = await ApiClient.Get<SetupStatus>("api/admin/setup");
                SetSetupMode(status?.SetupRequired == true);
            }
            catch (Exception ex)
            {
                banner.Show(ex.Message, BannerKind.Error);
            }
        }

        private void SetSetupMode(bool enabled)
        {
            setupMode = enabled;
            lblConfirm.Visible = txtConfirm.Visible = enabled;
            lblHeading.Text = enabled ? "Create administrator" : "Sign in";
            lblIntro.Text = enabled
                ? "No administrator account exists yet. Create the first one now. Choose a strong password of at least 8 characters."
                : "Use your administrator account to manage students, questions, exams and results.";
            btnSignIn.Text = enabled ? "Create account" : "Sign in";
            if (enabled) banner.Show("First-time setup: this account will be able to manage the whole system.", BannerKind.Info);
        }

        private async Task SubmitAsync()
        {
            var username = txtUsername.Text.Trim();
            var password = txtPassword.Text;

            if (username.Length == 0) { txtUsername.HasError = true; banner.Show("Enter your username.", BannerKind.Error); txtUsername.Focus(); return; }
            if (password.Length == 0) { txtPassword.HasError = true; banner.Show("Enter your password.", BannerKind.Error); txtPassword.Focus(); return; }

            if (setupMode)
            {
                if (password.Length < 8) { txtPassword.HasError = true; banner.Show("The password must be at least 8 characters.", BannerKind.Error); return; }
                if (password != txtConfirm.Text) { txtConfirm.HasError = true; banner.Show("The passwords do not match.", BannerKind.Error); return; }
            }

            using (new BusyScope(this, btnSignIn, btnCancel, txtUsername, txtPassword, txtConfirm))
            {
                banner.Show(setupMode ? "Creating account…" : "Signing in…", BannerKind.Info);
                btnSignIn.Busy = true;
                try
                {
                    Session = await ApiClient.Post<AdminLoginResult>(setupMode ? "api/admin/setup" : "api/admin/login",
                        new { username, password });
                }
                catch (ApiException ex)
                {
                    txtPassword.Text = "";
                    txtConfirm.Text = "";
                    banner.Show(ex.Message, BannerKind.Error);
                    if (ex.StatusCode == System.Net.HttpStatusCode.Conflict) SetSetupMode(false);
                    return;
                }
                finally
                {
                    btnSignIn.Busy = false;
                }
            }

            if (Session == null)
            {
                banner.Show("The server did not confirm the sign-in. Please try again.", BannerKind.Error);
                return;
            }

            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
