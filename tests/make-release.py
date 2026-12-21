#!/usr/bin/env python3
"""Prepare the release manifest. Only publish after reviewing and testing the UI."""
import hashlib, json, pathlib, re, sys
root = pathlib.Path(__file__).resolve().parent.parent
if len(sys.argv) not in (2,3) or not re.fullmatch(r"\d{1,5}\.\d{1,5}\.\d{1,5}",sys.argv[1]):
    raise SystemExit("Usage: python tests/make-release.py VERSION [MINIMUM_HOST]")
version = sys.argv[1]
host = sys.argv[2] if len(sys.argv) == 3 else "1.0.0"
if not re.fullmatch(r"\d{1,5}\.\d{1,5}\.\d{1,5}",host):
    raise SystemExit("Invalid host version")
data = (root / "releases" / version / "index.html").read_bytes()
if len(data) > 4*1024*1024: raise SystemExit("Interface exceeds size limit")
manifest = {"version": version, "minimumHost": host, "sha256": hashlib.sha256(data).hexdigest()}
(root/"release.json").write_text(json.dumps(manifest,indent=2)+"\n",encoding="utf-8")
print(manifest)
