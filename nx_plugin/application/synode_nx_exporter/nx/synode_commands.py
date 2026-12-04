"""The Synode buttons of the NX plugin: "Login to Synode" and "Upload to Synode".

* Login: opens the Synode consent page in the web browser (OAuth 2.0 + PKCE, see synode/oauth.py) and
  saves the plugin session (DPAPI). When already logged in, shows the account and offers to log out.
* Upload: makes sure the user is logged in, exports the Display Part to a temporary GLB (same export as
  "Export to GLB"; with no part open, an existing .glb file can be picked instead) and uploads it to the
  Asset Library of the workspace chosen at login.

NX journals run on the NX main thread, so these commands are synchronous. The loopback receiver runs in
a background thread; the user confirms in NX once the browser shows "Connected to Synode".
"""

import os
import re
import tempfile
import time
import traceback
import webbrowser

from ..errors import AuthError, ExportCancelled, ExportError
from ..synode.client import SynodeClient

TITLE = "Synode"
UPLOAD_FOLDER_NAME = os.path.join("SynodeNX", "uploads")
CALLBACK_GRACE_SECONDS = 5.0  # time given to the receiver thread after the user confirms in NX
MAX_FILE_STEM_LENGTH = 100
_UNSAFE_FILE_CHARACTERS = re.compile(r'[<>:"/\\|?*\x00-\x1f]')


def safe_file_stem(name):
    """File name (without extension) derived from a part name; never empty."""
    stem = _UNSAFE_FILE_CHARACTERS.sub("_", str(name or "")).strip(" .")[:MAX_FILE_STEM_LENGTH].strip(" .")
    return stem or "model"


