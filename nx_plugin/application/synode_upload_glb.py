"""Synode NX GLB Exporter - entry journal ("Upload to Synode").

Exports the current Display Part to GLB and uploads it to the Synode Asset
Library (signs in through the browser first when needed). Reuses the shared
bootstrap in synode_export_glb.py.
"""

import os
import sys


def _journal_dir():
    try:
        return os.path.dirname(os.path.abspath(__file__))
    except NameError:
        user_dir = os.environ.get("UGII_USER_DIR", "").strip()
        return os.path.join(user_dir, "application") if user_dir else os.getcwd()


def _run(action):
    folder = _journal_dir()
    if folder not in sys.path:
        sys.path.insert(0, folder)
    sys.modules.pop("synode_export_glb", None)  # pick up plugin updates without restarting NX
    import synode_export_glb
    return synode_export_glb.run(sys.argv[1:], action=action)


if __name__ == "__main__":
    _run("upload")
