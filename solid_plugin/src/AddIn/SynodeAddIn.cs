using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using SEC = global::SolidEdge.Constant.Interop;
using SEF = global::SolidEdge.Framework.Interop;

namespace SynodeExporter.AddIn
{
    /// <summary>
    /// Solid Edge COM add-in "Synode Exporter".
    ///
    /// Solid Edge creates this object through the CLSID registered in the registry (Implemented
    /// Category {26B1D2D1-2B03-11d2-B589-080036E8B802}), calls OnConnection when the add-in
    /// is enabled in the Add-In Manager, OnConnectToEnvironment for each registered
    /// environment (Part, Sheet Metal, Assembly) and OnDisconnection when it is disabled or Solid Edge exits.
    /// </summary>
    [ComVisible(true)]
    [Guid(SolidEdgeIds.AddInClsid)]
    [ProgId(SolidEdgeIds.AddInProgId)]
    [ClassInterface(ClassInterfaceType.None)]
    public sealed class SynodeAddIn : SEF.ISolidEdgeAddIn
    {
        /// <summary>Internal command IDs (also the image index in the ribbon bitmap strips).</summary>
        public const int ExportGlbCommandId = 1;
        public const int LoginCommandId = 2;
        public const int UploadCommandId = 3;

        /// <summary>Increment this value when the UI changes so that Solid Edge recreates the buttons (bFirstTime = true).</summary>
        // Solid Edge remembers the last value per add-in in %APPDATA%\Siemens\Solid Edge\Version NNN\Customization\PopupData.xml.
        public const int GuiVersion = 5;

        /// <summary>
        /// RT_BITMAP resource IDs in the DLL (scripts\New-IconResource.ps1): strips of exactly one square image per
        /// command, in command order (Solid Edge slices a strip by the number of commands). 101/102 show the Login
        /// image, 103/104 the Logout image; the strip is chosen from the login state when an environment connects.
        /// </summary>
        public const int BitmapMedium = 101;
        public const int BitmapLarge = 102;
        public const int BitmapMediumLoggedIn = 103;
        public const int BitmapLargeLoggedIn = 104;

        /// <summary>Single 32x32 Logout / Login images used for the runtime image swap (see LoginBitmap).</summary>
        public const int BitmapLogoutSingle = 105;
        public const int BitmapLoginSingle = 106;

        public const string CategoryName = "Synode";
        public const string CommandBarName = "Synode";
        public const string CommandCaption = "Export to GLB";
        public const string CommandTooltip = "Export the active part or assembly to a GLB (glTF 2.0) file";

        private sealed class CommandInfo
        {
            public CommandInfo(int id, string name, string caption, string tooltip)
            {
                Id = id;
                Name = name;
                Caption = caption;
                Tooltip = tooltip;
            }

            public int Id { get; private set; }
            public string Name { get; private set; }
            public string Caption { get; private set; }
            public string Tooltip { get; private set; }
        }

        private const string LogoutCaption = "Logout from Synode";
        private const string LogoutTooltip = "You are logged in to Synode. Show the current account and log out";
        private const string LoggingInCaption = "Logging in...";
        private const string LoggingInTooltip = "Waiting for the Synode login in your web browser";

        private static readonly CommandInfo[] Commands =
        {
            new CommandInfo(ExportGlbCommandId, "SynodeExporter_ExportGlb", CommandCaption, CommandTooltip),
            new CommandInfo(LoginCommandId, "SynodeExporter_Login", "Login to Synode",
                "Log in to Synode with your web browser"),
            new CommandInfo(UploadCommandId, "SynodeExporter_Upload", "Upload to Synode",
                "Upload the active part or assembly to the Synode Asset Library")
        };

        /// <summary>Caption of a command; the Login command follows the current Synode login state.</summary>
        private static string CaptionOf(CommandInfo command)
        {
            if (command.Id != LoginCommandId)
            {
                return command.Caption;
            }
            switch (SynodeCommands.AuthState)
            {
                case SynodeAuthState.LoggedIn:
                    return LogoutCaption;
                case SynodeAuthState.LoggingIn:
                    return LoggingInCaption;
                default:
                    return command.Caption;
            }
        }

        private static string TooltipOf(CommandInfo command)
        {
            if (command.Id != LoginCommandId)
            {
                return command.Tooltip;
            }
            switch (SynodeCommands.AuthState)
            {
                case SynodeAuthState.LoggedIn:
                    return LogoutTooltip;
                case SynodeAuthState.LoggingIn:
                    return LoggingInTooltip;
                default:
                    return command.Tooltip;
            }
        }

