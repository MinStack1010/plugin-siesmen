"""Connection of the NX plugin to Synode Projects (no NX dependency, testable with any Python 3.7+).

* ``synode_http``: small JSON / binary HTTP client for the Synode Plugin API.
* ``oauth``: browser login (OAuth 2.0 Authorization Code + PKCE with a loopback redirect).
* ``token_store``: session file encrypted with DPAPI for the current Windows user.
* ``client``: ``SynodeClient`` (login, token refresh, chunked upload to the Asset Library).

Same protocol and behaviour as the Synode add-in for Autodesk Fusion; only the client id
(``synode-nx``) and the texts differ.
"""

APP_NAME = "Siemens NX"
