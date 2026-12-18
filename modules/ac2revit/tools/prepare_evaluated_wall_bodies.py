"""Prepare evaluated Archicad wall bodies for Revit verification."""
import argparse
from collections import defaultdict
import hashlib
import json
from pathlib import Path
import sys
from compare_archicad_geometry import triangulate

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'exporter'))
from ac2r.jsonio import write_json


def body_row(wall, geometry):
    bodies = []
    for body in geometry.get('bodies', []):
        vertices, faces = triangulate({'bodies': [body]})
        if vertices is None:
            raise ValueError('Empty evaluated wall body')
        points, lookup, indices = [], {}, []
        for triangle in vertices[faces]:
            face = []
            for point in triangle:
                vertex = tuple(map(float, point))
                if vertex not in lookup:
                    lookup[vertex] = len(points)
                    points.append(dict(zip('xyz', vertex)))
                face.append(lookup[vertex])
            indices.append(face)
        bodies.append({'vertices': points, 'faces': indices})
    if not bodies:
        raise ValueError(str(geometry.get('error', 'No evaluated source body')))
    return {'sourceGuid': wall['sourceGuid'], 'mark': wall['mark'], 'bodies': bodies}


def read_archive(data):
    params = data['request']['parameters']
    if params['addOnCommandId']['commandName'] != 'Get3DGeometryOfElements':
        raise ValueError('Expected archived Get3DGeometryOfElements request')
    ids = params['addOnCommandParameters']['elements']
    geometries = data['response']['result']['addOnCommandResponse']['geometries3D']
    if len(ids) != len(geometries):
        raise ValueError('Changed positional source response')
    return ids, geometries


def captured(manifest):
    m = json.loads(manifest.read_text(encoding='utf-8-sig'))
    root = manifest.resolve().parent
    groups, rows, unavailable = defaultdict(list), [], []
    for wall in (e for e in m['elements'] if e['kind'] == 'Wall'):
        ref = wall['raw'].get('wallGeometryReference')
        if ref:
            groups[ref['path']].append((wall, ref))
        else:
            unavailable.append({'sourceGuid': wall['sourceGuid'],
                'error': str(wall['raw'].get('wallGeometryError', 'Evaluated wall body not captured by this export'))})
    sources = []
    for relative, expected in groups.items():
        try:
            archive = (root / relative).resolve()
            if not archive.is_relative_to(root):
                raise ValueError('Wall body archive outside source export')
            raw = archive.read_bytes()
            digest = hashlib.sha256(raw).hexdigest()
            ids, geometries = read_archive(json.loads(raw))
            sources.append({'path': str(archive), 'sha256': digest})
        except (OSError, ValueError, TypeError, KeyError) as error:
            unavailable.extend({'sourceGuid': wall['sourceGuid'], 'error': str(error)} for wall, _ in expected)
            continue
        for wall, ref in expected:
            try:
                prefix = '/response/result/addOnCommandResponse/geometries3D/'
                pointer = ref['jsonPointer']
                if (ref['format'] != 'ac2r.raw-json/1' or ref['relativeTo'] != 'sourceExport'
                    or ref['coordinateSystem'] != 'ArchicadWorldMetres' or ref['sha256'] != digest
                    or ref['sourceGuid'].upper() != wall['sourceGuid'].upper()
                    or not pointer.startswith(prefix) or not pointer[len(prefix):].isdigit()):
                    raise ValueError('Invalid evaluated body reference or archive checksum')
                index = int(pointer[len(prefix):])
                if ids[index]['elementId']['guid'].upper() != wall['sourceGuid'].upper():
                    raise ValueError('Wall body request GUID differs from manifest')
                rows.append(body_row(wall, geometries[index]))
            except (ValueError, KeyError, TypeError, IndexError) as error:
                unavailable.append({'sourceGuid': wall['sourceGuid'], 'error': str(error)})
    return {'format': 'ac2r.evaluated-wall-bodies/1', 'projectId': m['source']['projectId'],
        'coordinates': m['coordinates'], 'sourceArchives': sources, 'elements': rows, 'unavailable': unavailable}


def prepare(manifest, archives):
    m = json.loads(manifest.read_text(encoding='utf-8-sig'))
    walls = {e['sourceGuid'].upper(): e for e in m['elements'] if e['kind'] == 'Wall'}
    rows, sources, unavailable = [], [], []
    seen = set()
    for archive in archives:
        raw = archive.read_bytes()
        sources.append({'path': str(archive.resolve()), 'sha256': hashlib.sha256(raw).hexdigest()})
        ids, geometries = read_archive(json.loads(raw))
        for identity, geometry in zip(ids, geometries):
            key = identity['elementId']['guid'].upper()
            if key not in walls or key in seen:
                raise ValueError('Foreign or duplicate source wall')
            seen.add(key)
            try:
                rows.append(body_row(walls[key], geometry))
            except (ValueError, KeyError, TypeError, IndexError) as error:
                unavailable.append({'sourceGuid': key, 'error': str(error)})
    return {'format': 'ac2r.evaluated-wall-bodies/1', 'projectId': m['source']['projectId'],
        'coordinates': m['coordinates'], 'sourceArchives': sources, 'elements': rows, 'unavailable': unavailable}


if __name__=='__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--manifest', type=Path, required=True)
    parser.add_argument('--archive', type=Path, action='append')
    parser.add_argument('--out', type=Path, required=True)
    args = parser.parse_args()
    result = prepare(args.manifest, args.archive) if args.archive else captured(args.manifest)
    write_json(args.out, result, compact=True)
    print('Prepared', len(result['elements']), 'walls; unavailable', len(result['unavailable']))
