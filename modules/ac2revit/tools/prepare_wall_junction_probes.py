"""Prepare source sections for a readback-verified native Revit wall-junction repair."""
import argparse
from collections import defaultdict
import json
import math
from pathlib import Path
import sys

import ifcopenshell
import ifcopenshell.geom
import numpy as np
from shapely.geometry import LineString
from shapely.ops import polygonize, unary_union

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "exporter"))
from ac2r.jsonio import file_sha256
from ifc_coordinates import apply_frame, infer_frame
from prepare_column_bodies import body_products
from source_ifc import SourceIfcIndex


def lines(geometry):
    if geometry.geom_type == "LineString" and not geometry.is_empty:
        yield geometry
    elif geometry.geom_type in ("MultiLineString", "GeometryCollection"):
        for part in geometry.geoms:
            yield from lines(part)


def cross_section(parts, elevation):
    regions = []
    for triangles in parts:
        edges = []
        active = triangles[(triangles[:, :, 2].min(axis=1) < elevation) &
                           (triangles[:, :, 2].max(axis=1) > elevation)]
        for triangle in active:
            points = []
            for a, b in zip(triangle, np.roll(triangle, -1, axis=0)):
                if (a[2] < elevation) == (b[2] < elevation):
                    continue
                point = a + (b - a) * ((elevation - a[2]) / (b[2] - a[2]))
                points.append(tuple(np.round(point[:2], 6)))
            if len(points) == 2 and points[0] != points[1]:
                edges.append(LineString(points))
        network = unary_union(edges)
        edges = [edge for line in lines(network) for edge in zip(line.coords, list(line.coords)[1:])]
        for polygon in polygonize(network):
            x, y = polygon.representative_point().coords[0]
            crossings = sum((a[1] > y) != (b[1] > y) and
                            a[0] + (b[0] - a[0]) * (y - a[1]) / (b[1] - a[1]) > x
                            for a, b in edges)
            if crossings % 2:
                regions.append(polygon)
    return unary_union(regions)


def source_end(wall, end):
    point = wall["payload"]["curve"]["start" if end == 0 else "end"]
    return np.array([point["x"], point["y"]])


def probe_rows(wall, triangles, connection_points, world_position):
    start, finish = source_end(wall, 0), source_end(wall, 1)
    wall_length = np.linalg.norm(finish - start)
    if wall_length < .06:
        raise ValueError("Wall is shorter than 60 mm")
    direction = (finish - start) / wall_length
    normal = np.array([-direction[1], direction[0]])
    vertices = np.concatenate(triangles).reshape(-1, 3)
    along_across = (vertices[:, :2] - start) @ np.stack((direction, normal), axis=-1)
    low, high = along_across.min(axis=0), along_across.max(axis=0)
    base, top = vertices[:, 2].min(), vertices[:, 2].max()
    if top - base < .08 or high[1] - low[1] < .02:
        raise ValueError("IFC body is too small for stable sections")

    sample_positions = [0., wall_length]
    sample_positions.extend(float((p - start) @ direction) for p in connection_points
                            if abs((p - start) @ normal) <= .55)
    windows = []
    for position in sorted(sample_positions):
        left = max(position - .55, min(-.15, low[0] - .12))
        right = min(position + .55, max(wall_length + .15, high[0] + .12))
        if right - left < .02:
            continue
        if windows and left < windows[-1][1]:
            windows[-1][1] = max(windows[-1][1], right)
        else:
            windows.append([left, right])

    lateral_low, lateral_high = low[1] - .07, high[1] + .07
    count = max(12, math.ceil((lateral_high - lateral_low) / .024))
    if count > 100:
        raise ValueError("Unexpected IFC wall thickness")
    spacing = (lateral_high - lateral_low) / count
    sections = []
    for fraction in (.20, .44, .68):
        z = round(base + (top - base) * fraction + .0011, 6)
        body = cross_section(triangles, z)
        if body.area >= .000001:
            sections.append((z, body))
    if not sections:
        raise ValueError("No usable IFC wall sections")
    probes = []
    for z, body in sections:
        for across in lateral_low + (np.arange(count) + .5) * spacing:
            for left, right in windows:
                begin = start + direction * left + normal * across
                end = start + direction * right + normal * across
                expected = []
                for line in lines(body.intersection(LineString((begin, end)))):
                    a, b = sorted(float((np.array(p) - begin) @ direction)
                                  for p in (line.coords[0], line.coords[-1]))
                    if b - a > 1e-7:
                        expected.append([max(a, 0), min(b, right - left)])
                wx, wy, wz = world_position(begin, z)
                vx, vy, _ = world_position(end, z)
                probes.append([wx, wy, wz, vx, vy, spacing / len(sections), expected])
    return dict(axis=[world_position(p, 0)[:2] for p in (start, finish)],
                targetSpan=[float(low[0]), float(high[0])], probes=probes)


