"""Prints the per-level results of a k6 HTML report (K6_WEB_DASHBOARD_EXPORT).

The report stores its data as gzip-compressed, base64-encoded event lines: metric definitions,
then a snapshot of every metric each period (10 s). This script groups the snapshots by the
number of active shoppers, so each load level gets one row.

    python loadtest/summarize_report.py loadtest/results/report.html

Without Python, through Docker:

    docker run --rm -v "${PWD}\\loadtest:/l" python:3.13-alpine python /l/summarize_report.py /l/results/report.html

Percentiles are per 10-second snapshot, so these approximate the exact per-level values in k6's
text summary: Median and p95 are the medians of the snapshots' values (robust to one bad window),
and p99 (worst) is the highest snapshot p99, which shows the spikes. Snapshots at the edges of a
level, while shoppers start or stop, are skipped.
"""
import base64
import gzip
import json
import re
import statistics
import sys


def events(path):
    html = open(path, encoding="utf-8").read()
    match = re.search(r'<script id="data"[^>]*>\s*([A-Za-z0-9+/=]+)', html)
    if not match:
        sys.exit(f"{path}: no k6 report data found")
    for line in gzip.decompress(base64.b64decode(match.group(1))).decode().splitlines():
        if line.strip():
            yield json.loads(line)


def snapshots(path):
    """Yields each snapshot as {metric name: {aggregate: value}}."""
    aggregates, metrics, names = {}, {}, []
    for event in events(path):
        kind, data = event["event"], event["data"]
        if kind == "param":
            aggregates = data["aggregates"]
        elif kind == "metric":
            metrics.update(data)
            names = sorted(metrics)
        elif kind == "snapshot":
            row = {}
            for name, values in zip(names, data):
                keys = aggregates.get(metrics[name].get("type"), [])
                row[name] = dict(zip(keys, values))
            yield row


def main(path):
    levels = {}
    for s in snapshots(path):
        vus = int(s.get("vus", {}).get("value") or 0)
        reqs = s.get("http_reqs", {})
        # Setup runs as one VU; skip it, idle periods, and snapshots without traffic.
        if vus <= 1 or not reqs.get("count"):
            continue
        levels.setdefault(vus, []).append(s)

    # A level is a plateau: keep the VU counts seen in at least three snapshots, and drop the
    # first and last snapshot of each, which straddle the start and the graceful stop.
    rows = []
    for vus, snaps in sorted(levels.items()):
        if len(snaps) < 3:
            continue
        core = snaps[1:-1]
        duration = [x["http_req_duration"] for x in core]
        rows.append((
            vus,
            len(core) * 10,
            statistics.mean(x["http_reqs"]["rate"] for x in core),
            statistics.median(d["med"] for d in duration),
            statistics.median(d["p(95)"] for d in duration),
            max(d["p(99)"] for d in duration),
            statistics.mean(x.get("http_req_failed", {}).get("rate", 0) for x in core) * 100,
        ))

    if not rows:
        sys.exit("no load levels found in the report")
    print(f"{'Shoppers':>8} {'Measured':>9} {'Req/s':>7} {'Median':>9} {'p95':>9} {'p99 (worst)':>12} {'Errors':>7}")
    for vus, seconds, rate, med, p95, p99, failed in rows:
        print(f"{vus:>8} {seconds:>8}s {rate:>7.0f} {med:>7.1f}ms {p95:>7.1f}ms {p99:>10.1f}ms {failed:>6.2f}%")


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    main(sys.argv[1])
