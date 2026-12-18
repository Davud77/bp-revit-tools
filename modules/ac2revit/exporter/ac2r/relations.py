"""Optional, positional relation reads. Only a timeout may trigger smaller requests."""
from urllib.error import URLError
from time import monotonic

from .client import ApiError, aligned
from .normalize import guid

KINDS = ('Wall', 'Door', 'Window', 'Zone', 'Beam', 'Roof', 'Shell', 'Skylight')


def restore_relations(folder, by_id):
    """Older exports mixed categories in one request, so match each row by its original GUID."""
    from .recover import read, body
    restored = set()
    for path in sorted(folder.glob('*_GetRelationsOfElements.json')):
        item = read(path)
        request = item['request']
        params = request['parameters']
        if (request['command'] != 'API.ExecuteAddOnCommand' or
                params['addOnCommandId'] != dict(commandNamespace='TapirCommand', commandName='GetRelationsOfElements')):
            raise ValueError('Некорректная команда в архиве: '+path.name)
        args = params['addOnCommandParameters']
        try:
            pairs = aligned(body(item), 'relations', args['elements'])
        except ApiError:
            continue
        for element, relation in pairs:
            key = guid(element['elementId'])
            if key not in by_id:
                raise ValueError('Связь вне сохранённой модели: '+key)
            kind = by_id[key]['type']
            if kind not in KINDS or args.get('otherElementType') != ('Wall' if kind == 'Wall' else None):
                raise ValueError('Не совпадает тип связи: '+key)
            by_id[key]['relations'] = relation
            restored.add(key)
    print('Связи из архива:', len(restored), flush=True)


def capture_relations(api, ids, by_id, batch_size, warnings):
    def warn(message):
        warnings.append(message)
        print('WARNING', message, flush=True)

    groups = {kind: [] for kind in KINDS}
    for item in ids:
        row = by_id[guid(item['elementId'])]
        if row.get('type') in groups and 'relations' not in row:
            groups[row['type']].append(item)
    for kind, items in groups.items():
        size = min(batch_size, 5 if kind == 'Zone' else 100)
        start = consecutive = 0
        while start < len(items):
            batch = items[start:start+size]
            params = {'elements': batch}
            if kind == 'Wall':
                params['otherElementType'] = 'Wall'
            label = f'GetRelationsOfElements {kind} {start+1}–{start+len(batch)} / {len(items)}'
            print('Связи:', label, flush=True)
            began = monotonic()
            try:
                response = api.call('GetRelationsOfElements', params)
            except (TimeoutError, URLError) as exc:
                if isinstance(exc, URLError) and not isinstance(exc.reason, TimeoutError):
                    raise
                consecutive += 1
                if consecutive >= 3:
                    warn(f'{label}: три тайм-аута подряд. Пропущены связи {len(items)-start} элементов {kind}, геометрия сохранена.')
                    break
                if len(batch) > 1:
                    size = len(batch)//2
                    warn(f'{label}: тайм-аут. Повтор с пакетом из {size} элементов.')
                    continue
                warn(f"{label}: тайм-аут. Пропущены связи GUID {guid(batch[0]['elementId'])}.")
            except ApiError as exc:
                warn(f'{label}: {exc}')
                consecutive = 0
            else:
                consecutive = 0
                if len(batch)>1 and monotonic()-began > getattr(api, 'timeout', 180)*0.6:
                    size = max(1, len(batch)//2)
                    print(f'{label}: медленный ответ. Следующий пакет до {size} элементов.', flush=True)
                if response:
                    for elem, relation in aligned(response, 'relations', batch):
                        by_id[guid(elem['elementId'])]['relations'] = relation
            start += len(batch)
        if items:
            print(f'Связи {kind}: обработано {start} / {len(items)}', flush=True)
