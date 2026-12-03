using System;
using System.Drawing;
using System.Windows.Forms;
using ExamPro.WinForms.Ui;

namespace ExamPro.WinForms.Admin;

/// <summary>
/// "Delete exam?" confirmation. For a published exam, or one with student attempts, an extra warning
/// is shown and the Delete button stays disabled until the administrator ticks the acknowledgement.
/// Returns DialogResult.OK only when Delete is pressed.
/// </summary>
public sealed class ExamDeleteDialog : Form
{
    private readonly ThemedButton btnDelete;
    private readonly CheckBox? acknowledge;

    public ExamDeleteDialog(ExamRow exam)
    {
        Theme.ApplyWindowDefaults(this);
        Text = "Delete exam?";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        BackColor = Theme.Surface;
        Padding = Theme.S(28, 24, 28, 20);

        int width = Theme.S(460);
        var root = UiFactory.Stack(width);
        root.Location = new Point(Padding.Left, Padding.Top);

        root.AddRow(UiFactory.Label("Delete exam?", Theme.H2, Theme.Text)).Margin = new Padding(0, 0, 0, Theme.S(10));
        root.AddRow(UiFactory.Paragraph($"Are you sure you want to delete '{exam.Title}'? This action cannot be undone.",
            Theme.Body, Theme.TextSecondary, width)).Margin = new Padding(0, 0, 0, Theme.S(14));

        RequiresAcknowledgement = exam.IsPublished || exam.Attempts > 0;
        if (RequiresAcknowledgement)
        {
            var lines = new System.Collections.Generic.List<string>();
            if (exam.IsPublished)
                lines.Add("This exam is published. Deleting it will also remove its access code and may affect student results.");
            if (exam.Attempts > 0)
                lines.Add($"{DataUi.Plural(exam.Attempts, "student attempt is", "student attempts are")} on record. " +
                          "Their results are kept (they will show this exam as deleted), but students can no longer see or start it.");

            var warning = new StatusBanner { Width = width, Margin = new Padding(0, 0, 0, Theme.S(10)) };
            warning.Show(string.Join("\n\n", lines), BannerKind.Warning);
            root.AddRow(warning);

            acknowledge = new CheckBox
            {
                Text = exam.IsPublished ? "I understand. Delete this published exam." : "I understand. Delete this exam.",
                AutoSize = true,
                Font = Theme.BodyStrong,
                ForeColor = Theme.Text,
                Cursor = Cursors.Hand,
                Margin = new Padding(0, 0, 0, Theme.S(8))
            };
            root.AddRow(acknowledge, stretch: false);
        }

        var buttons = UiFactory.Row();
        buttons.Anchor = AnchorStyles.Right;
        buttons.Margin = new Padding(0, Theme.S(10), 0, 0);
        var cancel = new ThemedButton("Cancel", ButtonVariant.Secondary) { DialogResult = DialogResult.Cancel };
        btnDelete = new ThemedButton("Delete", ButtonVariant.Danger) { IconGlyph = DataIcons.Delete, DialogResult = DialogResult.OK };
        foreach (var b in new[] { cancel, btnDelete })
        {
            b.Size = new Size(Math.Max(Theme.S(110), b.GetPreferredSize(Size.Empty).Width), Theme.S(Theme.ControlHeight));
            b.Margin = new Padding(Theme.S(8), 0, 0, 0);
            buttons.Controls.Add(b);
        }
        root.AddRow(buttons, stretch: false);
        Controls.Add(root);

        // Esc / Cancel close without changes; Enter never triggers the destructive action.
        CancelButton = cancel;
        AcceptButton = null;
        btnDelete.Enabled = !RequiresAcknowledgement;
        if (acknowledge != null) acknowledge.CheckedChanged += (_, _) => btnDelete.Enabled = acknowledge.Checked;
        Shown += (_, _) => cancel.Focus();
    }

    /// <summary>True when the exam is published or has attempts, so the extra warning must be acknowledged.</summary>
    public bool RequiresAcknowledgement { get; }

    public bool DeleteEnabled => btnDelete.Enabled;

    /// <summary>For tests: ticks the acknowledgement box.</summary>
    internal void Acknowledge() { if (acknowledge != null) acknowledge.Checked = true; }
}
