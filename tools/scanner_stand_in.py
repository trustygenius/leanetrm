"""A deterministic stand-in for the malware scanner, for checks and local preview only.

It speaks the stream-scan protocol the API's scanner client uses and reports a
detection only for a file that contains ``MARKER``. It is not a scanner: its
receipts name the engine ``PreviewStandIn`` so that no stored file is mistaken
for one a real engine examined. Release images do not carry it.
"""

from __future__ import annotations

import socketserver
import struct
import threading

MARKER = b"OPENETRM-SYNTHETIC-DETECTION-MARKER"
DETECTION = "Synthetic-Test-Signature"
VERSION = "PreviewStandIn 1/synthetic signatures/not a real scan"


class _Handler(socketserver.StreamRequestHandler):
    def handle(self) -> None:
        command = bytearray()
        while (byte := self.rfile.read(1)) not in (b"", b"\0"):
            command += byte
        assert isinstance(self.server, _Server)
        stand_in = self.server.stand_in
        if not stand_in.answering:
            return
        if command == b"zVERSION":
            reply = VERSION
        elif command == b"zINSTREAM":
            body = bytearray()
            while (length := struct.unpack(">I", self.rfile.read(4))[0]) != 0:
                body += self.rfile.read(length)
            stand_in.scanned += 1
            reply = f"stream: {DETECTION} FOUND" if MARKER in body else "stream: OK"
        else:
            reply = "UNKNOWN COMMAND"
        self.wfile.write(reply.encode() + b"\0")


class _Server(socketserver.ThreadingTCPServer):
    daemon_threads = True

    def __init__(self, stand_in: ScannerStandIn) -> None:
        super().__init__(("127.0.0.1", 0), _Handler)
        self.stand_in = stand_in


class ScannerStandIn:
    """Serve the stand-in on a loopback port until ``close``."""

    def __init__(self) -> None:
        """Start answering on a free loopback port."""
        self.answering = True
        self.scanned = 0
        self._server = _Server(self)
        self.endpoint = f"127.0.0.1:{self._server.server_address[1]}"
        threading.Thread(target=self._server.serve_forever, daemon=True).start()

    def close(self) -> None:
        """Stop the stand-in."""
        self._server.shutdown()
        self._server.server_close()
