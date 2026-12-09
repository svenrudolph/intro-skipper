#!/usr/bin/env python3
# SPDX-FileCopyrightText: 2026 Sven Rudolph
# SPDX-License-Identifier: GPL-3.0-only
"""Adds one release to the fork's Jellyfin plugin repository manifest (docs/riven.md).

The plugin keeps upstream's GUID and name, so Jellyfin treats the fork as a newer build of the
same plugin. Versions are 12.0.8.N: N counts fork releases on top of upstream 12.0.8.0.
"""

import argparse
import datetime
import hashlib
import json
import pathlib
import re
import sys

GUID = "c83d86bb-a1e0-4c35-a113-e2101cf4ee6b"


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--zip", required=True, type=pathlib.Path, help="the plugin archive")
    parser.add_argument("--version", required=True, help="four-part version, e.g. 12.0.8.1")
    parser.add_argument("--target-abi", required=True, help="Jellyfin version, e.g. 12.4.0.0")
    parser.add_argument("--source-url", required=True, help="where Jellyfin downloads the archive")
    parser.add_argument("--changelog", default="", help="markdown changelog for this version")
    parser.add_argument("--manifest", type=pathlib.Path, help="existing manifest to extend; omitted starts a new one")
    parser.add_argument("--output", required=True, type=pathlib.Path)
    args = parser.parse_args()

    if not re.fullmatch(r"\d+\.\d+\.\d+\.\d+", args.version):
        parser.error(f"version must have four parts: {args.version}")
    if not re.fullmatch(r"\d+\.\d+\.\d+\.\d+", args.target_abi):
        parser.error(f"target ABI must have four parts: {args.target_abi}")

    checksum = hashlib.md5(args.zip.read_bytes()).hexdigest()  # Jellyfin verifies MD5
    entry = {
        "version": args.version,
        "changelog": args.changelog,
        "targetAbi": args.target_abi,
        "sourceUrl": args.source_url,
        "checksum": checksum,
        "timestamp": datetime.datetime.now(datetime.UTC).strftime("%Y-%m-%dT%H:%M:%SZ"),
    }

    if args.manifest and args.manifest.exists():
        manifest = json.loads(args.manifest.read_text(encoding="utf-8"))
    else:
        manifest = [{
            "guid": GUID,
            "name": "Intro Skipper",
            "description": "Intro Skipper with just-in-time analysis of Riven .strm episodes (fork).",
            "overview": "Fork of intro-skipper/intro-skipper: analyzes .strm episodes when an earlier episode plays.",
            "owner": "svenrudolph",
            "category": "General",
            "imageUrl": "https://raw.githubusercontent.com/intro-skipper/intro-skipper/12.0/images/logo.png",
            "versions": [],
        }]

    plugin = next((p for p in manifest if p.get("guid") == GUID), None)
    if plugin is None:
        print(f"manifest has no plugin {GUID}", file=sys.stderr)
        return 1
    if any(v["version"] == args.version for v in plugin["versions"]):
        print(f"version {args.version} is already in the manifest", file=sys.stderr)
        return 1

    plugin["versions"].insert(0, entry)
    args.output.write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    print(f"{args.output}: {args.version} ({checksum}), {len(plugin['versions'])} version(s)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
