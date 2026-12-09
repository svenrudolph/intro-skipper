#!/usr/bin/env python3
# SPDX-FileCopyrightText: 2026 Sven Rudolph
# SPDX-License-Identifier: GPL-3.0-only
"""Removes the interim The Office intros written straight into Jellyfin's MediaSegments.

Before the Riven path existed, intros found over the Riven stream were written with a script
(homelab: lxcs/media/intro-detect/apply.py) under TheIntroDB's provider id. This removes exactly
those rows: Intro (Type 5), TheIntroDB's provider, an item of the plan, start and end equal to
the plan's values. TheIntroDB's own rows and outros are never touched.

Dry run by default; --apply deletes. Stop Jellyfin first and keep a copy of jellyfin.db.

By default a row is only removed once the episode has its own Intro Skipper intro, so no episode
loses its skip button. --include-unanalyzed also removes the others; TheIntroDB (with
RefreshAfterDays back at 30) or Intro Skipper fills them later.

Usage: python3 -I cleanup_interim_office_segments.py <jellyfin.db> <plan.tsv> [--apply] [--include-unanalyzed]
plan.tsv: key, item_id (32 hex), start_s, end_s, duration_s (the file apply.py was run with)
"""

import argparse
import hashlib
import sqlite3
import sys
import uuid

INTRO = 5
TICKS = 10_000_000
TOLERANCE_TICKS = TICKS // 100  # 10 ms: apply.py wrote int(seconds * 1e7)


def provider_id(name: str) -> str:
    # Jellyfin: name.ToLowerInvariant().GetMD5() over UTF-16, as a Guid ("N" format).
    return uuid.UUID(bytes_le=hashlib.md5(name.lower().encode("utf-16-le")).digest()).hex


THEINTRODB = provider_id("TheIntroDB")  # d1ce33724db9c7a10ea16fe98caf720f
INTRO_SKIPPER = provider_id("Intro Skipper")


def read_plan(path):
    plan = []
    with open(path, encoding="utf-8") as handle:
        for number, line in enumerate(handle, 1):
            fields = line.rstrip("\n").split("\t")
            if len(fields) < 4 or not fields[2]:
                continue  # header, or an episode without a confident intro (nothing was written)
            try:
                item = str(uuid.UUID(fields[1])).upper()
                start, end = round(float(fields[2]) * TICKS), round(float(fields[3]) * TICKS)
            except ValueError:
                if number == 1:
                    continue
                raise
            plan.append((fields[0], item, start, end))
    return plan


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("database")
    parser.add_argument("plan")
    parser.add_argument("--apply", action="store_true", help="delete; without it nothing changes")
    parser.add_argument("--include-unanalyzed", action="store_true", help="also remove rows of episodes Intro Skipper has not analyzed yet")
    args = parser.parse_args()

    plan = read_plan(args.plan)
    db = sqlite3.connect(args.database)
    found = kept = 0
    delete = []
    for key, item, start, end in plan:
        rows = db.execute(
            "select Id, StartTicks, EndTicks from MediaSegments where ItemId = ? and SegmentProviderId = ? and Type = ?",
            (item, THEINTRODB, INTRO),
        ).fetchall()
        interim = [r for r in rows if abs(r[1] - start) <= TOLERANCE_TICKS and abs(r[2] - end) <= TOLERANCE_TICKS]
        if not interim:
            continue
        found += len(interim)
        own = db.execute(
            "select count(*) from MediaSegments where ItemId = ? and SegmentProviderId = ? and Type = ?",
            (item, INTRO_SKIPPER, INTRO),
        ).fetchone()[0]
        if own == 0 and not args.include_unanalyzed:
            kept += len(interim)
            print(f"{key}: keep {start / TICKS:.1f}-{end / TICKS:.1f} s (no Intro Skipper intro yet)")
            continue
        for row in interim:
            print(f"{key}: {'delete' if args.apply else 'would delete'} {row[1] / TICKS:.1f}-{row[2] / TICKS:.1f} s")
            delete.append(row[0])

    if args.apply and delete:
        db.executemany("delete from MediaSegments where Id = ?", [(row_id,) for row_id in delete])
        db.commit()

    verb = "deleted" if args.apply else "would delete"
    print(f"{len(plan)} plan entries, {found} interim rows found, {len(delete)} {verb}, {kept} kept")
    if not args.apply:
        print("Dry run: nothing changed. Run again with --apply (Jellyfin stopped) to delete.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