        /// <summary>Command string: "&lt;internal name&gt;\n&lt;caption&gt;\n&lt;tooltip&gt;\n&lt;description&gt;".</summary>
        private static string CommandStringOf(CommandInfo command)
        {
            string caption = CaptionOf(command);
            string tooltip = TooltipOf(command);
            return command.Name + "\n" + caption + "\n" + tooltip + "\n" + tooltip;
        }

        private SEF.Application _application;
        private SEF.AddIn _addIn;
        private SEF.ISEAddInEvents_Event _addInEvents;

        /// <summary>Login buttons created in this session (Solid Edge returns them only when it creates them).</summary>
        private readonly List<SEF.CommandBarButton> _loginButtons = new List<SEF.CommandBarButton>();

        /// <summary>Internal and runtime command IDs -> internal command ID.</summary>
        private readonly Dictionary<int, int> _commandIds = new Dictionary<int, int>
        {
            { ExportGlbCommandId, ExportGlbCommandId },
            { LoginCommandId, LoginCommandId },
            { UploadCommandId, UploadCommandId }
        };
        private bool _busy;

        /// <summary>Login state of the bitmap strip registered at the last environment connect.</summary>
        private bool _stripLoggedIn;
        private int _lastLoginBitmap = int.MinValue;

        public void OnConnection(object Application, SEF.SeConnectMode ConnectMode, SEF.AddIn AddInInstance)
        {
            try
            {
                Logger.Info("OnConnection (mode " + ConnectMode + ", add-in " + typeof(SynodeAddIn).Assembly.Location + ")");
                _application = (SEF.Application)Application;
                _addIn = AddInInstance;
                _addIn.GuiVersion = GuiVersion;

                _addInEvents = (SEF.ISEAddInEvents_Event)_addIn.AddInEvents;
                _addInEvents.OnCommand += OnCommand;
                _addInEvents.OnCommandUpdateUI += OnCommandUpdateUI;
                SynodeCommands.AuthStateChanged += OnAuthStateChanged;
                Logger.Info("Synode login state at startup: " + SynodeCommands.AuthState);
            }
            catch (Exception ex)
            {
                Logger.Error("OnConnection failed", ex);
                throw;
            }
        }

        public void OnConnectToEnvironment(string EnvCatID, object pEnvironmentDispatch, bool bFirstTime)
        {
            try
            {
                if (!SolidEdgeIds.IsSupportedEnvironment(EnvCatID))
                {
                    return;
                }
                Logger.Info("OnConnectToEnvironment " + EnvCatID + " (first time: " + bFirstTime + ")");

                var names = new string[Commands.Length];
                var ids = new int[Commands.Length];
                for (int i = 0; i < Commands.Length; i++)
                {
                    names[i] = CommandStringOf(Commands[i]);
                    ids[i] = Commands[i].Id;
                }
                Array commandNames = names;
                Array commandIds = ids;

                bool loggedIn = SynodeCommands.AuthState == SynodeAuthState.LoggedIn;
                _stripLoggedIn = loggedIn;
                int medium = loggedIn ? BitmapMediumLoggedIn : BitmapMedium;
                int large = loggedIn ? BitmapLargeLoggedIn : BitmapLarge;
                var addInEx = (SEF.ISEAddInEx)_addIn;
                addInEx.SetAddInInfoEx(
                    typeof(SynodeAddIn).Assembly.Location,
                    EnvCatID,
                    CategoryName,
                    medium,
                    large,
                    medium,
                    large,
                    commandIds.Length,
                    ref commandNames,
                    ref commandIds);

                // Solid Edge returns the runtime command IDs in the array (same order); accept both the internal and the runtime IDs.
                int index = 0;
                var runtimeIds = new List<string>();
                foreach (object id in commandIds)
                {
                    if (index < Commands.Length)
                    {
                        _commandIds[Convert.ToInt32(id)] = Commands[index].Id;
                        runtimeIds.Add(Commands[index].Id + "->" + id);
                    }
                    index++;
                }
                Logger.Info("Commands registered for " + EnvCatID + ": " + string.Join(", ", runtimeIds));

                if (bFirstTime)
                {
                    foreach (CommandInfo command in Commands)
                    {
                        AddButton(EnvCatID, command);
                    }
                }
            }
            catch (Exception ex)
            {
                // Never crash Solid Edge if the UI cannot be created.
                Logger.Error("OnConnectToEnvironment failed for " + EnvCatID, ex);
            }
        }

