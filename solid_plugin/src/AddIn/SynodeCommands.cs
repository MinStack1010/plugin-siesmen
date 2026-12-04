using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using SynodeExporter.Synode;
using SEF = global::SolidEdge.Framework.Interop;

namespace SynodeExporter.AddIn
{
    /// <summary>Synode login state shown by the Login/Logout ribbon button.</summary>
    internal enum SynodeAuthState
    {
        LoggedOut,
        LoggingIn,
        LoggedIn
    }

    /// <summary>
    /// "Login to Synode" and "Upload to Synode" commands (port of the Fusion add-in's synode_commands.py).
    /// Network work runs on a background thread behind a modal <see cref="ProgressForm"/> so Solid Edge stays responsive.
    /// </summary>
    internal static class SynodeCommands
    {
        private const string Title = "Synode";
        private const string FallbackFileName = "solidedge-export";

        private static SynodeClient _client;
        private static bool _loggingIn;
        private static bool _stateKnown;
        private static SynodeAuthState _state = SynodeAuthState.LoggedOut;

        /// <summary>Raised on the UI thread after a login, logout or upload that may have changed <see cref="AuthState"/>.</summary>
        public static event Action AuthStateChanged;

        /// <summary>
        /// Current login state (cached: Solid Edge asks for it on every UI update, and the session lock may be held by
        /// a background token refresh). A saved session counts as logged in while its access token is valid or a refresh
        /// token exists (the token is refreshed on the next request; a rejected refresh clears the session).
        /// The session is read from disk once, so the state survives a Solid Edge restart.
        /// </summary>
        public static SynodeAuthState AuthState
        {
            get
            {
                if (!_stateKnown)
                {
                    RefreshAuthState();
                }
                return _state;
            }
        }

        /// <summary>Re-reads the login state; call it only on the UI thread while no Synode work is running.</summary>
        private static void RefreshAuthState()
        {
            _stateKnown = true;
            if (_loggingIn)
            {
                _state = SynodeAuthState.LoggingIn;
                return;
            }
            try
            {
                _state = GetClient().IsLoggedIn ? SynodeAuthState.LoggedIn : SynodeAuthState.LoggedOut;
            }
            catch (Exception ex)
            {
                Logger.Warn("Could not read the Synode session: " + ex.Message);
                _state = SynodeAuthState.LoggedOut;
            }
        }

        private static void NotifyAuthStateChanged()
        {
            RefreshAuthState();
            Action handler = AuthStateChanged;
            if (handler == null)
            {
                return;
            }
            try
            {
                handler();
            }
            catch (Exception ex)
            {
                Logger.Error("Updating the Synode login button failed", ex);
            }
        }

