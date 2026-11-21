"""Build a local recognition catalog from GH3's installed banks. Requires vgmstream-cli and an FFmpeg build with Chromaprint."""
import argparse
import array
import base64
import concurrent.futures
import json
from pathlib import Path
import subprocess
import tempfile


def metadata(qb, song):
    folded = qb.lower()
    key = song.encode("ascii") + b"\0"
    pos = folded.rfind(key)
    while pos >= 0:
        if qb[pos - 16:pos - 8] == bytes.fromhex("00830000a1dc81f9"):
            break
        pos = folded.rfind(key, 0, pos)
    if pos < 0:
        return None
    fields = []
    for key in ("d4c98794", "fea66978"):
        at = qb.find(bytes.fromhex("00840000" + key), pos, pos + 600)
        if at < 0:
            return None
        start = at + 16
        end = start
        while end + 1 < len(qb) and qb[end:end + 2] != b"\0\0":
            end += 2
        fields.append(qb[start:end].decode("utf-16be").strip())
    return fields


def run(cmd, **kwargs):
    return subprocess.run(cmd, check=True, stdout=subprocess.PIPE, **kwargs).stdout


def bank_index(bank, labels, args):
    identifier = bank.name.split(".")[0].lower()
    cli, ff = str(args.decoder), [args.ffmpeg, "-hide_banner", "-loglevel", "error", "-nostdin"]
    pcm = ["-f", "s16le", "-ar", "11025", "-ac", "1"]
    first = json.loads(run([cli, "-i", "-s", "1", "-m", "-I", str(bank)]))
    stems = {}
    with tempfile.TemporaryDirectory(dir=args.scratch) as tmp:
        for i in range(1, first["streamInfo"]["total"] + 1):
            info = first if i == 1 else json.loads(run([cli, "-i", "-s", str(i), "-m", "-I", str(bank)]))
            name = info["streamInfo"]["name"].lower()
            if "_coop_" in name:
                continue
            role = name.split(".")[0].rsplit("_", 1)[-1]
            if role not in ("song", "guitar", "rhythm", "preview"):
                continue
            path = Path(tmp) / (role + ".pcm")
            with subprocess.Popen([cli, "-i", "-s", str(i), "-p", str(bank)], stdout=subprocess.PIPE) as decoder:
                try:
                    run(ff + ["-i", "pipe:0"] + pcm + [str(path)], stdin=decoder.stdout)
                finally:
                    decoder.stdout.close()
                if decoder.wait() != 0:
                    raise RuntimeError("Failed to decode " + str(bank))
            stems[role] = path
        if "song" not in stems:
            raise ValueError("Missing backing track: " + bank.name)
        def mix(roles):
            inputs = sum((pcm + ["-i", str(stems[r])] for r in roles), [])
            return run(ff + inputs + ["-filter_complex", "amix=inputs=" + str(len(roles)) + ":normalize=1",
                                       "-ac", "1", "-ar", "11025", "-f", "s16le", "pipe:1"])
        def fingerprint(data):
            raw = run(ff + pcm + ["-i", "pipe:0", "-f", "chromaprint", "-fp_format", "raw", "pipe:1"], input=data)
            return base64.b64encode(raw).decode("ascii")
        full = mix([r for r in ("song", "rhythm", "guitar") if r in stems])
        samples = array.array("h")
        samples.frombytes(full[:11025 * 2 * 25])
        # Remove the game's silent pre-roll before looking up album-timed lyrics.
        block = 220
        onset = next((i for i in range(0, len(samples) - block, block)
                      if sum(x*x for x in samples[i:i+block]) > block * 52**2), 0)
        return dict(id=identifier, title=labels[0], artist=labels[1],
                    durationMs=len(full)*1000//22050, leadInMs=onset*1000//11025,
                    full=fingerprint(full), backing=fingerprint(mix([r for r in ("song", "rhythm") if r in stems])),
                    preview=fingerprint(stems["preview"].read_bytes()) if "preview" in stems else "")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("game", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--decoder", required=True, type=Path)
    parser.add_argument("--ffmpeg", default="ffmpeg")
    parser.add_argument("--scratch", required=True, type=Path)
    args = parser.parse_args()
    args.scratch.mkdir(parents=True, exist_ok=True)
    data = args.game / "DATA"
    qb = (data / "PAK/qb.pab.xen").read_bytes()
    jobs = []
    for bank in sorted((data / "MUSIC").glob("*.fsb.xen")):
        name = bank.name.split(".")[0].lower()
        if name.startswith(("tutorial", "synctest")) or name == "mutetest":
            continue
        labels = metadata(qb, name)
        if not labels:
            raise ValueError("Missing song metadata: " + name)
        jobs.append((bank, labels))
    with concurrent.futures.ThreadPoolExecutor(max_workers=3) as pool:
        songs = list(pool.map(lambda job: bank_index(*job, args), jobs))
    args.output.parent.mkdir(parents=True, exist_ok=True)
    tmp = args.output.with_suffix(".tmp")
    tmp.write_text(json.dumps(songs, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")
    tmp.replace(args.output)
    print("Indexed", len(songs), "playable song banks")


if __name__ == "__main__":
    main()
