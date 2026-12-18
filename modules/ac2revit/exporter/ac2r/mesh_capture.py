"""Archive evaluated Archicad bodies with explicit element identities."""
from .client import ApiError, aligned, read_batches
from .jsonio import archive_reference
from .normalize import guid


def capture(api, snapshot, target, batch_size, kind='Mesh'):
    elements = [e for e in snapshot['elements'] if e.get('type') == kind]
    field = kind.lower() + 'Geometry'
    coverage = {'expected': len(elements), 'retrieved': 0, 'errors': 0, 'missing': 0,
                'coordinateSystem': 'Archicad world coordinates, metres'}
    snapshot[field + 'Coverage'] = coverage
    if not elements:
        return
    # A missing command on older Tapir must not abort unrelated model capture.
    try:
        api.call('ChangeWindow', {'windowType': '3DModel'})
        def fetch(batch):
            ids = [{'elementId': {'guid': e['sourceGuid']}} for e in batch]
            return ids, api.call('Get3DGeometryOfElements', {'elements': ids})
        for batch, (ids, response) in read_batches('Get3DGeometryOfElements', elements, batch_size, fetch,
                                                   timeout=getattr(api, 'timeout', None)):
            rows = list(aligned(response, 'geometries3D', ids))
            reference = archive_reference(api.last_archive, target,
                '/response/result/addOnCommandResponse/geometries3D')
            for n, (element, (_, geometry)) in enumerate(zip(batch, rows)):
                if 'error' in geometry or not geometry.get('bodies'):
                    element[field + 'Error'] = geometry.get('error', {'message': 'Empty evaluated ' + kind + ' geometry'})
                    coverage['errors'] += 1
                    continue
                element[field + 'Reference'] = dict(reference,
                    jsonPointer=reference['jsonPointer']+'/'+str(n),
                    sourceGuid=guid(ids[n]), coordinateSystem='ArchicadWorldMetres')
                coverage['retrieved'] += 1
                if kind != 'Mesh':
                    continue
                try:
                    from .terrain import prepare
                    element['terrain'] = prepare(geometry)
                except (ValueError, KeyError, TypeError, IndexError) as error:
                    element['terrainError'] = str(error)
                    snapshot['warnings'].append('Mesh '+element['sourceGuid']+': '+str(error))
    except (ApiError, ValueError, TypeError, KeyError) as error:
        snapshot['warnings'].append('Evaluated '+kind+' geometry unavailable: '+str(error))
    coverage['missing'] = coverage['expected']-coverage['retrieved']-coverage['errors']