        /// <summary>Creates one ribbon button; a failure is logged and does not prevent the other buttons from being created.</summary>
        private void AddButton(string envCatId, CommandInfo command)
        {
            try
            {
                SEF.CommandBarButton button = _addIn.AddCommandBarButton(envCatId, CommandBarName, command.Id);
                if (button == null)
                {
                    Logger.Info("AddCommandBarButton returned null for " + command.Name + " in " + envCatId);
                    return;
                }
                button.Style = SEF.SeButtonStyle.seButtonIconAndCaptionBelow;
                ApplyText(button, command);
                if (command.Id == LoginCommandId)
                {
                    _loginButtons.Add(button);
                }
                Logger.Info("Ribbon button created: " + command.Name + " in " + envCatId);
            }
            catch (Exception ex)
            {
                Logger.Error("AddCommandBarButton failed for " + command.Name + " in " + envCatId, ex);
            }
        }

        private static void ApplyText(SEF.CommandBarButton button, CommandInfo command)
        {
            button.Caption = CaptionOf(command);
            button.TooltipText = TooltipOf(command);
            button.DescriptionText = TooltipOf(command);
        }

        /// <summary>Updates the Login/Logout buttons right after a login, logout or expired session.</summary>
        private void OnAuthStateChanged()
        {
            CommandInfo login = Commands[LoginCommandId - 1];
            Logger.Info("Synode login state: " + SynodeCommands.AuthState + " (button: " + CaptionOf(login) + ")");
            foreach (SEF.CommandBarButton button in _loginButtons)
            {
                try
                {
                    ApplyText(button, login);
                }
                catch (Exception ex)
                {
                    Logger.Warn("Could not update the Synode login button: " + ex.Message);
                }
            }
        }

        public void OnDisconnection(SEF.SeDisconnectMode DisconnectMode)
        {
            try
            {
                Logger.Info("OnDisconnection (mode " + DisconnectMode + ")");
                SynodeCommands.AuthStateChanged -= OnAuthStateChanged;
                _loginButtons.Clear();
                if (_addInEvents != null)
                {
                    _addInEvents.OnCommand -= OnCommand;
                    _addInEvents.OnCommandUpdateUI -= OnCommandUpdateUI;
                }
            }
            catch (Exception ex)
            {
                Logger.Error("OnDisconnection failed", ex);
            }
            finally
            {
                _addInEvents = null;
                _addIn = null;
                _application = null;
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }

        private void OnCommand(int CommandID)
        {
            int command;
            if (!_commandIds.TryGetValue(CommandID, out command) || _busy)
            {
                return;
            }
            _busy = true;
            try
            {
                switch (command)
                {
                    case ExportGlbCommandId:
                        ExportGlbCommand.Execute(_application);
                        break;
                    case LoginCommandId:
                        SynodeCommands.Login(_application);
                        break;
                    case UploadCommandId:
                        SynodeCommands.Upload(_application);
                        break;
                }
            }
            catch (Exception ex)
            {
                Logger.Error("OnCommand failed", ex);
            }
            finally
            {
                _busy = false;
            }
        }

        private void OnCommandUpdateUI(int CommandID, ref int CommandFlags, out string MenuItemText, ref int BitmapID)
        {
            // [out] BSTR per the type library: return the command caption.
            MenuItemText = CommandCaption;
            int command;
            if (!_commandIds.TryGetValue(CommandID, out command))
            {
                return;
            }
            MenuItemText = CaptionOf(Commands[command - 1]);
            CommandFlags = (int)SEC.SECommandActivation.seCmdActive_Enabled;
            if (command == LoginCommandId)
            {
                BitmapID = LoginBitmap(BitmapID);
            }
        }

        /// <summary>
        /// Runtime Login/Logout image: when the login state no longer matches the strip registered at environment
        /// connect, return the single-image resource of the current state (105 Logout / 106 Login) as BitmapID.
        /// While they match, the value Solid Edge passed is left unchanged.
        /// </summary>
        private int LoginBitmap(int bitmapId)
        {
            bool loggedIn = SynodeCommands.AuthState == SynodeAuthState.LoggedIn;
            int result = loggedIn == _stripLoggedIn ? bitmapId : (loggedIn ? BitmapLogoutSingle : BitmapLoginSingle);
            if (result != _lastLoginBitmap)
            {
                Logger.Info("Login button BitmapID: in " + bitmapId + ", out " + result + " (strip logged in: " + _stripLoggedIn + ")");
                _lastLoginBitmap = result;
            }
            return result;
        }
    }
}
