"""Time streamed dictations from stop to clipboard while the provider never answers the close.

Run from the repository root after a Release build. The Reson8 plugin streams public audio from a
virtual microphone to a local fake server, inside a private X11 session. Each dictation starts as
soon as the previous text arrived. Pass --app-dir to measure another build. Requires xclip and the
hidden-desktop dependencies.
"""
import argparse
import base64
import hashlib
import json
import socketserver
import struct
import sys
import threading
import time
from pathlib import Path

sys.path.insert(0, str(Path.cwd() / "scripts/verification"))
from hidden_desktop import HiddenDesktop
from isolated_app import IsolatedApp, run_manifest, write_json
from recovery_smoke import X11Clipboard, private_x11_env

PLUGIN = "com.typewhisper.reson8"
MODEL = "__default__"


class FakeReson8(socketserver.ThreadingTCPServer):
    """Answers a flush with one numbered final and its confirmation, then ignores the close."""

    daemon_threads = True
    allow_reuse_address = True

    def __init__(self):
        super().__init__(("127.0.0.1", 0), Handler)
        self.lock = threading.Lock()
        self.sessions: list[dict] = []
        self.open = 0
        self.max_open = 0


class Handler(socketserver.StreamRequestHandler):
    def frame(self) -> tuple[int, bytes]:
        head = self.rfile.read(2)
        if len(head) < 2:
            return 8, b""
        size = head[1] & 127
        if size == 126:
            size = struct.unpack(">H", self.rfile.read(2))[0]
        elif size == 127:
            size = struct.unpack(">Q", self.rfile.read(8))[0]
        mask = self.rfile.read(4)
        data = self.rfile.read(size)
        return head[0] & 15, bytes(value ^ mask[index % 4] for index, value in enumerate(data))

    def send(self, message: dict) -> None:
        data = json.dumps(message).encode()
        self.wfile.write(bytes([0x81, len(data)]) + data)

    def handle(self) -> None:
        self.rfile.readline()
        headers = {}
        while line := self.rfile.readline().strip():
            name, value = line.decode().split(":", 1)
            headers[name.lower()] = value.strip()
        if "sec-websocket-key" not in headers:
            self.wfile.write(b"HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n")
            return
        accept = base64.b64encode(hashlib.sha1(
            (headers["sec-websocket-key"] + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11").encode()).digest()).decode()
        self.wfile.write(f"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n"
                         f"Sec-WebSocket-Accept: {accept}\r\n\r\n".encode())
        server = self.server
        with server.lock:
            session = {"audio_bytes": 0, "text": f"Streamed dictation number {len(server.sessions) + 1}."}
            server.sessions.append(session)
            server.open += 1
            server.max_open = max(server.max_open, server.open)
        try:
            while True:
                kind, data = self.frame()
                if kind == 2:
                    session["audio_bytes"] += len(data)
                elif kind == 1:
                    time.sleep(0.1)
                    self.send({"type": "transcript", "text": session["text"], "is_final": True, "language": "en"})
                    self.send({"type": "flush_confirmation", "id": json.loads(data)["id"]})
                elif kind == 8:
                    self.rfile.read()  # Until the app drops the connection.
                    return
        except OSError:
            pass
        finally:
            with server.lock:
                server.open -= 1


def dictate(app: IsolatedApp, clipboard: X11Clipboard, server: FakeReson8, audio: Path) -> dict:
    index = len(server.sessions)
    started = app.api("/v1/dictation/start", {})
    time.sleep(0.3)
    sources = app.capture_sources()
    if not sources or any(source != app.mic.source for source in sources):
        raise AssertionError(f"app is not recording only from the fixture: {sources}")
    app.mic.play(audio)
    stop_at = time.monotonic()
    app.api("/v1/dictation/stop", {})
    expected = f"Streamed dictation number {index + 1}."
    while clipboard.read().decode(errors="replace").strip() != expected:
        if time.monotonic() - stop_at > 15:
            raise TimeoutError(f"{expected!r} did not reach the clipboard")
        time.sleep(0.01)
    return {"session": started["session_id"], "stop_to_clipboard_ms": round((time.monotonic() - stop_at) * 1000),
            "audio_seconds_received": round(server.sessions[index]["audio_bytes"] / 32000, 1)}


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--audio", type=Path, default=Path("tests/fixtures/librispeech-1462-170145-0012.wav"))
    parser.add_argument("--app-dir", type=Path, default=Path("src/TypeWhisper.Linux/bin/Release/net10.0"))
    parser.add_argument("--repeat", type=int, default=3)
    args = parser.parse_args()
    out = args.out.resolve()
    settings = {
        "selectedModelId": f"plugin:{PLUGIN}:{MODEL}",
        "cleanupLevel": 0,
        "liveTranscriptionEnabled": True,
        "liveTranscriptionStreamingEnabled": True,
        "liveCleanupEnabled": False,
        "pluginEnabledState": {PLUGIN: True, "com.typewhisper.filler-words": False},
    }
    with FakeReson8() as server, HiddenDesktop(out / "desktop") as desktop:
        threading.Thread(target=server.serve_forever, daemon=True).start()
        plugin = {"secret:api-key": "fixture-key", "customBaseURL": f"http://127.0.0.1:{server.server_address[1]}"}
        with IsolatedApp(out / "app", configuration="Release", settings=settings, plugin_settings={PLUGIN: plugin},
                         virtual_mic=True, display="none", assembly=args.app_dir / "typewhisper.dll",
                         extra_env={**private_x11_env(desktop.app_env()),
                                    "DBUS_SYSTEM_BUS_ADDRESS": desktop.bus_address}) as app:
            app.load_model("reson8", MODEL)
            clipboard = X11Clipboard(app.env)
            clipboard.write("empty")
            runs = [dictate(app, clipboard, server, args.audio.resolve()) for _ in range(args.repeat)]
            time.sleep(3)  # Longer than the close deadline.
            result = {"runs": runs, "max_open_sessions": server.max_open, "open_after_close_deadline": server.open}
        server.shutdown()
    write_json(out / "result.json", result)
    write_json(out / "run.json", run_manifest({"kind": "streaming-close", "engine": "reson8", "audio": str(args.audio)}))
    print(json.dumps(result, indent=2))
    assert result["max_open_sessions"] == 1 and result["open_after_close_deadline"] == 0, result


if __name__ == "__main__":
    main()
