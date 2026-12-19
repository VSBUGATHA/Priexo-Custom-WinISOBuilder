using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Priexo Custom WinISOBuilder")]
[assembly: AssemblyDescription("Capture a Windows drive (OS + Apps), compress to ESD, and build a bootable BIOS/UEFI ISO.")]
[assembly: AssemblyCompany("Priexo")]
[assembly: AssemblyProduct("Priexo Custom WinISOBuilder")]
[assembly: AssemblyVersion("1.0.3.0")]
[assembly: AssemblyFileVersion("1.0.3.0")]

namespace PriexoCustomWinISOBuilder
{
    internal static class NativeMethods
    {
        public const uint ES_CONTINUOUS = 0x80000000;
        public const uint ES_SYSTEM_REQUIRED = 0x00000001;
        public const uint DDD_RAW_TARGET_PATH = 0x00000001;
        public const uint DDD_REMOVE_DEFINITION = 0x00000002;
        public const uint DDD_EXACT_MATCH_ON_REMOVE = 0x00000004;

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern uint SetThreadExecutionState(uint esFlags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DefineDosDevice(uint dwFlags, string lpDeviceName, string lpTargetPath);
    }

    internal sealed class DriveOption
    {
        public string Path { get; set; }
        public string Display { get; set; }

        public override string ToString()
        {
            return Display;
        }
    }

    internal sealed class MainForm : Form
    {
        private float _dpiScale = 1.0f;

        private ComboBox _cmbSource;
        private Button _btnRefreshDrives;
        private Button _btnBrowseSource;
        private Label _lblSourceStatus;

        private TextBox _txtBaseIso;
        private Button _btnBrowseBaseIso;

        private TextBox _txtOutputIso;
        private Button _btnBrowseOutputIso;

        private TextBox _txtWorkDir;
        private Button _btnBrowseWorkDir;

        private TextBox _txtImageName;

        private CheckBox _chkReuseWork;
        private CheckBox _chkDeleteWork;
        private CheckBox _chkShutdown;

        private Label _lblAdkStatus;
        private Button _btnInstallAdk;

        private ProgressBar _progressBar;
        private Label _lblProgressStatus;
        private TextBox _txtLog;

        private Button _btnBuild;
        private Button _btnCancel;

        private readonly object _procLock = new object();
        private Process _activeProcess;
        private volatile bool _cancelRequested;
        private volatile bool _isBuilding;
        private string _oscdimgPath;

        private static readonly Regex PercentRegex = new Regex(@"(\d+(?:\.\d+)?)\s*%", RegexOptions.Compiled);

        public MainForm()
        {
            using (Graphics g = CreateGraphics())
            {
                _dpiScale = Math.Max(1.0f, g.DpiX / 96.0f);
            }

            InitializeLayout();
            RefreshDrives();
            DetectDefaults();
            RefreshAdkStatus();
        }

        private int S(int px)
        {
            return (int)Math.Round(px * _dpiScale);
        }

        private void InitializeLayout()
        {
            Text = "Priexo Custom WinISOBuilder";
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(S(820), S(720));
            MinimumSize = new Size(S(760), S(640));
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 9.0f, FontStyle.Regular);
            BackColor = Color.FromArgb(245, 247, 250);
            Padding = new Padding(S(16));
            Icon = SystemIcons.Shield;

            // Root vertical layout: Header, Form Grid, Actions, ProgressBar, Log
            TableLayoutPanel root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 5
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            Controls.Add(root);

            // 0. Header panel
            FlowLayoutPanel headerPanel = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                Dock = DockStyle.Top,
                Margin = new Padding(0, 0, 0, S(10))
            };
            Label lblTitle = new Label
            {
                Text = "Priexo Custom WinISOBuilder",
                Font = new Font("Segoe UI", 12.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(20, 35, 60),
                AutoSize = true,
                Margin = new Padding(0, 0, 0, S(2))
            };
            Label lblSub = new Label
            {
                Text = "Select a Windows drive, compress it to WIM/ESD, and build a bootable BIOS/UEFI ISO.",
                Font = new Font("Segoe UI", 8.5f, FontStyle.Regular),
                ForeColor = Color.FromArgb(90, 100, 115),
                AutoSize = true,
                MaximumSize = new Size(S(760), 0),
                Margin = new Padding(0)
            };
            headerPanel.Controls.Add(lblTitle);
            headerPanel.Controls.Add(lblSub);
            root.Controls.Add(headerPanel, 0, 0);

            // 1. Form Grid (4 columns: Label | Input | ExtraBtn | ActionBtn)
            TableLayoutPanel grid = new TableLayoutPanel
            {
                ColumnCount = 4,
                RowCount = 9,
                AutoSize = true,
                Dock = DockStyle.Top,
                Margin = new Padding(0, 0, 0, S(8))
            };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            int row = 0;

            // Row 0: Source Drive
            grid.Controls.Add(CreateFieldLabel("Source Drive / Dir:"), 0, row);
            _cmbSource = new ComboBox
            {
                Dock = DockStyle.Fill,
                DropDownStyle = ComboBoxStyle.DropDown,
                Font = new Font("Segoe UI", 8.5f, FontStyle.Regular),
                Margin = new Padding(0, S(3), S(6), S(2))
            };
            _cmbSource.SelectedIndexChanged += (s, e) => UpdateSourceStatus();
            _cmbSource.TextChanged += (s, e) => UpdateSourceStatus();
            grid.Controls.Add(_cmbSource, 1, row);

            _btnRefreshDrives = CreateActionButton("Refresh");
            _btnRefreshDrives.Click += (s, e) => RefreshDrives();
            grid.Controls.Add(_btnRefreshDrives, 2, row);

            _btnBrowseSource = CreateActionButton("Browse...");
            _btnBrowseSource.Click += (s, e) => BrowseFolder(_cmbSource, "Select Source Windows Drive or Folder");
            grid.Controls.Add(_btnBrowseSource, 3, row);
            row++;

            // Row 1: Source Status
            _lblSourceStatus = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(S(610), 0),
                Font = new Font("Segoe UI", 8.2f, FontStyle.Regular),
                Margin = new Padding(0, 0, 0, S(6))
            };
            grid.Controls.Add(_lblSourceStatus, 1, row);
            grid.SetColumnSpan(_lblSourceStatus, 3);
            row++;

            // Row 2: Base ISO
            grid.Controls.Add(CreateFieldLabel("Base Windows ISO:"), 0, row);
            _txtBaseIso = new TextBox
            {
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 8.5f, FontStyle.Regular),
                Margin = new Padding(0, S(3), S(6), S(4))
            };
            grid.Controls.Add(_txtBaseIso, 1, row);
            grid.SetColumnSpan(_txtBaseIso, 2);

            _btnBrowseBaseIso = CreateActionButton("Browse...");
            _btnBrowseBaseIso.Click += (s, e) => BrowseOpenIso();
            grid.Controls.Add(_btnBrowseBaseIso, 3, row);
            row++;

