using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using SynodeExporter.Synode;

namespace SynodeExporter.AddIn
{
    /// <summary>GLB tessellation quality offered in the Upload dialog (ExportOptions.RelativeChordTolerance).</summary>
    internal sealed class ExportQuality
    {
        public static readonly ExportQuality[] All =
        {
            new ExportQuality("Low (smaller file)", 0.002),
            new ExportQuality("Medium (default)", 0.0005),
            new ExportQuality("High (more detail)", 0.0001)
        };

        public const int DefaultIndex = 1;

        private ExportQuality(string label, double relativeChordTolerance)
        {
            Label = label;
            RelativeChordTolerance = relativeChordTolerance;
        }

        public string Label { get; private set; }

        /// <summary>Chord height relative to the body diagonal used to facet the model.</summary>
        public double RelativeChordTolerance { get; private set; }

        public override string ToString()
        {
            return Label;
        }
    }

    /// <summary>
    /// "Upload 3D Model" dialog shown by Upload to Synode before anything is exported. It only offers settings the
    /// Synode plugin API and the exporter really use: asset name, GLB file name and tessellation quality. The
    /// workspace is the one chosen at login; "Change..." logs in again so another workspace can be picked.
    /// </summary>
    internal sealed class UploadSettingsForm : Form
    {
        /// <summary>DialogResult returned when the user asks to switch workspace.</summary>
        public const DialogResult ChangeWorkspaceResult = DialogResult.Retry;

        private readonly TextBox _name;
        private readonly TextBox _fileName;
        private readonly ComboBox _quality;

        public UploadSettingsForm(string account, string workspace, string modelName, string fileName, int qualityIndex)
        {
            Text = "Upload 3D Model";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            Font = SystemFonts.MessageBoxFont;
            AutoScaleMode = AutoScaleMode.Font;
            AutoScaleDimensions = new SizeF(7F, 15F);

            var layout = new TableLayoutPanel
            {
                ColumnCount = 3,
                Location = new Point(0, 0),
                Padding = new Padding(12),
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 300F));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            AddRow(layout, "Account:", ReadOnly(account), null);
            var change = new Button { Text = "Change...", AutoSize = true, Anchor = AnchorStyles.Left };
            change.Click += (sender, e) =>
            {
                DialogResult = ChangeWorkspaceResult;
                Close();
            };
            AddRow(layout, "Workspace:", ReadOnly(string.IsNullOrEmpty(workspace) ? "(chosen at login)" : workspace), change);

            _name = new TextBox { Text = modelName, Dock = DockStyle.Fill, MaxLength = 200 };
            AddRow(layout, "Model name:", _name, null);
            _fileName = new TextBox { Text = fileName, Dock = DockStyle.Fill, MaxLength = 104 };
            AddRow(layout, "File name:", _fileName, null);
            AddRow(layout, "Export format:", ReadOnly("GLB (glTF 2.0 binary)"), null);
            _quality = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
            _quality.Items.AddRange(ExportQuality.All);
            _quality.SelectedIndex = qualityIndex >= 0 && qualityIndex < ExportQuality.All.Length ? qualityIndex : ExportQuality.DefaultIndex;
            AddRow(layout, "Export quality:", _quality, null);

            var note = new Label
            {
                Text = "The model is added to the Asset Library of this workspace.",
                AutoSize = true,
                ForeColor = SystemColors.GrayText,
                Margin = new Padding(3, 6, 3, 6)
            };
            layout.Controls.Add(note, 1, layout.RowCount);
            layout.SetColumnSpan(note, 2);
            layout.RowCount++;

            var upload = new Button { Text = "Upload to Synode", AutoSize = true, DialogResult = DialogResult.None };
            upload.Click += (sender, e) => Confirm();
            var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
            var buttons = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.RightToLeft,
                AutoSize = true,
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 8, 0, 0)
            };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(upload);
            layout.Controls.Add(buttons, 0, layout.RowCount);
            layout.SetColumnSpan(buttons, 3);
            layout.RowCount++;

            AcceptButton = upload;
            CancelButton = cancel;
            Controls.Add(layout);
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
        }

        /// <summary>Asset name entered by the user (cleaned as the server expects).</summary>
        public string ModelName
        {
            get { return SynodeClient.CleanAssetName(_name.Text); }
        }

        /// <summary>GLB file name entered by the user, always ending in ".glb".</summary>
        public string FileName
        {
            get { return SynodeCommands.SafeFileName(_fileName.Text) + ".glb"; }
        }

        public int QualityIndex
        {
            get { return _quality.SelectedIndex; }
        }

        public ExportQuality Quality
        {
            get { return ExportQuality.All[Math.Max(0, _quality.SelectedIndex)]; }
        }

        private void Confirm()
        {
            if (ModelName.Length == 0)
            {
                MessageBox.Show(this, "Enter a model name.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _name.Focus();
                return;
            }
            string typed = (_fileName.Text ?? string.Empty).Trim();
            if (typed.Length == 0 || typed.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                MessageBox.Show(this, "Enter a valid file name (letters, digits, spaces, - and _).", Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _fileName.Focus();
                return;
            }
            DialogResult = DialogResult.OK;
            Close();
        }

        private static TextBox ReadOnly(string text)
        {
            return new TextBox { Text = text ?? string.Empty, ReadOnly = true, Dock = DockStyle.Fill, TabStop = false };
        }

        private static void AddRow(TableLayoutPanel layout, string caption, Control control, Control extra)
        {
            int row = layout.RowCount;
            layout.Controls.Add(new Label { Text = caption, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 8, 3) }, 0, row);
            layout.Controls.Add(control, 1, row);
            if (extra != null)
            {
                layout.Controls.Add(extra, 2, row);
            }
            layout.RowCount++;
        }
    }
}
