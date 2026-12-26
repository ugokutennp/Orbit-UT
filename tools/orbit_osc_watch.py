"""Read Orbit UT's OSC tracker output on this computer. Python 3.8+, no packages."""
import argparse
import re
import socket
import struct
import time


def decode(data):
    # Orbit sends one padded OSC address, a padded type tag and three big-endian floats.
    if len(data) != 52 or data[32:40] != b",fff\0\0\0\0":
        return None
    match = re.fullmatch(rb"/tracking/trackers/([1-5])/(position|rotation)\x00{3}", data[:32])
    if not match:
        return None
    return int(match[1]), match[2], struct.unpack_from(">fff", data, 40)


def watch(port):
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as sock:
        sock.bind(("127.0.0.1", port))
        sock.settimeout(0.25)
        print(f"Listening on 127.0.0.1:{port}. Set this destination in Orbit UT and start OSC.")
        print("XYZ position in metres | XYZ Euler rotation in degrees. Ctrl+C stops the monitor.", flush=True)
        samples = {}
        refresh = time.monotonic() + 0.5
        active = False
        while True:
            try:
                sample = decode(sock.recv(65535))
            except socket.timeout:
                sample = None
            now = time.monotonic()
            if sample:
                number, kind, vector = sample
                samples.setdefault(number, {})[kind] = (now, vector)
            if now < refresh:
                continue
            refresh = now + 0.5
            rows = []
            for number, pair in sorted(samples.items()):
                if len(pair) < 2:
                    continue
                tp, pos = pair[b"position"]
                tr, rot = pair[b"rotation"]
                if now - min(tp, tr) > 0.75:
                    continue
                xyz = " ".join(f"{v:7.3f}" for v in pos)
                angles = " ".join(f"{v:7.1f}" for v in rot)
                rows.append(f"Tracker {number}   {xyz} m | {angles} deg")
            if rows:
                print(time.strftime("%H:%M:%S"), *rows, sep="\n", flush=True)
            elif active:
                print("Waiting for fresh tracker data...", flush=True)
            active = bool(rows)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(
        description="Display Orbit UT OSC poses twice a second. Receives only on 127.0.0.1. "
                    "No forwarding, device control or recording.")
    parser.add_argument("--port", type=int, default=9001, help="UDP port 1-65535 (default 9001)")
    args = parser.parse_args()
    if not 1 <= args.port <= 65535:
        parser.error("Choose a port from 1 to 65535.")
    try:
        watch(args.port)
    except KeyboardInterrupt:
        print("\nStopped.")
    except OSError as error:
        parser.exit(1, f"Cannot listen on 127.0.0.1:{args.port}: {error}\n")