        // ------------------------------------------------------------- login
        public static void Login(SEF.Application app)
        {
            IWin32Window owner = Win32Window.FromApplication(app);
            try
            {
                SynodeClient client = GetClient();
                if (client.IsLoggedIn)
                {
                    string text = "You are logged in to Synode as " + client.UserLabel + "."
                        + WorkspaceLine(client) + "\nSynode: " + client.WebUrl + "\n\nLog out?";
                    if (Ask(owner, text, MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                    {
                        client.Logout();
                        Logger.Info("Logged out of Synode.");
                        NotifyAuthStateChanged();
                        Show(owner, "You are logged out of Synode.", MessageBoxIcon.Information);
                    }
                    return;
                }
                if (DoLogin(owner, client))
                {
                    Show(owner, "Logged in to Synode as " + client.UserLabel + "." + WorkspaceLine(client) + StorageNote(client),
                        MessageBoxIcon.Information);
                }
            }
            catch (Exception ex)
            {
                Report(owner, "Synode login", ex);
            }
        }

        /// <summary>Opens the consent page in the browser and waits for the loopback callback. False when cancelled.</summary>
        private static bool DoLogin(IWin32Window owner, SynodeClient client)
        {
            _loggingIn = true;
            NotifyAuthStateChanged();
            try
            {
                return RunLogin(owner, client);
            }
            finally
            {
                _loggingIn = false;
                NotifyAuthStateChanged();
            }
        }

        private static bool RunLogin(IWin32Window owner, SynodeClient client)
        {
            ProgressForm.Run(owner, Title, "Connecting to Synode at " + client.WebUrl + "...",
                (progress, cancel) => client.CheckServer(cancel));

            using (OAuthLogin flow = client.StartLogin())
            {
                if (!OpenBrowser(flow.AuthorizeUrl))
                {
                    Show(owner, "The web browser could not be opened. Open this address to log in to Synode:\n\n" + flow.AuthorizeUrl,
                        MessageBoxIcon.Warning);
                }
                try
                {
                    ProgressForm.Run(owner, Title,
                        "Log in to Synode in your web browser and allow access for Solid Edge.\n\nWaiting for the browser...",
                        (progress, cancel) => client.CompleteLogin(flow, cancel));
                }
                catch (OperationCanceledException)
                {
                    Logger.Info("Synode login cancelled.");
                    return false;
                }
            }
            return true;
        }

        // ------------------------------------------------------------ upload
        /// <summary>
        /// Upload to Synode: log in if needed, show the Upload 3D Model dialog, then - only after the user confirms -
        /// export the active document with the chosen quality and upload it with the chosen names, behind one
        /// progress dialog. Cancel in the settings dialog exports and uploads nothing.
        /// </summary>
        public static void Upload(SEF.Application app)
        {
            IWin32Window owner = Win32Window.FromApplication(app);
            string glbPath = null;
            try
            {
                SynodeClient client = GetClient();
                string documentName = SolidEdgeGeometryExtractor.ActiveDocumentName(app);

                if (!client.IsLoggedIn)
                {
                    if (Ask(owner, "Log in to Synode to upload?\n\nYour web browser will open the Synode login page.",
                            MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK
                        || !DoLogin(owner, client))
                    {
                        return;
                    }
                }

                UploadSettings settings = AskUploadSettings(owner, client, documentName);
                if (settings == null)
                {
                    Logger.Info("Upload to Synode cancelled in the Upload 3D Model dialog.");
                    return;
                }
                Logger.Info("Upload settings: name \"" + settings.ModelName + "\", file \"" + settings.FileName + "\", quality "
                    + settings.Quality.Label + ", workspace " + (client.WorkspaceLabel.Length > 0 ? client.WorkspaceLabel : "-") + ".");

                ExportResult export = null;
                SynodeUploadResult result;
                try
                {
                    result = RunExportAndUpload(app, owner, client, settings, path => glbPath = path, value => export = value);
                }
                catch (AuthException ex)
                {
                    Logger.Warn("Synode upload needs a new login: " + ex.Message);
                    if (Ask(owner, ex.Message + "\n\nLog in again and retry the upload?",
                            MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes
                        || !DoLogin(owner, client))
                    {
                        return;
                    }
                    result = RunExportAndUpload(app, owner, client, settings, path => glbPath = path, value => export = value);
                }

                Logger.Info("Uploaded to Synode: asset " + result.AssetId + " (" + result.Size + " bytes).");
                string message = "Uploaded \"" + result.Name + "\" to the Synode Asset Library." + WorkspaceLine(client)
                    + "\nSize: " + FormatSize(result.Size);
                if (export != null && export.HasWarnings)
                {
                    message += "\n\n" + export.Warning;
                }
                if (string.IsNullOrEmpty(result.AssetLibraryUrl))
                {
                    Show(owner, message, MessageBoxIcon.Information);
                }
                else if (Ask(owner, message + "\n\nOpen the Asset Library in your web browser?",
                             MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes
                         && !OpenBrowser(result.AssetLibraryUrl))
                {
                    Show(owner, "The web browser could not be opened:\n" + result.AssetLibraryUrl, MessageBoxIcon.Warning);
                }
            }
            catch (OperationCanceledException)
            {
                Logger.Info("Synode upload cancelled.");
                Show(owner, "Upload cancelled.", MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                Report(owner, "Upload to Synode", ex);
            }
            finally
            {
                DeleteQuietly(glbPath);
                // A rejected token refresh during the upload clears the session.
                NotifyAuthStateChanged();
            }
        }

        /// <summary>Values confirmed in the Upload 3D Model dialog.</summary>
        private sealed class UploadSettings
        {
            public string ModelName;
            public string FileName;
            public ExportQuality Quality;
        }

        /// <summary>Shows the Upload 3D Model dialog; "Change..." logs in again to pick another workspace. Null = cancelled.</summary>
        private static UploadSettings AskUploadSettings(IWin32Window owner, SynodeClient client, string documentName)
        {
            string modelName = AssetName(documentName);
            string fileName = SafeFileName(documentName) + ".glb";
            int quality = ExportQuality.DefaultIndex;
            while (true)
            {
                using (var form = new UploadSettingsForm(client.UserLabel, client.WorkspaceLabel, modelName, fileName, quality))
                {
                    DialogResult answer = owner != null ? form.ShowDialog(owner) : form.ShowDialog();
                    modelName = form.ModelName;
                    fileName = form.FileName;
                    quality = form.QualityIndex;
                    if (answer == DialogResult.OK)
                    {
                        return new UploadSettings { ModelName = modelName, FileName = fileName, Quality = form.Quality };
                    }
                    if (answer != UploadSettingsForm.ChangeWorkspaceResult)
                    {
                        return null;
                    }
                }
                // The workspace is chosen on the Synode consent page: log out and log in again.
                Logger.Info("Changing the Synode workspace: logging in again.");
                client.Logout();
                NotifyAuthStateChanged();
                if (!DoLogin(owner, client))
                {
                    return null;
                }
            }
        }

        /// <summary>Exports (Solid Edge thread) and uploads (worker thread) behind one progress dialog.</summary>
        private static SynodeUploadResult RunExportAndUpload(SEF.Application app, IWin32Window owner, SynodeClient client,
            UploadSettings settings, Action<string> setPath, Action<ExportResult> setExport)
        {
            ExportResult export = null;
            return ProgressForm.RunStaged(owner, Title, "Preparing 3D model...", "Upload completed successfully.",
                (progress, cancel) =>
                {
                    progress(-1, "Preparing 3D model...");
                    export = ExportGlbCommand.ExportActiveDocument(app, name =>
                        {
                            string path = TempGlbPath(settings.FileName);
                            setPath(path);
                            return path;
                        }, settings.Quality.RelativeChordTolerance, text => progress(-1, text));
                    setExport(export);
                    if (export.HasWarnings)
                    {
                        Logger.Warn("Upload to Synode: " + export.Warning);
                    }
                    SynodeClient.CheckGlbFile(export.Path);
                },
                (progress, cancel) => client.UploadGlb(export.Path, settings.ModelName, progress, cancel));
        }

        // ----------------------------------------------------------- helpers
        /// <summary>Settings are re-read on every command; the client (and its session cache) is kept while they do not change.</summary>
        private static SynodeClient GetClient()
        {
            SynodeSettings settings = SynodeSettings.Load();
            if (_client == null || _client.Settings.Key != settings.Key)
            {
                _client = new SynodeClient(settings);
            }
            return _client;
        }

        /// <summary>%TEMP%\SynodeExporter\SolidEdge\uploads\&lt;document name&gt;.glb</summary>
        internal static string TempGlbPath(string documentName)
        {
            string folder = Path.Combine(Path.GetTempPath(), "SynodeExporter", "SolidEdge", "uploads");
            Directory.CreateDirectory(folder);
            return Path.Combine(folder, SafeFileName(documentName) + ".glb");
        }

        internal static string SafeFileName(string documentName)
        {
            string name = WithoutExtension(documentName);
            foreach (char c in Path.GetInvalidFileNameChars())
            {
                name = name.Replace(c, '_');
            }
            name = name.Trim().TrimEnd('.');
            string upper = name.ToUpperInvariant();
            bool reserved = upper == "CON" || upper == "PRN" || upper == "AUX" || upper == "NUL"
                || ((upper.StartsWith("COM") || upper.StartsWith("LPT")) && upper.Length == 4 && char.IsDigit(upper[3]));
            if (name.Length == 0 || reserved)
            {
                return FallbackFileName;
            }
            return name.Length > 100 ? name.Substring(0, 100) : name;
        }

        internal static string AssetName(string documentName)
        {
            string name = SynodeClient.CleanAssetName(WithoutExtension(documentName));
            return string.IsNullOrEmpty(name) ? FallbackFileName : name;
        }

        private static string WithoutExtension(string documentName)
        {
            string name = (documentName ?? string.Empty).Trim();
            string extension = Path.GetExtension(name.IndexOfAny(Path.GetInvalidPathChars()) >= 0 ? string.Empty : name);
            if (!string.IsNullOrEmpty(extension) && extension.Length <= 5)
            {
                name = name.Substring(0, name.Length - extension.Length);
            }
            return name;
        }

        private static string WorkspaceLine(SynodeClient client)
        {
            string workspace = client.WorkspaceLabel;
            return string.IsNullOrEmpty(workspace) ? string.Empty : "\nWorkspace: " + workspace;
        }

        private static string StorageNote(SynodeClient client)
        {
            return string.IsNullOrEmpty(client.StorageWarning) ? string.Empty : "\n\n" + client.StorageWarning;
        }

        private static string FormatSize(long bytes)
        {
            if (bytes >= 1024 * 1024)
            {
                return (bytes / (1024.0 * 1024.0)).ToString("0.0") + " MB";
            }
            return bytes >= 1024 ? (bytes / 1024.0).ToString("0.0") + " KB" : bytes + " bytes";
        }

        private static bool OpenBrowser(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                return true;
            }
            catch (Exception ex)
            {
                Logger.Warn("Could not open the web browser: " + ex.Message);
                return false;
            }
        }

        private static void DeleteQuietly(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return;
            }
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception ex)
            {
                Logger.Warn("Could not delete the temporary GLB " + path + ": " + ex.Message);
            }
        }

        private static void Report(IWin32Window owner, string action, Exception ex)
        {
            if (ex is SynodeException)
            {
                Logger.Warn(action + " failed: " + ex.Message);
                Show(owner, ex.Message, MessageBoxIcon.Warning);
            }
            else
            {
                Logger.Error(action + " failed", ex);
                Show(owner, action + " failed: " + ex.Message, MessageBoxIcon.Stop);
            }
        }

        private static void Show(IWin32Window owner, string message, MessageBoxIcon icon)
        {
            Ask(owner, message, MessageBoxButtons.OK, icon);
        }

        private static DialogResult Ask(IWin32Window owner, string message, MessageBoxButtons buttons, MessageBoxIcon icon)
        {
            return owner != null
                ? MessageBox.Show(owner, message, Title, buttons, icon)
                : MessageBox.Show(message, Title, buttons, icon);
        }
    }
}