class SynodeCommands:
    """Login / upload commands. `exporter` is the ExportCommand (context, options, log, UI, export)."""

    def __init__(self, exporter, client=None):
        self.exporter = exporter
        self.ctx = exporter.ctx
        self.options = exporter.options
        self.log = exporter.log
        self.ui = exporter.ui
        self.client = client if client is not None else SynodeClient(self.options)

    # ------------------------------------------------------------ commands
    def login(self):
        """"Login to Synode" button. Returns the session, or None when cancelled / logged out / failed."""
        return self._guard("Synode login", self._login)

    def upload(self):
        """"Upload to Synode" button. Returns the upload result dict, or None when cancelled / failed."""
        return self._guard("Upload to Synode", self._upload)

    # ------------------------------------------------------------- login
    def _login(self):
        if not self.ui.interactive:
            raise ExportError("The Synode login needs the NX user interface (it cannot run in batch mode).")
        if self.client.is_logged_in:
            if self.ui.ask_yes_no(TITLE, "Logged in to Synode as {}\nWorkspace: {}\n\nDo you want to log out?"
                                  .format(self.client.user_label, self.client.workspace_label)):
                self.client.logout()
                self.log.info("Logged out of Synode.")
                self.ui.info("You are logged out of Synode.")
            return None
        session = self._browser_login()
        self.ui.info("Connected to Synode as {}\nWorkspace: {}".format(self.client.user_label,
                                                                        self.client.workspace_label))
        return session

    def _browser_login(self):
        """Runs the browser login and saves the session (raises AuthError / ExportCancelled)."""
        self.client.check_server()
        flow = self.client.start_login()
        with flow:
            self.log.info("Synode login started (redirect {}).".format(flow.redirect_uri))
            if not _open_in_browser(flow.authorize_url):
                self.log.info("Web browser could not be opened; login URL: {}".format(flow.authorize_url))
                self.ui.warning("The web browser could not be opened. Open this address to log in to Synode:\n\n{}"
                                .format(flow.authorize_url))
            deadline = time.monotonic() + self.options.auth_timeout_seconds
            self.ui.info("The Synode login page is open in your web browser.\n\n"
                         "Log in, choose the workspace and click 'Allow'. When the browser shows "
                         "'Connected to Synode', come back to NX and click OK.")
            result = flow.poll(CALLBACK_GRACE_SECONDS)
            while result is None:
                if time.monotonic() >= deadline:
                    raise AuthError("The Synode login timed out. Try again.")
                if not self.ui.ask_yes_no(TITLE, "The Synode login is not finished yet.\n\n"
                                                 "Yes: I clicked 'Allow' in the browser, check again.\n"
                                                 "No: cancel the login."):
                    raise ExportCancelled("The Synode login was cancelled.")
                result = flow.poll(CALLBACK_GRACE_SECONDS)
        session = self.client.complete_login(flow, result)
        self.log.info("Logged in to Synode as {} (workspace {}).".format(self.client.user_label,
                                                                         self.client.workspace_label))
        if self.client.storage_warning:
            self.ui.warning(self.client.storage_warning)
        return session

    def _ensure_login(self):
        if self.client.is_logged_in:
            return True
        if not self.ui.ask_yes_no(TITLE, "Log in to Synode to upload to the Asset Library.\n\n"
                                         "Your web browser will open the Synode login page. Continue?"):
            return False
        self._browser_login()
        return True

    # ------------------------------------------------------------ upload
    def _upload(self):
        if not self.ui.interactive:
            raise ExportError("Uploading to Synode needs the NX user interface (it cannot run in batch mode).")
        if not self._ensure_login():
            return None
        source = self._prepare_glb()
        if source is None:
            return None
        path, name = source
        try:
            result = self._send(path, name)
        except AuthError as exc:
            if not self.ui.ask_yes_no(TITLE, "{}\n\nLog in again and retry the upload?".format(exc)):
                return None
            self._browser_login()
            result = self._send(path, name)
        self.log.info("Uploaded to the Synode Asset Library: {} (asset {})".format(result["name"], result["asset_id"]))
        if self.ui.ask_yes_no(TITLE, "Uploaded to the Synode Asset Library:\n{}\nWorkspace: {}\n\n"
                                     "Open the Asset Library in your web browser?"
                              .format(result["name"], self.client.workspace_label)):
            _open_in_browser(result["asset_library_url"])
        return result

    def _prepare_glb(self):
        """(path, asset name) of the GLB to upload: the Display Part exported to a temporary file,
        or an existing .glb file picked by the user when no part is open. None when cancelled."""
        part = self.ctx.session.Parts.Display
        if part is None:
            path = self.ui.ask_glb_file("")
            if not path:
                self.log.info("Upload cancelled by the user.")
                return None
            return path, os.path.splitext(os.path.basename(path))[0]
        name = _part_name(part)
        folder = os.path.join(tempfile.gettempdir(), UPLOAD_FOLDER_NAME)
        os.makedirs(folder, exist_ok=True)
        path = os.path.join(folder, safe_file_stem(name) + ".glb")
        result = self.exporter.export_part(part, path)
        if result.warnings:
            self.log.info("{} export warning(s) before the upload; see this log.".format(len(result.warnings)))
        return result.path, name

    def _send(self, path, name):
        def on_progress(sent, total, message):
            self.log.info("Upload: {}".format(message))

        return self.client.upload_glb(path, name, on_progress=on_progress)

    # ----------------------------------------------------------- helpers
    def _guard(self, title, action):
        try:
            return action()
        except ExportCancelled as exc:
            self.log.info(str(exc))
        except ExportError as exc:
            self.log.error(str(exc))
            self.ui.error(str(exc))
        except Exception as exc:  # unexpected: keep NX alive, show + log details
            self.log.error("Unexpected error in {}: {}\n{}".format(title, exc, traceback.format_exc()))
            message = "{} failed: {}".format(title, exc)
            if self.log.path:
                message += "\n\nDetails: {}".format(self.log.path)
            self.ui.error(message)
        return None


def _part_name(part):
    for attribute in ("Leaf", "Name"):
        try:
            value = str(getattr(part, attribute) or "").strip()
        except Exception:
            value = ""
        if value:
            return value
    return "NX model"


def _open_in_browser(url):
    try:
        return bool(webbrowser.open(url, new=2))
    except Exception:
        return False