            // Row 3: Output ISO
            grid.Controls.Add(CreateFieldLabel("Output ISO File:"), 0, row);
            _txtOutputIso = new TextBox
            {
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 8.5f, FontStyle.Regular),
                Margin = new Padding(0, S(3), S(6), S(4))
            };
            grid.Controls.Add(_txtOutputIso, 1, row);
            grid.SetColumnSpan(_txtOutputIso, 2);

            _btnBrowseOutputIso = CreateActionButton("Save As...");
            _btnBrowseOutputIso.Click += (s, e) => BrowseSaveIso();
            grid.Controls.Add(_btnBrowseOutputIso, 3, row);
            row++;

            // Row 4: Temp Work Folder
            grid.Controls.Add(CreateFieldLabel("Temp Work Folder:"), 0, row);
            _txtWorkDir = new TextBox
            {
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 8.5f, FontStyle.Regular),
                Margin = new Padding(0, S(3), S(6), S(4))
            };
            _txtWorkDir.TextChanged += (s, e) => UpdateReuseAvailability();
            grid.Controls.Add(_txtWorkDir, 1, row);
            grid.SetColumnSpan(_txtWorkDir, 2);

            _btnBrowseWorkDir = CreateActionButton("Browse...");
            _btnBrowseWorkDir.Click += (s, e) => BrowseFolder(_txtWorkDir, "Select Temporary Work Folder");
            grid.Controls.Add(_btnBrowseWorkDir, 3, row);
            row++;

            // Row 5: Single optimized compression mode (Fast capture -> Ultra ESD smallest ISO)
            grid.Controls.Add(CreateFieldLabel("Compression:"), 0, row);
            Label lblCompression = new Label
            {
                Text = "Fast Capture (/Compress:fast) -> Ultra ESD (/Compress:recovery, smallest ISO)",
                AutoSize = true,
                MaximumSize = new Size(S(610), 0),
                Anchor = AnchorStyles.Left,
                Font = new Font("Segoe UI", 8.2f, FontStyle.Regular),
                ForeColor = Color.FromArgb(30, 90, 140),
                Margin = new Padding(0, S(4), 0, S(4))
            };
            grid.Controls.Add(lblCompression, 1, row);
            grid.SetColumnSpan(lblCompression, 3);
            row++;

            // Row 6: Image Name
            grid.Controls.Add(CreateFieldLabel("Image Name:"), 0, row);
            _txtImageName = new TextBox
            {
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 8.5f, FontStyle.Regular),
                Text = "Windows 11 Custom",
                Margin = new Padding(0, S(3), 0, S(4))
            };
            grid.Controls.Add(_txtImageName, 1, row);
            grid.SetColumnSpan(_txtImageName, 3);
            row++;

            // Row 7: Options (stacked vertically to prevent any horizontal overlap)
            grid.Controls.Add(CreateFieldLabel("Options:"), 0, row);
            FlowLayoutPanel optsPanel = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                Margin = new Padding(0, S(2), 0, S(4))
            };
            _chkReuseWork = new CheckBox
            {
                Text = "Reuse existing Work Folder setup files (if found)",
                Font = new Font("Segoe UI", 8.5f, FontStyle.Regular),
                AutoSize = true
            };
            _chkDeleteWork = new CheckBox
            {
                Text = "Delete Temp Work Folder after build",
                Font = new Font("Segoe UI", 8.5f, FontStyle.Regular),
                AutoSize = true,
                Checked = true
            };
            _chkShutdown = new CheckBox
            {
                Text = "Shut down PC automatically after ISO is created (30s delay)",
                Font = new Font("Segoe UI", 8.5f, FontStyle.Regular),
                AutoSize = true
            };
            optsPanel.Controls.Add(_chkReuseWork);
            optsPanel.Controls.Add(_chkDeleteWork);
            optsPanel.Controls.Add(_chkShutdown);
            grid.Controls.Add(optsPanel, 1, row);
            grid.SetColumnSpan(optsPanel, 3);
            row++;

            // Row 8: Windows ADK Status
            grid.Controls.Add(CreateFieldLabel("Windows ADK:"), 0, row);
            _lblAdkStatus = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(S(500), 0),
                Anchor = AnchorStyles.Left,
                Font = new Font("Segoe UI", 8.2f, FontStyle.Regular),
                Margin = new Padding(0, S(4), S(6), S(4))
            };
            grid.Controls.Add(_lblAdkStatus, 1, row);
            grid.SetColumnSpan(_lblAdkStatus, 2);

            _btnInstallAdk = CreateActionButton("Install ADK (winget)");
            _btnInstallAdk.Click += (s, e) => InstallAdkAsync();
            grid.Controls.Add(_btnInstallAdk, 3, row);

            root.Controls.Add(grid, 0, 1);

            // 2. Action Bar (Build, Cancel, Status)
            TableLayoutPanel actionBar = new TableLayoutPanel
            {
                ColumnCount = 3,
                RowCount = 1,
                AutoSize = true,
                Dock = DockStyle.Top,
                Margin = new Padding(0, S(2), 0, S(8))
            };
            actionBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            actionBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            actionBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            _btnBuild = new Button
            {
                Text = "Build Bootable ISO",
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(S(14), S(6), S(14), S(6)),
                BackColor = Color.FromArgb(0, 103, 192),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 9.0f, FontStyle.Bold),
                Margin = new Padding(0, 0, S(8), 0)
            };
            _btnBuild.FlatAppearance.BorderSize = 0;
            _btnBuild.Click += (s, e) => StartBuild();
            actionBar.Controls.Add(_btnBuild, 0, 0);

            _btnCancel = new Button
            {
                Text = "Cancel",
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(S(12), S(6), S(12), S(6)),
                Enabled = false,
                Margin = new Padding(0, 0, S(12), 0)
            };
            _btnCancel.Click += (s, e) => CancelBuild();
            actionBar.Controls.Add(_btnCancel, 1, 0);

            _lblProgressStatus = new Label
            {
                Text = "Ready.",
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Font = new Font("Segoe UI", 8.8f, FontStyle.Regular),
                ForeColor = Color.FromArgb(50, 60, 75),
                Margin = new Padding(0, S(2), 0, 0)
            };
            actionBar.Controls.Add(_lblProgressStatus, 2, 0);

            root.Controls.Add(actionBar, 0, 2);

            // 3. Progress Bar
            _progressBar = new ProgressBar
            {
                Dock = DockStyle.Top,
                Height = S(18),
                Minimum = 0,
                Maximum = 100,
                Margin = new Padding(0, 0, 0, S(8))
            };
            root.Controls.Add(_progressBar, 0, 3);

            // 4. Log Output
            _txtLog = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = Color.FromArgb(24, 26, 31),
                ForeColor = Color.FromArgb(220, 224, 230),
                Font = new Font("Consolas", 8.5f),
                Margin = new Padding(0)
            };
            root.Controls.Add(_txtLog, 0, 4);

            FormClosing += MainForm_FormClosing;
        }

        private Label CreateFieldLabel(string text)
        {
            return new Label
            {
                Text = text,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Font = new Font("Segoe UI", 8.8f, FontStyle.Bold),
                ForeColor = Color.FromArgb(45, 55, 70),
                Margin = new Padding(0, S(4), S(10), S(4))
            };
        }

        private Button CreateActionButton(string text)
        {
            return new Button
            {
                Text = text,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(S(8), S(2), S(8), S(2)),
                Font = new Font("Segoe UI", 8.5f, FontStyle.Regular),
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Margin = new Padding(0, S(1), S(4), S(2))
            };
        }

        private void MainForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (_isBuilding)
            {
                DialogResult res = MessageBox.Show(
                    "A build is currently running. Cancel the build and exit?",
                    "Build in Progress",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning);
                if (res != DialogResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }
                CancelBuild();
            }
        }

        private void RefreshDrives()
        {
            string current = GetSelectedSourcePath();
            _cmbSource.Items.Clear();

            DriveOption preferred = null;
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                if (!d.IsReady) continue;
                if (d.DriveType != DriveType.Fixed && d.DriveType != DriveType.Removable) continue;

                double totalGb = d.TotalSize / (1024.0 * 1024.0 * 1024.0);
                double usedGb = (d.TotalSize - d.AvailableFreeSpace) / (1024.0 * 1024.0 * 1024.0);
                string label = string.IsNullOrEmpty(d.VolumeLabel) ? "Local Disk" : d.VolumeLabel;
                bool hasWin = File.Exists(Path.Combine(d.Name, "Windows\\System32\\ntoskrnl.exe"));
                string tag = hasWin ? " [Windows OS]" : "";

                DriveOption opt = new DriveOption
                {
                    Path = d.Name,
                    Display = string.Format("{0}  [{1}]{2} - {3:F1} GB used / {4:F1} GB", d.Name, label, tag, usedGb, totalGb)
                };
                _cmbSource.Items.Add(opt);

                if (!string.IsNullOrEmpty(current) && string.Equals(d.Name, current, StringComparison.OrdinalIgnoreCase))
                {
                    preferred = opt;
                }
                else if (preferred == null && string.Equals(d.Name, "E:\\", StringComparison.OrdinalIgnoreCase))
                {
                    preferred = opt;
                }
            }

            if (preferred != null)
            {
                _cmbSource.SelectedItem = preferred;
            }
            else if (_cmbSource.Items.Count > 0)
            {
                foreach (object item in _cmbSource.Items)
                {
                    DriveOption opt = item as DriveOption;
                    if (opt != null && !string.Equals(opt.Path, Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase))
                    {
                        _cmbSource.SelectedItem = opt;
                        break;
                    }
                }
                if (_cmbSource.SelectedIndex < 0)
                {
                    _cmbSource.SelectedIndex = 0;
                }
            }

            UpdateSourceStatus();
        }

        private string GetSelectedSourcePath()
        {
            DriveOption opt = _cmbSource.SelectedItem as DriveOption;
            if (opt != null) return opt.Path;
            return (_cmbSource.Text ?? string.Empty).Trim();
        }

        private void UpdateSourceStatus()
        {
            string src = GetSelectedSourcePath();
            if (string.IsNullOrEmpty(src) || !Directory.Exists(src))
            {
                _lblSourceStatus.Text = "Select an existing drive or folder.";
                _lblSourceStatus.ForeColor = Color.Firebrick;
                return;
            }

            bool hasKernel = File.Exists(Path.Combine(src, "Windows\\System32\\ntoskrnl.exe"));
            if (!hasKernel)
            {
                _lblSourceStatus.Text = "Note: Windows\\System32\\ntoskrnl.exe not found in this path (not a standard Windows OS volume).";
                _lblSourceStatus.ForeColor = Color.DarkOrange;
                return;
            }

            bool hasSysprep = File.Exists(Path.Combine(src, "Windows\\System32\\Sysprep\\Sysprep_succeeded.tag"));
            if (hasSysprep)
            {
                _lblSourceStatus.Text = "Windows OS detected (Sysprep completed - ready for clean Setup ISO).";
                _lblSourceStatus.ForeColor = Color.ForestGreen;
            }
            else
            {
                _lblSourceStatus.Text = "Windows OS detected (Not Sysprepped - works best on same hardware; may warn on Setup).";
                _lblSourceStatus.ForeColor = Color.DarkOrange;
            }
        }

        private void DetectDefaults()
        {
            string defaultBase = @"D:\SOFTWARES\Windows\26300.10253.261210-1218.26H2_GE_RELEASE_SVC_IM_CLIENTPRO_OEMRET_X64FRE_EN-US.ISO";
            if (File.Exists(defaultBase))
            {
                _txtBaseIso.Text = defaultBase;
            }
            else if (Directory.Exists(@"D:\SOFTWARES\Windows"))
            {
                string[] isos = Directory.GetFiles(@"D:\SOFTWARES\Windows", "*.iso");
                if (isos.Length > 0)
                {
                    _txtBaseIso.Text = isos[0];
                }
            }

            string targetDrive = Directory.Exists(@"D:\") ? @"D:\" : Path.GetPathRoot(Environment.SystemDirectory);
            _txtOutputIso.Text = Path.Combine(targetDrive, "Windows11_Custom.iso");
            _txtWorkDir.Text = Path.Combine(targetDrive, "WinISO_Work");
            UpdateReuseAvailability();
        }

        private void UpdateReuseAvailability()
        {
            string work = (_txtWorkDir.Text ?? string.Empty).Trim();
            bool hasBootFiles = !string.IsNullOrEmpty(work)
                && File.Exists(Path.Combine(work, @"boot\etfsboot.com"))
                && File.Exists(Path.Combine(work, @"efi\microsoft\boot\efisys.bin"));
            _chkReuseWork.Enabled = hasBootFiles;
            _chkReuseWork.Checked = hasBootFiles;
        }

        private void RefreshAdkStatus()
        {
            bool isBundled;
            _oscdimgPath = FindOscdimg(out isBundled);
            if (!string.IsNullOrEmpty(_oscdimgPath))
            {
                _lblAdkStatus.Text = isBundled
                    ? "Bundled oscdimg.exe ready (ADK built into app)"
                    : "oscdimg.exe ready (" + _oscdimgPath + ")";
                _lblAdkStatus.ForeColor = Color.ForestGreen;
                _btnInstallAdk.Visible = false;
            }
            else
            {
                _lblAdkStatus.Text = "oscdimg.exe not found (Windows ADK Deployment Tools required).";
                _lblAdkStatus.ForeColor = Color.Firebrick;
                _btnInstallAdk.Visible = true;
            }
        }

        private static string FindOscdimg(out bool isBundled)
        {
            isBundled = false;

            string localExe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "oscdimg.exe");
            if (File.Exists(localExe)) return localExe;

            string prog86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string kitsRoot = Path.Combine(prog86, "Windows Kits");
            if (Directory.Exists(kitsRoot))
            {
                try
                {
                    string[] files = Directory.GetFiles(kitsRoot, "oscdimg.exe", SearchOption.AllDirectories);
                    foreach (string f in files)
                    {
                        if (f.IndexOf("amd64", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            return f;
                        }
                    }
                    if (files.Length > 0) return files[0];
                }
                catch
                {
                }
            }

            string extracted = ExtractBundledOscdimg();
            if (!string.IsNullOrEmpty(extracted))
            {
                isBundled = true;
                return extracted;
            }
            return null;
        }

        private static string ExtractBundledOscdimg()
        {
            try
            {
                Assembly asm = Assembly.GetExecutingAssembly();
                using (Stream stream = asm.GetManifestResourceStream("oscdimg.exe"))
                {
                    if (stream == null) return null;

                    string appDataDir = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "PriexoCustomWinISOBuilder");
                    Directory.CreateDirectory(appDataDir);
                    string targetPath = Path.Combine(appDataDir, "oscdimg.exe");

                    if (!File.Exists(targetPath) || new FileInfo(targetPath).Length != stream.Length)
                    {
                        using (FileStream fs = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            stream.CopyTo(fs);
                        }
                    }
                    return targetPath;
                }
            }
            catch
            {
                return null;
            }
        }

        private void BrowseFolder(Control target, string description)
        {
            using (FolderBrowserDialog dlg = new FolderBrowserDialog())
            {
                dlg.Description = description;
                string current = target.Text.Trim();
                if (Directory.Exists(current)) dlg.SelectedPath = current;
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    target.Text = dlg.SelectedPath;
                }
            }
        }

        private void BrowseOpenIso()
        {
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Title = "Select Base Windows Setup ISO";
                dlg.Filter = "ISO Images (*.iso)|*.iso|All Files (*.*)|*.*";
                if (File.Exists(_txtBaseIso.Text))
                {
                    dlg.InitialDirectory = Path.GetDirectoryName(_txtBaseIso.Text);
                }
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    _txtBaseIso.Text = dlg.FileName;
                }
            }
        }

        private void BrowseSaveIso()
        {
            using (SaveFileDialog dlg = new SaveFileDialog())
            {
                dlg.Title = "Save Output Bootable ISO As";
                dlg.Filter = "ISO Images (*.iso)|*.iso";
                dlg.DefaultExt = "iso";
                if (!string.IsNullOrEmpty(_txtOutputIso.Text))
                {
                    dlg.FileName = Path.GetFileName(_txtOutputIso.Text);
                    string dir = Path.GetDirectoryName(_txtOutputIso.Text);
                    if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) dlg.InitialDirectory = dir;
                }
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    _txtOutputIso.Text = dlg.FileName;
                }
            }
        }

        private void InstallAdkAsync()
        {
            _btnInstallAdk.Enabled = false;
            _btnBuild.Enabled = false;
            AppendLog("Installing Windows ADK Deployment Tools via winget...");
            SetStatus("Installing Windows ADK...", true, 0);

            Thread t = new Thread(() =>
            {
                try
                {
                    int code = RunProcessStreaming(
                        "winget.exe",
                        "install -e --id Microsoft.WindowsADK --override \"/features OptionId.DeploymentTools /quiet /norestart\" --accept-package-agreements --accept-source-agreements",
                        false);
                    if (code != 0)
                    {
                        AppendLog(string.Format("winget returned exit code {0}.", code));
                    }
                }
                catch (Exception ex)
                {
                    AppendLog("ERROR installing ADK: " + ex.Message);
                }
                finally
                {
                    BeginInvoke((Action)(() =>
                    {
                        RefreshAdkStatus();
                        _btnInstallAdk.Enabled = true;
                        _btnBuild.Enabled = true;
                        SetStatus("Ready.", false, 0);
                    }));
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        private void StartBuild()
        {
            string sourcePath = EnsureTrailingBackslashIfDriveRoot(GetSelectedSourcePath());
            string baseIso = _txtBaseIso.Text.Trim();
            string outputIso = _txtOutputIso.Text.Trim();
            string workDir = _txtWorkDir.Text.Trim();
            string imageName = _txtImageName.Text.Trim();
            if (string.IsNullOrEmpty(imageName)) imageName = "Windows 11 Custom";

            bool reuseWork = _chkReuseWork.Enabled && _chkReuseWork.Checked;
            bool deleteWork = _chkDeleteWork.Checked;
            bool autoShutdown = _chkShutdown.Checked;

            if (string.IsNullOrEmpty(sourcePath) || !Directory.Exists(sourcePath))
            {
                MessageBox.Show(this, "Please select a valid Source Drive or Folder.", "Invalid Source", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            if (!File.Exists(baseIso))
            {
                MessageBox.Show(this, "Please select an existing Base Windows Setup ISO file.", "Missing Base ISO", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            if (string.IsNullOrEmpty(outputIso) || string.IsNullOrEmpty(workDir))
            {
                MessageBox.Show(this, "Please specify both Output ISO File and Temp Work Folder.", "Missing Paths", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            if (string.IsNullOrEmpty(_oscdimgPath) || !File.Exists(_oscdimgPath))
            {
                RefreshAdkStatus();
                if (string.IsNullOrEmpty(_oscdimgPath))
                {
                    MessageBox.Show(this, "oscdimg.exe is required. Click 'Install ADK (winget)' first.", "ADK Required", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }

            string fullSrc = Path.GetFullPath(sourcePath).TrimEnd('\\');
            string fullWork = Path.GetFullPath(workDir).TrimEnd('\\');
            if (fullWork.StartsWith(fullSrc + "\\", StringComparison.OrdinalIgnoreCase) || string.Equals(fullWork, fullSrc, StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(this, "Temp Work Folder cannot be inside the Source Drive/Folder.", "Invalid Work Folder", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            if (File.Exists(Path.Combine(sourcePath, "Windows\\System32\\ntoskrnl.exe"))
                && !File.Exists(Path.Combine(sourcePath, "Windows\\System32\\Sysprep\\Sysprep_succeeded.tag")))
            {
                DialogResult ans = MessageBox.Show(
                    this,
                    "Sysprep_succeeded.tag was NOT found on the source drive.\n" +
                    "Capturing a non-sysprepped Windows installation may cause Setup/OOBE issues on different hardware.\n\n" +
                    "Do you want to continue anyway?",
                    "Not Sysprepped Warning",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning);
                if (ans != DialogResult.Yes) return;
            }

            try
            {
                string workRoot = Path.GetPathRoot(fullWork);
                DriveInfo outDrive = new DriveInfo(workRoot);
                double freeGb = outDrive.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                if (freeGb < 40.0)
                {
                    DialogResult spaceAns = MessageBox.Show(
                        this,
                        string.Format("Drive {0} has only {1:F1} GB free space. Recommended is at least 50-60 GB.\nContinue anyway?", workRoot, freeGb),
                        "Low Disk Space",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Warning);
                    if (spaceAns != DialogResult.Yes) return;
                }
            }
            catch
            {
            }

            _txtLog.Clear();
            SetUiBusy(true);
            _cancelRequested = false;

            Thread worker = new Thread(() => ExecuteBuild(sourcePath, baseIso, outputIso, workDir, imageName, reuseWork, deleteWork, autoShutdown));
            worker.IsBackground = true;
            worker.Start();
        }

        private static string QuoteDirArg(string path)
        {
            string trimmed = (path ?? string.Empty).Trim();
            if (trimmed.Length == 2 && trimmed[1] == ':')
            {
                return "\"" + trimmed + "\\.\"";
            }
            if (trimmed.Length == 3 && trimmed[1] == ':' && trimmed[2] == '\\')
            {
                return "\"" + trimmed + ".\"";
            }
            return "\"" + trimmed.TrimEnd('\\') + "\"";
        }

        private static string FormatDismFlag(string flagName, string value)
        {
            string v = (value ?? string.Empty).Trim();
            bool isDriveRoot = (v.Length == 3 && v[1] == ':' && v[2] == '\\');
            if (!isDriveRoot)
            {
                v = v.TrimEnd('\\');
            }
            string combined = flagName + ":" + v;
            if (combined.IndexOf(' ') >= 0)
            {
                return "\"" + combined + "\"";
            }
            return combined;
        }

        private static string EnsureTrailingBackslashIfDriveRoot(string path)
        {
            string trimmed = path.Trim();
            if (trimmed.Length == 2 && trimmed[1] == ':')
            {
                return trimmed + "\\";
            }
            return trimmed;
        }

        private void CancelBuild()
        {
            _cancelRequested = true;
            AppendLog("[!] Cancellation requested. Stopping active process...");
            lock (_procLock)
            {
                if (_activeProcess != null)
                {
                    try
                    {
                        if (!_activeProcess.HasExited)
                        {
                            _activeProcess.Kill();
                        }
                    }
                    catch
                    {
                    }
                }
            }
        }

        private void ExecuteBuild(
            string sourcePath,
            string baseIso,
            string outputIso,
            string workDir,
            string imageName,
            bool reuseWork,
            bool deleteWork,
            bool autoShutdown)
        {
            bool succeeded = false;
            NativeMethods.SetThreadExecutionState(NativeMethods.ES_CONTINUOUS | NativeMethods.ES_SYSTEM_REQUIRED);

            try
            {
                AppendLog("=== Starting Bootable ISO Build ===");
                AppendLog("Source: " + sourcePath);
                AppendLog("Base ISO: " + baseIso);
                AppendLog("Output ISO: " + outputIso);
                AppendLog("Work Folder: " + workDir);
                AppendLog("Compression: Fast Capture (/Compress:fast) -> Ultra ESD (/Compress:recovery)");

                string wimPath = Path.Combine(workDir, @"sources\install.wim");
                string esdPath = Path.Combine(workDir, @"sources\install.esd");
                string etfsBoot = Path.Combine(workDir, @"boot\etfsboot.com");
                string efiSys = Path.Combine(workDir, @"efi\microsoft\boot\efisys.bin");

                if (reuseWork && File.Exists(etfsBoot) && File.Exists(efiSys))
                {
                    AppendLog("[1/4] Reusing existing Work Folder setup files...");
                    SafeDeleteFile(wimPath);
                    SafeDeleteFile(esdPath);
                }
                else
                {
                    SetStatus("Step 1/4: Preparing setup files from Base ISO...", true, 0);
                    AppendLog("[1/4] Preparing Work Folder from Base ISO...");
                    if (Directory.Exists(workDir))
                    {
                        AppendLog("Cleaning previous Work Folder...");
                        SafeDeleteDirectory(workDir);
                    }
                    Directory.CreateDirectory(workDir);

                    CopyBaseIsoFiles(baseIso, workDir);
                    ThrowIfCancelled();

                    AppendLog("Clearing read-only attributes...");
                    ClearReadOnlyRecursive(workDir);
                }

                SetStatus("Step 2/4: Capturing Windows image (0%)...", false, 0);
                int captureCode = CaptureDriveWithOptionalVss(sourcePath, wimPath, workDir, outputIso, imageName);
                ThrowIfCancelled();
                if (captureCode != 0)
                {
                    if (captureCode == 433)
                    {
                        AppendLog("[ERROR 433] Source drive disconnected or experienced an I/O drop mid-capture. Check cable/USB port.");
                    }
                    throw new Exception("DISM /Capture-Image failed with exit code " + captureCode);
                }

                SetStatus("Step 3/4: Compressing WIM -> ESD (0%)...", false, 0);
                AppendLog(string.Format("[3/4] Compressing WIM to ESD ({0}) with /Compress:recovery...", esdPath));

                string dismExportArgs = string.Format(
                    "/Export-Image {0} /SourceIndex:1 {1} /Compress:recovery /CheckIntegrity",
                    FormatDismFlag("/SourceImageFile", wimPath),
                    FormatDismFlag("/DestinationImageFile", esdPath));

                int exportCode = RunProcessStreaming("dism.exe", dismExportArgs, true, "Step 3/4: Exporting to ESD");
                ThrowIfCancelled();
                if (exportCode != 0 || !File.Exists(esdPath))
                {
                    throw new Exception("DISM /Export-Image failed with exit code " + exportCode);
                }

                AppendLog("Removing intermediate install.wim...");
                SafeDeleteFile(wimPath);

                if (!File.Exists(etfsBoot) || !File.Exists(efiSys))
                {
                    throw new Exception("Required boot files (etfsboot.com / efisys.bin) missing in " + workDir);
                }

                string outDir = Path.GetDirectoryName(outputIso);
                if (!string.IsNullOrEmpty(outDir) && !Directory.Exists(outDir))
                {
                    Directory.CreateDirectory(outDir);
                }
                SafeDeleteFile(outputIso);

                SetStatus("Step 4/4: Generating bootable ISO with oscdimg...", false, 0);
                AppendLog("[4/4] Building bootable ISO: " + outputIso);

                string oscdimgArgs = string.Format(
                    "-m -o -u2 -udfver102 \"-bootdata:2#p0,e,b{0}#pEF,e,b{1}\" {2} \"{3}\"",
                    etfsBoot, efiSys, QuoteDirArg(workDir), outputIso);

                int isoCode = RunProcessStreaming(_oscdimgPath, oscdimgArgs, true, "Step 4/4: Creating ISO");
                ThrowIfCancelled();
                if (isoCode != 0 || !File.Exists(outputIso))
                {
                    throw new Exception("oscdimg.exe failed with exit code " + isoCode);
                }

                double isoGb = new FileInfo(outputIso).Length / (1024.0 * 1024.0 * 1024.0);
                AppendLog(string.Format("=== SUCCESS! ISO Created: {0} ({1:F2} GB) ===", outputIso, isoGb));
                SetStatus(string.Format("Completed! ISO size: {0:F2} GB", isoGb), false, 100);
                succeeded = true;

                if (deleteWork)
                {
                    AppendLog("Cleaning up Temp Work Folder: " + workDir);
                    try
                    {
                        SafeDeleteDirectory(workDir);
                        AppendLog("Temp Work Folder deleted.");
                    }
                    catch (Exception cleanEx)
                    {
                        AppendLog("[WARNING] ISO succeeded, but could not fully delete Temp Work Folder: " + cleanEx.Message);
                    }
                }

                if (autoShutdown)
                {
                    AppendLog("Auto-shutdown enabled: shutting down PC in 30 seconds (run 'shutdown /a' to abort)...");
                    Process.Start("shutdown.exe", "/s /t 30");
                }
                else
                {
                    BeginInvoke((Action)(() =>
                    {
                        MessageBox.Show(
                            this,
                            string.Format("Bootable Windows ISO created successfully!\n\nFile: {0}\nSize: {1:F2} GB", outputIso, isoGb),
                            "Build Complete",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Information);
                    }));
                }
            }
            catch (OperationCanceledException)
            {
                AppendLog("=== Build Cancelled by User ===");
                SetStatus("Cancelled.", false, 0);
            }
            catch (Exception ex)
            {
                AppendLog("[ERROR] " + ex.Message);
                SetStatus("Failed: " + ex.Message, false, 0);
                if (!autoShutdown || !succeeded)
                {
                    BeginInvoke((Action)(() =>
                    {
                        MessageBox.Show(this, ex.Message, "Build Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }));
                }
            }
            finally
            {
                NativeMethods.SetThreadExecutionState(NativeMethods.ES_CONTINUOUS);
                BeginInvoke((Action)(() =>
                {
                    SetUiBusy(false);
                    UpdateReuseAvailability();
                }));
            }
        }

        private int CaptureDriveWithOptionalVss(string sourcePath, string wimPath, string workDir, string outputIso, string imageName)
        {
            if (IsLiveSystemDrive(sourcePath))
            {
                AppendLog("[2/4] Live running Windows drive detected (" + sourcePath + "). Using VSS snapshot to avoid file-in-use errors...");
                return CaptureViaVssSnapshot(sourcePath, wimPath, workDir, outputIso, imageName);
            }

            AppendLog(string.Format("[2/4] Fast capturing {0} -> {1} (/Compress:fast)...", sourcePath, wimPath));
            int captureCode = RunDismCapture(sourcePath, wimPath, imageName, null);
            ThrowIfCancelled();

            if (captureCode == 32 && IsDriveRoot(sourcePath))
            {
                AppendLog("[!] Error 32 (file in use by another process). Retrying via Volume Shadow Copy (VSS)...");
                SafeDeleteFile(wimPath);
                return CaptureViaVssSnapshot(sourcePath, wimPath, workDir, outputIso, imageName);
            }

            return captureCode;
        }

        private int RunDismCapture(string captureDir, string wimPath, string imageName, string configFile)
        {
            StringBuilder args = new StringBuilder();
            args.Append("/Capture-Image ");
            args.Append(FormatDismFlag("/ImageFile", wimPath)).Append(' ');
            args.Append(FormatDismFlag("/CaptureDir", captureDir)).Append(' ');
            args.Append(FormatDismFlag("/Name", imageName)).Append(' ');
            args.Append(FormatDismFlag("/Description", imageName)).Append(' ');
            if (!string.IsNullOrEmpty(configFile))
            {
                args.Append(FormatDismFlag("/ConfigFile", configFile)).Append(' ');
            }
            args.Append("/Compress:fast /CheckIntegrity");
            return RunProcessStreaming("dism.exe", args.ToString(), true, "Step 2/4: Capturing image");
        }

        private int CaptureViaVssSnapshot(string sourceDriveRoot, string wimPath, string workDir, string outputIso, string imageName)
        {
            string shadowId = null;
            string mappedDrive = null;
            string rawNtDevice = null;
            string vssSymlinkDir = null;
            string wimConfigPath = Path.Combine(Path.GetTempPath(), "priexo_wimscript_" + Guid.NewGuid().ToString("N") + ".ini");

            try
            {
                AppendLog("Creating Volume Shadow Copy for " + sourceDriveRoot + " ...");
                string escapedVol = sourceDriveRoot.Replace("'", "''");
                string createCmd = string.Format(
                    "$r = Invoke-CimMethod -ClassName Win32_ShadowCopy -MethodName Create -Arguments @{{ Volume = '{0}'; Context = 'ClientAccessible' }}; " +
                    "if ($r.ReturnValue -ne 0) {{ throw ('Win32_ShadowCopy.Create failed with code ' + $r.ReturnValue) }}; " +
                    "$s = Get-CimInstance Win32_ShadowCopy -Filter \"ID='$($r.ShadowID)'\"; " +
                    "Write-Output ($r.ShadowID + '|' + $s.DeviceObject)",
                    escapedVol);

                string vssOut = RunPowerShellCapture(createCmd).Trim();
                string[] parts = vssOut.Split(new char[] { '|' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2)
                {
                    throw new Exception("Failed to create VSS snapshot for " + sourceDriveRoot + ". Output: " + vssOut);
                }

                shadowId = parts[0].Trim();
                string deviceObject = parts[1].Trim().TrimEnd('\\');
                AppendLog("VSS snapshot created: " + shadowId + " (" + deviceObject + ")");

                // Strip \\?\GLOBALROOT prefix for DefineDosDevice(DDD_RAW_TARGET_PATH)
                string captureTargetDir = null;
                string ntPath = deviceObject;
                if (ntPath.StartsWith(@"\\?\GLOBALROOT", StringComparison.OrdinalIgnoreCase))
                {
                    ntPath = ntPath.Substring(@"\\?\GLOBALROOT".Length);
                }

                string freeDrive = FindFreeDriveLetter();
                if (!string.IsNullOrEmpty(freeDrive))
                {
                    string devName = freeDrive + ":";
                    if (NativeMethods.DefineDosDevice(NativeMethods.DDD_RAW_TARGET_PATH, devName, ntPath) && Directory.Exists(devName + "\\"))
                    {
                        mappedDrive = devName;
                        rawNtDevice = ntPath;
                        captureTargetDir = devName + "\\";
                        AppendLog("Mounted VSS snapshot as temporary drive " + captureTargetDir);
                    }
                    else
                    {
                        NativeMethods.DefineDosDevice(
                            NativeMethods.DDD_REMOVE_DEFINITION | NativeMethods.DDD_RAW_TARGET_PATH | NativeMethods.DDD_EXACT_MATCH_ON_REMOVE,
                            devName,
                            ntPath);
                    }
                }

                // Fallback to mklink /d if DefineDosDevice did not expose a readable drive letter
                if (string.IsNullOrEmpty(captureTargetDir))
                {
                    string parentDir = Path.GetDirectoryName(workDir.TrimEnd('\\'));
                    if (string.IsNullOrEmpty(parentDir)) parentDir = Path.GetTempPath();
                    vssSymlinkDir = Path.Combine(parentDir, "WinISO_VssMount_" + Process.GetCurrentProcess().Id);
                    if (Directory.Exists(vssSymlinkDir))
                    {
                        Directory.Delete(vssSymlinkDir, false);
                    }
                    string mkArgs = string.Format("/c mklink /d \"{0}\" \"{1}\\\"", vssSymlinkDir, deviceObject);
                    int mkCode = RunProcessStreaming("cmd.exe", mkArgs, false);
                    if (mkCode != 0 || !Directory.Exists(vssSymlinkDir))
                    {
                        throw new Exception("Failed to mount VSS snapshot via drive letter or mklink.");
                    }
                    captureTargetDir = vssSymlinkDir + "\\";
                    AppendLog("Mounted VSS snapshot via directory link " + captureTargetDir);
                }

                WriteWimScriptExclusions(wimConfigPath, sourceDriveRoot, workDir, outputIso, vssSymlinkDir);
                AppendLog(string.Format("[2/4] Fast capturing VSS snapshot {0} -> {1} (/Compress:fast)...", captureTargetDir, wimPath));
                return RunDismCapture(captureTargetDir, wimPath, imageName, wimConfigPath);
            }
            finally
            {
                SafeDeleteFile(wimConfigPath);

                if (!string.IsNullOrEmpty(mappedDrive) && !string.IsNullOrEmpty(rawNtDevice))
                {
                    AppendLog("Unmounting temporary VSS drive " + mappedDrive + " ...");
                    NativeMethods.DefineDosDevice(
                        NativeMethods.DDD_REMOVE_DEFINITION | NativeMethods.DDD_RAW_TARGET_PATH | NativeMethods.DDD_EXACT_MATCH_ON_REMOVE,
                        mappedDrive,
                        rawNtDevice);
                }

                if (!string.IsNullOrEmpty(vssSymlinkDir) && Directory.Exists(vssSymlinkDir))
                {
                    try
                    {
                        Directory.Delete(vssSymlinkDir, false);
                    }
                    catch
                    {
                    }
                }

                if (!string.IsNullOrEmpty(shadowId))
                {
                    AppendLog("Deleting temporary VSS snapshot " + shadowId + " ...");
                    string escapedId = shadowId.Replace("'", "''");
                    RunPowerShellCapture(string.Format("Get-CimInstance Win32_ShadowCopy -Filter \"ID='{0}'\" | Remove-CimInstance -ErrorAction SilentlyContinue", escapedId));
                }
            }
        }

        private static string FindFreeDriveLetter()
        {
            HashSet<char> used = new HashSet<char>();
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                if (!string.IsNullOrEmpty(d.Name))
                {
                    used.Add(char.ToUpperInvariant(d.Name[0]));
                }
            }
            for (char c = 'Z'; c >= 'F'; c--)
            {
                if (!used.Contains(c))
                {
                    return c.ToString();
                }
            }
            return null;
        }

        private static void WriteWimScriptExclusions(string configPath, string sourceRoot, string workDir, string outputIso, string vssSymlinkDir)
        {
            List<string> lines = new List<string>
            {
                "[ExclusionList]",
                @"\$ntfs.log",
                @"\hiberfil.sys",
                @"\pagefile.sys",
                @"\swapfile.sys",
                @"\System Volume Information",
                @"\$Recycle.Bin",
                @"\RECYCLER",
                @"\Windows\CSC",
                @"\DumpStack.log.tmp",
                @"\$WINDOWS.~BT",
                @"\$Windows.~WS"
            };

            AddRelativeExclusionIfInsideSource(lines, sourceRoot, workDir);
            AddRelativeExclusionIfInsideSource(lines, sourceRoot, outputIso);
            AddRelativeExclusionIfInsideSource(lines, sourceRoot, vssSymlinkDir);

            lines.Add(string.Empty);
            lines.Add("[CompressionExclusionList]");
            lines.Add("*.mp3");
            lines.Add("*.zip");
            lines.Add("*.cab");
            lines.Add(@"\WINDOWS\inf\*.pnf");

            File.WriteAllLines(configPath, lines.ToArray(), new UTF8Encoding(false));
        }

        private static void AddRelativeExclusionIfInsideSource(List<string> lines, string sourceRoot, string targetPath)
        {
            if (string.IsNullOrEmpty(targetPath)) return;
            try
            {
                string fullSrc = Path.GetFullPath(sourceRoot).TrimEnd('\\') + "\\";
                string fullTgt = Path.GetFullPath(targetPath).TrimEnd('\\');
                if (fullTgt.StartsWith(fullSrc, StringComparison.OrdinalIgnoreCase))
                {
                    string rel = "\\" + fullTgt.Substring(fullSrc.Length);
                    if (!lines.Contains(rel))
                    {
                        lines.Add(rel);
                    }
                }
            }
            catch
            {
            }
        }

        private static bool IsDriveRoot(string path)
        {
            string t = (path ?? string.Empty).Trim();
            return t.Length == 3 && t[1] == ':' && t[2] == '\\';
        }

        private static bool IsLiveSystemDrive(string path)
        {
            if (!IsDriveRoot(path)) return false;
            string sysRoot = Path.GetPathRoot(Environment.SystemDirectory);
            return string.Equals(path.Trim(), sysRoot, StringComparison.OrdinalIgnoreCase);
        }

        private void CopyBaseIsoFiles(string baseIso, string workDir)
        {
            string escapedIso = baseIso.Replace("'", "''");
            string mountCmd = string.Format(
                "$m = Mount-DiskImage -ImagePath '{0}' -PassThru; " +
                "for ($i=0; $i -lt 15; $i++) {{ $v = $m | Get-Volume -ErrorAction SilentlyContinue; if ($v -and $v.DriveLetter) {{ Write-Output $v.DriveLetter; exit 0 }}; Start-Sleep -Seconds 1 }}; " +
                "exit 1",
                escapedIso);

            string letterOutput = RunPowerShellCapture(mountCmd).Trim();
            if (string.IsNullOrEmpty(letterOutput))
            {
                throw new Exception("Failed to mount Base ISO and obtain drive letter.");
            }
            string isoRoot = letterOutput.Substring(0, 1) + ":\\";
            AppendLog("Mounted Base ISO at " + isoRoot);

            try
            {
                string roboArgs = string.Format("{0} {1} /E /R:1 /W:1 /XF install.wim install.esd /NFL /NDL /NP", QuoteDirArg(isoRoot), QuoteDirArg(workDir));
                int roboCode = RunProcessStreaming("robocopy.exe", roboArgs, false);
                if (roboCode >= 8)
                {
                    throw new Exception("robocopy failed with exit code " + roboCode);
                }
            }
            finally
            {
                AppendLog("Dismounting Base ISO...");
                RunPowerShellCapture(string.Format("Dismount-DiskImage -ImagePath '{0}' | Out-Null", escapedIso));
            }
        }

        private string RunPowerShellCapture(string script)
        {
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            ProcessStartInfo psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = "-NoProfile -EncodedCommand " + encoded,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using (Process p = Process.Start(psi))
            {
                string stdout = p.StandardOutput.ReadToEnd();
                string stderr = p.StandardError.ReadToEnd();
                p.WaitForExit();
                if (p.ExitCode != 0 && !string.IsNullOrEmpty(stderr))
                {
                    AppendLog("[PowerShell] " + stderr.Trim());
                }
                return stdout;
            }
        }

        private int RunProcessStreaming(string fileName, string arguments, bool parsePercent, string statusPrefix = null)
        {
            ProcessStartInfo psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using (Process proc = new Process())
            {
                proc.StartInfo = psi;
                proc.Start();

                lock (_procLock)
                {
                    _activeProcess = proc;
                }

                try
                {
                    Thread errThread = new Thread(() =>
                    {
                        try
                        {
                            string line;
                            while ((line = proc.StandardError.ReadLine()) != null)
                            {
                                if (!string.IsNullOrWhiteSpace(line))
                                {
                                    AppendLog("[ERR] " + line);
                                }
                            }
                        }
                        catch
                        {
                        }
                    });
                    errThread.IsBackground = true;
                    errThread.Start();

                    ReadStreamWithCrSupport(proc.StandardOutput, parsePercent, statusPrefix);

                    proc.WaitForExit();
                    errThread.Join(2000);
                    return proc.ExitCode;
                }
                finally
                {
                    lock (_procLock)
                    {
                        _activeProcess = null;
                    }
                }
            }
        }

        private void ReadStreamWithCrSupport(StreamReader reader, bool parsePercent, string statusPrefix)
        {
            StringBuilder buf = new StringBuilder();
            char[] chunk = new char[256];
            int lastLoggedBucket = -1;

            int read;
            while ((read = reader.Read(chunk, 0, chunk.Length)) > 0)
            {
                for (int i = 0; i < read; i++)
                {
                    char c = chunk[i];
                    if (c == '\r' || c == '\n')
                    {
                        string text = buf.ToString().Trim();
                        buf.Length = 0;
                        if (text.Length == 0) continue;

                        if (parsePercent)
                        {
                            Match m = PercentRegex.Match(text);
                            if (m.Success)
                            {
                                double pct;
                                if (double.TryParse(m.Groups[1].Value, out pct))
                                {
                                    int intPct = Math.Max(0, Math.Min(100, (int)Math.Round(pct)));
                                    if (!string.IsNullOrEmpty(statusPrefix))
                                    {
                                        SetStatus(string.Format("{0} ({1:F1}%)...", statusPrefix, pct), false, intPct);
                                    }
                                    int bucket = intPct / 5;
                                    if (c == '\r' && bucket == lastLoggedBucket && intPct < 100)
                                    {
                                        continue;
                                    }
                                    lastLoggedBucket = bucket;
                                }
                            }
                        }
                        AppendLog(text);
                    }
                    else
                    {
                        buf.Append(c);
                    }
                }
            }

            string remaining = buf.ToString().Trim();
            if (remaining.Length > 0)
            {
                AppendLog(remaining);
            }
        }

        private void ThrowIfCancelled()
        {
            if (_cancelRequested)
            {
                throw new OperationCanceledException();
            }
        }

        private static void SafeDeleteFile(string path)
        {
            if (File.Exists(path))
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
        }

        private void SafeDeleteDirectory(string dirPath)
        {
            if (!Directory.Exists(dirPath)) return;
            ClearReadOnlyRecursive(dirPath);
            try
            {
                Directory.Delete(dirPath, true);
            }
            catch
            {
                // Fallback for stubborn Windows attributes/locks copied from ISO
                RunProcessStreaming("cmd.exe", string.Format("/c attrib -R -S -H {0} /S /D & rd /s /q {1}", QuoteDirArg(Path.Combine(dirPath, "*")), QuoteDirArg(dirPath)), false);
                if (Directory.Exists(dirPath))
                {
                    Directory.Delete(dirPath, true);
                }
            }
        }

        private static void ClearReadOnlyRecursive(string dirPath)
        {
            if (!Directory.Exists(dirPath)) return;
            FileAttributes mask = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System;

            foreach (string entry in Directory.GetFileSystemEntries(dirPath, "*", SearchOption.AllDirectories))
            {
                try
                {
                    FileAttributes attrs = File.GetAttributes(entry);
                    if ((attrs & mask) != 0)
                    {
                        File.SetAttributes(entry, attrs & ~mask);
                    }
                }
                catch
                {
                }
            }

            try
            {
                FileAttributes rootAttrs = File.GetAttributes(dirPath);
                if ((rootAttrs & mask) != 0)
                {
                    File.SetAttributes(dirPath, rootAttrs & ~mask);
                }
            }
            catch
            {
            }
        }

        private void SetUiBusy(bool busy)
        {
            _isBuilding = busy;
            _btnBuild.Enabled = !busy;
            _btnCancel.Enabled = busy;
            _cmbSource.Enabled = !busy;
            _btnRefreshDrives.Enabled = !busy;
            _btnBrowseSource.Enabled = !busy;
            _txtBaseIso.Enabled = !busy;
            _btnBrowseBaseIso.Enabled = !busy;
            _txtOutputIso.Enabled = !busy;
            _btnBrowseOutputIso.Enabled = !busy;
            _txtWorkDir.Enabled = !busy;
            _btnBrowseWorkDir.Enabled = !busy;
            _txtImageName.Enabled = !busy;
            _chkReuseWork.Enabled = !busy;
            _chkDeleteWork.Enabled = !busy;
            _chkShutdown.Enabled = !busy;
            _btnInstallAdk.Enabled = !busy;
        }

        private void SetStatus(string text, bool marquee, int value)
        {
            if (InvokeRequired)
            {
                BeginInvoke((Action)(() => SetStatus(text, marquee, value)));
                return;
            }
            _lblProgressStatus.Text = text;
            _progressBar.Style = marquee ? ProgressBarStyle.Marquee : ProgressBarStyle.Blocks;
            if (!marquee)
            {
                _progressBar.Value = Math.Max(0, Math.Min(100, value));
            }
        }

        private void AppendLog(string message)
        {
            if (InvokeRequired)
            {
                BeginInvoke((Action)(() => AppendLog(message)));
                return;
            }
            string line = string.Format("[{0:HH:mm:ss}] {1}{2}", DateTime.Now, message, Environment.NewLine);
            _txtLog.AppendText(line);
        }

        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }
}
