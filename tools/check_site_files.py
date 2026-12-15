"""The workspace's own pages, scripts and styles reach a browser compressed and intact."""

import gzip
import subprocess
from collections.abc import Callable
from http.client import HTTPMessage
from urllib.request import OpenerDirector, Request

FILES = {
    "/": "text/html",
    "/blotter.html": "text/html",
    "/app.css": "text/css",
    "/app.js": "text/javascript",
    "/vendor/echarts.js": "text/javascript",
}
BROWSER = "gzip, deflate, br, zstd"


def _brotli(sent: bytes) -> bytes:
    """Decode with Node, which these checks already need; Python has no Brotli decoder."""
    decode = "process.stdout.write(require('zlib').brotliDecompressSync(require('fs').readFileSync(0)))"
    return subprocess.run(
        ["node", "-e", decode], input=sent, capture_output=True, check=True
    ).stdout


def run_checks(
    opener: OpenerDirector, url: str, check: Callable[[str, bool], None]
) -> None:
    """Read each file as different clients do, through a session's own opener."""

    def read(path: str, **headers: str) -> tuple[int, HTTPMessage, bytes]:
        request = Request(url + path, headers=headers)
        with opener.open(request, timeout=10) as response:
            return response.status, response.headers, response.read()

    whole = {}
    for path, kind in FILES.items():
        _, headers, whole[path] = read(path, **{"Accept-Encoding": "identity"})
        check(
            f"{path} is sent as it is to a client that asks for no compression",
            headers["Content-Encoding"] is None
            and int(headers["Content-Length"]) == len(whole[path]) > 0,
        )
        for client, accepts, encoding, decode in (
            ("a browser", BROWSER, "br", _brotli),
            ("a client without Brotli", "gzip", "gzip", gzip.decompress),
        ):
            _, headers, sent = read(path, **{"Accept-Encoding": accepts})
            check(
                f"{path} reaches {client} compressed, with the same content",
                headers["Content-Encoding"] == encoding
                and headers["Vary"] == "Accept-Encoding"
                and headers["Content-Type"] == kind
                and len(sent) < len(whole[path]) / 2
                and decode(sent) == whole[path],
            )
    status, headers, part = read(
        "/app.js", **{"Accept-Encoding": BROWSER, "Range": "bytes=100-199"}
    )
    check(
        "a requested part of a file is exactly that part, uncompressed",
        status == 206
        and headers["Content-Encoding"] is None
        and part == whole["/app.js"][100:200],
    )
    _, headers, _ = read(
        "/api/bootstrap?includeFrames=false", **{"Accept-Encoding": BROWSER}
    )
    check(
        "the startup answer that carries the form token stays uncompressed",
        headers["Content-Encoding"] is None,
    )
