"""Restore exact build inputs from a pinned repository revision."""
import argparse
from concurrent.futures import ThreadPoolExecutor
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import tempfile
import time
from urllib.error import HTTPError, URLError
from urllib.parse import quote
from urllib.request import urlopen

LOCK = Path(__file__).with_name("build-inputs.json")
ROOT = Path(__file__).resolve().parents[2]


def digest(path):
    with path.open("rb") as data:
        return hashlib.file_digest(data, "sha256").hexdigest()


def restore(root, base, item, revision=None):
    path = (root / item["path"]).resolve()
    if not path.is_relative_to(root):
        raise ValueError(f"Input path escapes the destination: {item['path']}")
    if path.is_file() and digest(path) == item["sha256"]:
        return
    path.parent.mkdir(parents=True, exist_ok=True)
    url = base + quote(item["source"])
    with tempfile.TemporaryDirectory(dir=path.parent) as temp:
        downloaded = Path(temp) / path.name
        if revision is not None:
            # Read the original bytes without checkout filters or line-ending conversion.
            with downloaded.open("wb") as data:
                subprocess.run(["git", "cat-file", "blob", revision + ":" + item["source"]],
                               cwd=ROOT, stdout=data, check=True)
        else:
            download(url, downloaded)
        if digest(downloaded) != item["sha256"]:
            raise ValueError(f"Build input checksum mismatch: {item['path']}")
        downloaded.replace(path)


def download(url, downloaded):
    for attempt in range(4):
        try:
            with urlopen(url, timeout=90) as response, downloaded.open("wb") as data:
                shutil.copyfileobj(response, data)
            return
        except (URLError, TimeoutError) as error:
            if isinstance(error, HTTPError) and error.code not in (408, 429, 500, 502, 503, 504):
                raise
            if attempt == 3:
                raise
            time.sleep(2 ** attempt)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("profile", choices=("windows", "android", "apple", "all"))
    parser.add_argument("--root", type=Path, default=ROOT)
    parser.add_argument("--from-git", action="store_true", help="Read the pinned commit from local Git history instead of downloading files")
    args = parser.parse_args()
    root = args.root.resolve()
    lock = json.loads(LOCK.read_text(encoding="utf-8"))
    base = f"https://raw.githubusercontent.com/{lock['repository']}/{lock['commit']}/"
    entries = [item for item in lock["files"] if args.profile == "all" or args.profile in item["profiles"]]
    with ThreadPoolExecutor(max_workers=4) as executor:
        revision = lock["commit"] if args.from_git else None
        list(executor.map(lambda item: restore(root, base, item, revision), entries))
    print(f"Verified {len(entries)} {args.profile} build inputs.")


if __name__ == "__main__":
    main()