def prepare(manifest_path, ifc_path):
    manifest = json.loads(manifest_path.read_bytes())
    model = ifcopenshell.open(str(ifc_path))
    identities = SourceIfcIndex(manifest, model)
    frame = infer_frame(manifest, model)
    transform = manifest["coordinates"]["transform"]
    shift = transform["translation"]
    angle = transform["rotationRadians"]
    c, s = math.cos(angle), math.sin(angle)

    def world_position(point, z):
        x, y = point
        return [float(c * x - s * y + shift["x"]),
                float(s * x + c * y + shift["y"]), z + shift["z"]]

    walls = {key: row for key, row in identities.sources.items() if row["kind"] == "Wall"}
    points = defaultdict(list)
    neighbors = defaultdict(set)
    for key, wall in walls.items():
        if wall["payload"].get("curve", {}).get("kind") != "line":
            continue
        for link in wall.get("wallConnections", []):
            other = link["targetGuid"].upper()
            if other not in walls:
                continue
            neighbors[key].add(other)
            neighbors[other].add(key)
            end = link.get("ownerEnd")
            if end in (0, 1):
                position = source_end(wall, end)
            elif link["relation"] == "connectedToReferenceLine" and walls[other]["payload"].get("curve", {}).get("kind") == "line":
                position = source_end(walls[other], 0 if link["targetWithBeginPoint"] else 1)
            else:
                continue
            points[key].append(position)
            points[other].append(position)

    settings = ifcopenshell.geom.settings()
    settings.set("use-world-coords", True)
    settings.set("mesher-linear-deflection", .00025)
    settings.set("disable-opening-subtractions", False)
    rows, skipped = [], []
    for key, wall in walls.items():
        try:
            if wall["payload"].get("curve", {}).get("kind") != "line":
                raise ValueError("Straight wall required")
            match = identities.matches(wall)
            if len(match) != 1 or not match[0].is_a("IfcWall"):
                raise ValueError("Unique source IFC wall unavailable")
            triangles = []
            for part in body_products(match[0], source_owner=identities.source_guid, owner_key=key):
                shape = ifcopenshell.geom.create_shape(settings, part)
                vertices = np.asarray(shape.geometry.verts).reshape(-1, 3)
                faces = np.asarray(shape.geometry.faces).reshape(-1, 3)
                if len(vertices) and len(faces):
                    triangles.append(apply_frame(vertices, frame)[faces])
            if not triangles:
                raise ValueError("No IFC wall body")
            rows.append(dict(key=key, neighbors=sorted(neighbors[key]),
                             **probe_rows(wall, triangles, points[key], world_position)))
        except (ValueError, RuntimeError, KeyError, TypeError) as error:
            skipped.append(dict(key=key, reason=str(error)))
    return dict(format="ac2r.wall-junction-probes/1", projectId=manifest["source"]["projectId"],
                ifcPath=str(ifc_path.resolve()), ifcHash=file_sha256(ifc_path), walls=rows, skipped=skipped)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--manifest", type=Path, required=True)
    parser.add_argument("--ifc", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    result = prepare(args.manifest, args.ifc)
    with args.out.open("x", encoding="utf-8") as stream:
        json.dump(result, stream, ensure_ascii=False, separators=(",", ":"))
    print(f'{len(result["walls"])} source walls prepared; {len(result["skipped"])} unavailable')

