using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Windows.Forms;

[assembly: AssemblyTitle("Wisp 1.2 Beta Setup")]
[assembly: AssemblyDescription("Custom Wisp 1.2 Beta installer with embedded OTA payload")]
[assembly: AssemblyCompany("Wisp")]
[assembly: AssemblyProduct("Wisp")]
[assembly: AssemblyVersion("1.2.1.0")]
[assembly: AssemblyFileVersion("1.2.1.0")]
[assembly: AssemblyInformationalVersion("1.2.1-beta.1")]

namespace Wisp.Installer
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            bool silent = HasArg(args, "/VERYSILENT") || HasArg(args, "/SILENT");
            string installDir = GetArgValue(args, "/DIR=") ?? Installer.DefaultInstallDir;

            if (silent)
            {
                try
                {
                    Installer.Install(installDir, true, null);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message, "Wisp Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    Environment.Exit(1);
                }
                return;
            }

            Application.Run(new SetupForm(installDir));
        }

        private static bool HasArg(string[] args, string name)
        {
            foreach (string arg in args)
                if (string.Equals(arg, name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static string GetArgValue(string[] args, string prefix)
        {
            foreach (string arg in args)
                if (arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return arg.Substring(prefix.Length).Trim('"');
            return null;
        }
    }

    internal static class Installer
    {
        private const string PayloadResource = "WispInstaller_payload.zip";

        public static string DefaultInstallDir
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Programs", "Wisp");
            }
        }

        public static void Install(string installDir, bool createShortcut, Action<string> progress)
        {
            if (string.IsNullOrWhiteSpace(installDir))
                throw new InvalidOperationException("Install folder is empty.");

            Report(progress, "Checking running applications...");
            foreach (string name in new[] { "Wisp", "GoPing" })
            {
                if (Process.GetProcessesByName(name).Length > 0)
                    throw new InvalidOperationException("Close Wisp or GoPing before running Setup.");
            }

            string tempRoot = Path.Combine(Path.GetTempPath(), "WispSetup-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            try
            {
                Report(progress, "Extracting embedded release...");
                string zipPath = Path.Combine(tempRoot, "payload.zip");
                using (Stream resource = Assembly.GetExecutingAssembly().GetManifestResourceStream(PayloadResource))
                {
                    if (resource == null) throw new InvalidOperationException("Embedded release payload is missing.");
                    using (FileStream file = File.Create(zipPath)) resource.CopyTo(file);
                }

                string payloadDir = Path.Combine(tempRoot, "payload");
                Directory.CreateDirectory(payloadDir);
                ZipFile.ExtractToDirectory(zipPath, payloadDir);

                string sourceDir = FindPayloadRoot(payloadDir);
                Report(progress, "Installing files to " + installDir);
                Directory.CreateDirectory(installDir);
                CopyDirectory(sourceDir, installDir);

                if (createShortcut)
                {
                    Report(progress, "Creating Start Menu shortcut...");
                    CreateStartMenuShortcut(installDir);
                }

                Report(progress, "Installation complete.");
            }
            finally
            {
                try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); }
                catch { }
            }
        }

        private static string FindPayloadRoot(string payloadDir)
        {
            foreach (string file in Directory.GetFiles(payloadDir, "Wisp.exe", SearchOption.AllDirectories))
                return Path.GetDirectoryName(file);
            throw new InvalidOperationException("Wisp.exe was not found in the release archive.");
        }

        private static void CopyDirectory(string source, string target)
        {
            Directory.CreateDirectory(target);
            foreach (string file in Directory.GetFiles(source))
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true);
            foreach (string dir in Directory.GetDirectories(source))
                CopyDirectory(dir, Path.Combine(target, Path.GetFileName(dir)));
        }

        private static void CreateStartMenuShortcut(string installDir)
        {
            string target = Path.Combine(installDir, "Wisp.exe");
            string folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Wisp");
            Directory.CreateDirectory(folder);
            string link = Path.Combine(folder, "Wisp.lnk");

            try
            {
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                dynamic shell = Activator.CreateInstance(shellType);
                dynamic shortcut = shell.CreateShortcut(link);
                shortcut.TargetPath = target;
                shortcut.WorkingDirectory = installDir;
                shortcut.IconLocation = target;
                shortcut.Description = "Wisp 1.2 Beta";
                shortcut.Save();
            }
            catch
            {
                // The application is installed even if shortcut creation is unavailable.
            }
        }

        private static void Report(Action<string> progress, string message)
        {
            if (progress != null) progress(message);
        }
    }

    internal sealed class SetupForm : Form
    {
        private readonly TextBox _path;
        private readonly CheckBox _shortcut;
        private readonly Label _status;
        private readonly Button _install;

        public SetupForm(string installDir)
        {
            Text = "Wisp 1.2 Beta Setup";
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ClientSize = new Size(540, 250);

            Label title = new Label
            {
                Text = "Wisp 1.2 Beta (1.2.1-beta.1)",
                Font = new Font("Segoe UI", 14F, FontStyle.Bold),
                AutoSize = true,
                Location = new Point(20, 18)
            };
            Label note = new Label
            {
                Text = "Installs for your user account. Your chats and settings are kept.",
                AutoSize = true,
                Location = new Point(22, 62)
            };
            Label pathLabel = new Label { Text = "Install folder:", AutoSize = true, Location = new Point(22, 102) };
            _path = new TextBox { Left = 22, Top = 124, Width = 410 };
            _path.Text = installDir;
            Button browse = new Button { Text = "Browse...", Left = 442, Top = 122, Width = 76 };
            browse.Click += delegate
            {
                using (FolderBrowserDialog dialog = new FolderBrowserDialog())
                {
                    dialog.SelectedPath = _path.Text;
                    if (dialog.ShowDialog(this) == DialogResult.OK) _path.Text = dialog.SelectedPath;
                }
            };
            _shortcut = new CheckBox { Text = "Create Start Menu shortcut", Left = 22, Top = 158, Width = 240, Checked = true };
            _status = new Label { Left = 22, Top = 190, Width = 496, Height = 20, ForeColor = Color.DarkSlateGray };
            _install = new Button { Text = "Install", Left = 442, Top = 202, Width = 76, Height = 30 };
            _install.Click += InstallClicked;
            Button cancel = new Button { Text = "Cancel", Left = 356, Top = 202, Width = 76, Height = 30, DialogResult = DialogResult.Cancel };

            Controls.Add(title);
            Controls.Add(note);
            Controls.Add(pathLabel);
            Controls.Add(_path);
            Controls.Add(browse);
            Controls.Add(_shortcut);
            Controls.Add(_status);
            Controls.Add(_install);
            Controls.Add(cancel);
            AcceptButton = _install;
            CancelButton = cancel;
        }

        private void InstallClicked(object sender, EventArgs e)
        {
            _install.Enabled = false;
            try
            {
                Installer.Install(_path.Text, _shortcut.Checked, delegate(string message)
                {
                    _status.Text = message;
                    Application.DoEvents();
                });
                DialogResult = DialogResult.OK;
                if (MessageBox.Show(this, "Wisp 1.2 Beta is installed. Launch it now?", "Wisp Setup",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                {
                    Process.Start(Path.Combine(_path.Text, "Wisp.exe"));
                }
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Wisp Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
                _install.Enabled = true;
            }
        }
    }
}
