"""Compare native wall sections with a Graphisoft RVT export in the same coordinate frame."""

import argparse
from collections import Counter, defaultdict
from copy import deepcopy
import json
import math
from pathlib import Path

import numpy as np
from shapely.geometry import Point
from shapely.ops import unary_union

from prepare_wall_junction_probes import cross_section, file_sha256, probe_rows, source_end


def load(path):
    return [json.loads(row) for row in path.read_text(encoding="utf-8-sig").splitlines()]


def bounds(row):
    return np.array([row["boundsMinMeters"], row["boundsMaxMeters"]], dtype=float)


def deviation(a, b):
    return float(np.max(np.abs(bounds(a) - bounds(b))))


def choose_matches(imported, reference, source):
    by_mark = defaultdict(list)
    for row in reference:
        by_mark[row["name"].strip()].append(row)

    candidates = {}
    for row in imported:
        mark = source.get(row["sourceGuid"].upper(), {}).get("mark", "").strip()
        if not mark or row["geometryStatus"] != "extracted":
            continue
        ranked = sorted(
            (deviation(row, ref), ref["elementId"], ref)
            for ref in by_mark[mark] if ref["geometryStatus"] == "extracted"
        )
        # The Graphisoft export can regenerate IFC GUIDs and repeat marks.
        # Accept only a unique nearby body in the same elevation range.
        if ranked and ranked[0][0] <= 0.6 and (
            len(ranked) == 1 or ranked[1][0] - ranked[0][0] > 0.08
        ):
            candidates[row["elementId"]] = ranked[0][2]
    uses = Counter(row["elementId"] for row in candidates.values())
    return {key: row for key, row in candidates.items() if uses[row["elementId"]] == 1}


def measure(row, ref, element, transform):
    low, high = np.maximum(bounds(row)[0], bounds(ref)[0]), np.minimum(bounds(row)[1], bounds(ref)[1])
    if high[2] - low[2] < 0.08:
        return []
    curve = element["payload"].get("curve")
    if not curve:
        return []
    angle = transform["rotationRadians"]
    c, s = math.cos(angle), math.sin(angle)
    shift = transform["translation"]
    zones = []
    for end in ("start", "end"):
        x, y = (curve[end][axis] for axis in ("x", "y"))
        zones.append(Point(c*x - s*y + shift["x"], s*x + c*y + shift["y"]).buffer(0.55))
    ends = unary_union(zones)
    a, b = (np.asarray(item["vertices"])[np.asarray(item["faces"])] for item in (row, ref))
    samples = []
    for fraction in (0.2, 0.44, 0.68):
        elevation = float(low[2] + (high[2] - low[2]) * fraction + 0.0011)
        actual, expected = (cross_section([mesh], elevation) for mesh in (a, b))
        if actual.is_empty and expected.is_empty:
            continue
        missing = expected.difference(actual)
        excess = actual.difference(expected)
        samples.append(dict(zMeters=elevation, missingM2=missing.area, excessM2=excess.area,
                            endDifferenceM2=missing.intersection(ends).area + excess.intersection(ends).area))
    return samples


def compare(manifest, imported, reference):
    source = {e["sourceGuid"].upper(): e for e in manifest["elements"] if e["kind"] == "Wall"}
    matches = choose_matches(imported, reference, source)
    rows = []
    for row in imported:
        element = source.get(row["sourceGuid"].upper())
        ref = matches.get(row["elementId"])
        result = dict(importedId=row["elementId"], sourceGuid=row["sourceGuid"],
                      mark=element["mark"] if element else "")
        if ref is None:
            rows.append(dict(result, status="unmatched"))
            continue
        samples = measure(row, ref, element, manifest["coordinates"]["transform"])
        difference = max((p["endDifferenceM2"] for p in samples), default=None)
        status = "notMeasured" if difference is None else "endDifference" if difference > 0.002 else "withinSampleTolerance"
        rows.append(dict(result, referenceId=ref["elementId"], status=status,
                         boundsDifferenceMeters=deviation(row, ref), maximumEndDifferenceM2=difference, samples=samples))
    summary = dict(imported=len(imported), reference=len(reference), matched=len(matches),
                   statuses=dict(Counter(row["status"] for row in rows)),
                   sampleToleranceM2=0.002, endpointRadiusMeters=0.55)
    return {"summary": summary, "walls": rows}


def make_probes(manifest, imported, reference, reference_path):
    walls = {e["sourceGuid"].upper(): deepcopy(e) for e in manifest["elements"] if e["kind"] == "Wall"}
    matches = choose_matches(imported, reference, walls)
    transform = manifest["coordinates"]["transform"]
    angle = transform["rotationRadians"]
    c, s = math.cos(angle), math.sin(angle)
    shift = transform["translation"]
    for element in walls.values():
        curve = element["payload"].get("curve", {})
        if curve.get("kind") != "line":
            continue
        for end in ("start", "end"):
            x, y = curve[end]["x"], curve[end]["y"]
            curve[end].update(x=c*x-s*y+shift["x"], y=s*x+c*y+shift["y"])
    connections = defaultdict(set)
    for key, element in walls.items():
        for link in element.get("wallConnections", []):
            other = link["targetGuid"].upper()
            if other in walls:
                connections[key].add(other)
                connections[other].add(key)
    rows, skipped = [], []
    for row in imported:
        key = row["sourceGuid"].upper()
        element, ref = walls.get(key), matches.get(row["elementId"])
        try:
            if not element or not ref or element["payload"].get("curve", {}).get("kind") != "line":
                raise ValueError("Unambiguous reference body and straight source axis required")
            positions = [source_end(walls[n], i) for n in connections[key] for i in (0, 1)
                         if walls[n]["payload"].get("curve", {}).get("kind") == "line"]
            triangles = np.asarray(ref["vertices"], dtype=float)[np.asarray(ref["faces"])]
            probes = probe_rows(element, [triangles], positions, lambda p, z: [float(p[0]), float(p[1]), float(z)])
            rows.append(dict(key=key, neighbors=sorted(connections[key]), **probes))
        except (ValueError, KeyError, IndexError) as error:
            skipped.append(dict(key=key, reason=str(error)))
    return dict(format="ac2r.wall-junction-probes/1", projectId=manifest["source"]["projectId"],
                referenceRvtPath=str(reference_path.resolve()), referenceRvtHash=file_sha256(reference_path),
                walls=rows, skipped=skipped)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--manifest", required=True, type=Path)
    parser.add_argument("--imported", required=True, type=Path)
    parser.add_argument("--reference", required=True, type=Path)
    parser.add_argument("--out", required=True, type=Path)
    parser.add_argument("--reference-rvt", type=Path)
    parser.add_argument("--probes-out", type=Path)
    args = parser.parse_args()
    if (args.reference_rvt is None) != (args.probes_out is None):
        parser.error("--reference-rvt and --probes-out are required together")
    manifest, imported, reference = json.loads(args.manifest.read_bytes()), load(args.imported), load(args.reference)
    result = compare(manifest, imported, reference)
    with args.out.open("x", encoding="utf-8") as output:
        json.dump(result, output, indent=2, ensure_ascii=False)
    print(json.dumps(result["summary"], ensure_ascii=False))
    if args.probes_out:
        probes = make_probes(manifest, imported, reference, args.reference_rvt)
        with args.probes_out.open("x", encoding="utf-8") as output:
            json.dump(probes, output, separators=(",", ":"), ensure_ascii=False)
        print(f'{len(probes["walls"])} probe sets, {len(probes["skipped"])} unavailable')
