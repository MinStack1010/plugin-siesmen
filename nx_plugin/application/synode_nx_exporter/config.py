"""Export options.

Defaults reproduce the behaviour of the SOLIDWORKS plugin
(``ExportOptions`` + ``GltfSceneWriter`` defaults).  Options can be
overridden with an optional JSON file named ``synode_nx_exporter.json``
placed next to the entry journal, or in the folder given by the
environment variable ``SYNODE_NX_EXPORTER_CONFIG`` (full file path).
"""

import json
import math
import os
import re
import urllib.parse
from dataclasses import dataclass, fields, asdict

CONFIG_FILE_NAME = "synode_nx_exporter.json"
CONFIG_ENV_VAR = "SYNODE_NX_EXPORTER_CONFIG"

# Plain http:// is only accepted for a Synode server running on this computer (development).
_LOOPBACK_HOSTS = ("localhost", "127.0.0.1", "::1")
_CLIENT_ID_PATTERN = re.compile(r"^[A-Za-z0-9._-]{1,64}$")
_LOCALE_PATTERN = re.compile(r"^[a-z]{2}$")


def _check_web_url(value):
    """Base address of Synode Projects without a trailing slash (tokens only go over https or to localhost)."""
    from .errors import ExportError
    if not isinstance(value, str):
        raise ExportError("synode_web_url must be a string.")
    value = value.strip().rstrip("/")
    parsed = urllib.parse.urlsplit(value)
    try:
        parsed.port
    except ValueError:
        raise ExportError("synode_web_url contains an invalid port.")
    if parsed.scheme not in ("http", "https") or not parsed.hostname:
        raise ExportError("synode_web_url must be the address of Synode Projects, e.g. https://synode.example.com.")
    if parsed.query or parsed.fragment or parsed.username or parsed.password:
        raise ExportError("synode_web_url must not contain a query string, a fragment or credentials.")
    if parsed.scheme == "http" and parsed.hostname.lower() not in _LOOPBACK_HOSTS:
        raise ExportError("synode_web_url must use https:// (http:// is only allowed for localhost).")
    return value


@dataclass
class ExportOptions:
    # --- output -----------------------------------------------------------
    # SOLIDWORKS default file name is "solidworks-export.glb".
    default_file_name: str = "nx-export.glb"

    # --- coordinates / units ------------------------------------------------
    # Geometry is converted from the part units (mm, inch, ...) to metres by
    # the extractor (SOLIDWORKS API already reports metres).  ``unit_scale``
    # is an extra factor applied afterwards (SW ExportOptions.UnitScale = 1).
    unit_scale: float = 1.0
    # SOLIDWORKS plugin performs NO axis conversion.  Keep False for parity.
    z_up_to_y_up: bool = False

    # --- tessellation (UF_FACET) ---------------------------------------------
    # Chordal (surface distance) tolerance in millimetres and angular
    # tolerance in degrees.  None = keep NX defaults (UF_FACET_ask_default_parameters).
    chord_tolerance_mm: float = 0.05
    angular_tolerance_deg: float = 15.0

    # --- content selection ----------------------------------------------------
    skip_blanked_bodies: bool = True        # SW: GetBodies2(visibleOnly=true)
    skip_hidden_layer_bodies: bool = True   # NX specific visibility
    skip_sheet_bodies: bool = True          # SW: swSolidBody only
    include_root_part_bodies: bool = True   # bodies modelled directly in the assembly part
    load_partially_loaded_parts: bool = True
    # "path" reproduces SW Component2.Name2 ("Sub-1/Part-1"); "leaf" = "Part-1".
    component_name_style: str = "path"

    # --- materials (SW defaults: metallic 0, roughness 0) ---------------------
    default_metallic: float = 0.0
    default_roughness: float = 0.0

    # --- writer ------------------------------------------------------------
    # SW writes one glTF mesh per occurrence (no sharing).  True = instances of
    # the same part share one glTF mesh (smaller file, same visual result).
    share_instance_meshes: bool = False

    # --- diagnostics -------------------------------------------------------
    validate_transforms: bool = True
    log_directory: str = ""                 # "" = %TEMP%\SynodeNX

    # --- Synode Projects (login + Asset Library upload) ---------------------
    # Address of the Synode web app that hosts the login page, the Plugin API and the Asset Library.
    # Production default, same as the SolidWorks and Inventor add-ins (override in the JSON file for development).
    synode_web_url: str = "https://synode-plugin-test-dot-synode-rc.nn.r.appspot.com"
    synode_client_id: str = "synode-nx"     # registered in the web client (plugin_clients.js)
    synode_locale: str = "en"
    auth_timeout_seconds: float = 300.0     # how long the browser login may take
    upload_timeout_seconds: float = 120.0   # per uploaded chunk

    def validate(self):
        from .errors import ExportError
        self.synode_web_url = _check_web_url(self.synode_web_url)
        if not isinstance(self.synode_client_id, str) or not _CLIENT_ID_PATTERN.match(self.synode_client_id):
            raise ExportError("synode_client_id must be 1-64 letters, digits, '.', '_' or '-'.")
        if not isinstance(self.synode_locale, str) or not _LOCALE_PATTERN.match(self.synode_locale):
            raise ExportError("synode_locale must be a two-letter language code of Synode (en, fr, nl, de, es, se, fi, it).")
        for name in ("auth_timeout_seconds", "upload_timeout_seconds"):
            value = getattr(self, name)
            if isinstance(value, bool) or not isinstance(value, (int, float)) or not math.isfinite(value) or value <= 0:
                raise ExportError("{} must be a positive number.".format(name))
        if not (self.unit_scale > 0):
            raise ExportError("unit_scale must be greater than zero.")
        if self.chord_tolerance_mm is not None and not (self.chord_tolerance_mm > 0):
            raise ExportError("chord_tolerance_mm must be greater than zero.")
        if self.angular_tolerance_deg is not None and not (0 < self.angular_tolerance_deg < 90):
            raise ExportError("angular_tolerance_deg must be between 0 and 90 degrees.")
        if self.component_name_style not in ("path", "leaf"):
            raise ExportError("component_name_style must be 'path' or 'leaf'.")
        return self

    def to_dict(self):
        return asdict(self)

    @classmethod
    def from_dict(cls, data):
        known = {f.name for f in fields(cls)}
        unknown = sorted(set(data) - known)
        if unknown:
            raise ValueError("Unknown option(s): " + ", ".join(unknown))
        return cls(**data).validate()

    @classmethod
    def load(cls, search_dirs=()):
        """Load options from the env var file or the first config file found."""
        candidates = []
        env_path = os.environ.get(CONFIG_ENV_VAR, "").strip()
        if env_path:
            candidates.append(env_path)
        candidates.extend(os.path.join(d, CONFIG_FILE_NAME) for d in search_dirs if d)
        for path in candidates:
            if os.path.isfile(path):
                with open(path, "r", encoding="utf-8") as handle:
                    return cls.from_dict(json.load(handle)), path
        return cls().validate(), None
