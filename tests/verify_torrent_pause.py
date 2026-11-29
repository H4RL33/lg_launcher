"""Exercise capped gameplay pause against a throttled, private loopback torrent."""
import argparse
import hashlib
import http.server
from pathlib import Path
import socket
import socketserver
import struct
import subprocess
import threading
import time
import uuid


PIECE_SIZE = 64 * 1024
TOTAL_SIZE = 8 * 1024 * 1024
PAYLOAD = (bytes(range(251)) * (TOTAL_SIZE // 251 + 1))[:TOTAL_SIZE]


def bencode(value):
    if isinstance(value, int):
        return b"i" + str(value).encode("ascii") + b"e"
    if isinstance(value, bytes):
        return str(len(value)).encode("ascii") + b":" + value
    return b"d" + b"".join(bencode(k) + bencode(v) for k, v in sorted(value.items())) + b"e"


INFO = {
    b"name": b"fixture.bin",
    b"piece length": PIECE_SIZE,
    b"private": 1,
    b"length": TOTAL_SIZE,
    b"pieces": b"".join(hashlib.sha1(PAYLOAD[start:start + PIECE_SIZE]).digest()
                       for start in range(0, TOTAL_SIZE, PIECE_SIZE)),
}
INFO_HASH = hashlib.sha1(bencode(INFO)).digest()


def packet(payload):
    return struct.pack(">I", len(payload)) + payload


class Seed(socketserver.StreamRequestHandler):
    def handle(self):
        try:
            self.serve_requests()
        except OSError:
            # Stopping a peer session mid-piece closes the socket.
            pass

    def serve_requests(self):
        handshake = self.rfile.read(68)
        if len(handshake) != 68 or handshake[28:48] != INFO_HASH:
            return
        self.wfile.write(handshake[:20] + bytes(8) + INFO_HASH + b"-FX0001-000000000001")
        self.wfile.write(packet(b"\x05" + b"\xff" * (TOTAL_SIZE // PIECE_SIZE // 8)))
        self.wfile.write(packet(b"\x01"))
        while True:
            header = self.rfile.read(4)
            if len(header) != 4:
                return
            length, = struct.unpack(">I", header)
            if length > 16384 + 9:
                return
            message = self.rfile.read(length)
            if len(message) != 13 or message[0] != 6:
                continue
            index, offset, size = struct.unpack(">III", message[1:])
            if index >= TOTAL_SIZE // PIECE_SIZE or size > 16384 or offset + size > PIECE_SIZE:
                return
            time.sleep(size / (384 * 1024))
            start = index * PIECE_SIZE + offset
            self.wfile.write(packet(b"\x07" + message[1:9] + PAYLOAD[start:start + size]))


class Tracker(http.server.BaseHTTPRequestHandler):
    def do_GET(self):
        if self.path.startswith("/scrape?"):
            response = {b"files": {INFO_HASH: {b"complete": 1, b"incomplete": 1, b"downloaded": 0}}}
        else:
            endpoint = socket.inet_aton("127.0.0.1") + struct.pack(">H", self.server.seed_port)
            response = {b"complete": 1, b"incomplete": 1, b"interval": 2, b"min interval": 1, b"peers": endpoint}
        body = bencode(response)
        self.send_response(200)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def log_message(self, *_args):
        pass


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("launcher", type=Path, help="development launcher executable")
    args = parser.parse_args()
    work = Path(__file__).resolve().parents[1] / ".build-work" / "torrent-pause" / uuid.uuid4().hex
    work.mkdir(parents=True)
    descriptor = work / "fixture.torrent"
    output = work / "downloads"
    with socketserver.ThreadingTCPServer(("127.0.0.1", 0), Seed) as seed:
        seed.daemon_threads = True
        with http.server.ThreadingHTTPServer(("127.0.0.1", 0), Tracker) as tracker:
            tracker.seed_port = seed.server_address[1]
            url = f"http://127.0.0.1:{tracker.server_port}/announce".encode("ascii")
            descriptor.write_bytes(bencode({b"announce": url, b"info": INFO}))
            for server in (tracker, seed):
                threading.Thread(target=server.serve_forever, daemon=True).start()
            try:
                started = time.monotonic()
                subprocess.run([str(args.launcher.resolve()), "--verify-torrent-pause", str(descriptor), str(output)],
                               timeout=165, check=True)
                if (output / "fixture.bin").read_bytes() != PAYLOAD:
                    raise RuntimeError("The published torrent differs from the generated payload.")
                print(f"Verified all {TOTAL_SIZE} bytes after capped pause and resume in "
                      f"{time.monotonic() - started:.1f} seconds. {work}")
            finally:
                tracker.shutdown()
                seed.shutdown()


if __name__ == "__main__":
    main()
