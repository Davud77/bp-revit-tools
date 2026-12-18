import json
import urllib.request
from urllib.error import URLError
from time import monotonic
from pathlib import Path
from .jsonio import write_json


class ApiError(RuntimeError):
    def __init__(self, message, *, command=None, code=None):
        super().__init__(message)
        self.command = command
        self.code = code


# Only positional, read-only commands. Window changes and IFC writes are never replayed.
POSITIONAL = {
    'GetDetailsOfElements': 'detailsOfElements',
    'GetDimensionData': 'dimensionsData',
    'GetIFCIdsOfElements': 'elementIFCIds',
    'GetAllPropertyIdsOfElements': 'propertyIdsOfElements',
    'GetPropertyValuesOfElements': 'propertyValuesForElements',
    'GetClassificationsOfElements': 'elementClassifications',
    'GetIFCPropertiesOfElements': 'elementIFCProperties',
}


def read_batches(command, items, size, fetch, limits=None, timeout=None):
    """Only advance after success. A failed read cannot silently shift rows onto other GUIDs."""
    if size < 1:
        raise ValueError('Invalid read batch size')
    cursor = failures = 0
    while cursor < len(items):
        limit = limits.get(command, size) if limits is not None else size
        batch = items[cursor:cursor+min(limit, size)]
        start = monotonic()
        try:
            data = fetch(batch)
        except (TimeoutError, URLError) as exc:
            if isinstance(exc, URLError) and not isinstance(exc.reason, TimeoutError):
                raise
            failures += 1
            if failures >= 3:
                raise TimeoutError(f'{command}: Archicad не ответил после трёх попыток. '
                                   f'Пакет из {len(batch)} элементов. Проверьте активный PLN и окна Archicad.') from exc
            size = max(1, len(batch)//2)
            if limits is not None:
                limits[command] = size
            print(f'{command}: тайм-аут, повтор с пакетом из {size} элементов', flush=True)
            continue
        failures = 0
        if timeout and len(batch)>1 and monotonic()-start > timeout*0.6:
            size = max(1,len(batch)//2)
            if limits is not None:
                limits[command] = size
            print(f'{command}: медленный ответ, следующий пакет до {size} элементов', flush=True)
        cursor += len(batch)
        yield batch, data
        del data


class TapirClient:
    """Read-only commands, serial requests; every response is archived before parsing."""
    def __init__(self, port=19723, archive=None, timeout=180, resume=False, cache_commands=None):
        self.url = f'http://127.0.0.1:{port}'
        self.timeout = timeout
        self.archive = Path(archive) if archive else None
        self.sequence = 0
        self.cache = {}
        self.batch_limits = {}
        self.last_archive = None
        if self.archive:
            self.archive.mkdir(parents=True, exist_ok=True)
            for path in self.archive.glob('*.json'):
                self.sequence = max(self.sequence, int(path.name.split('_')[0]))
                if resume and (cache_commands is None or path.stem.partition('_')[2] in cache_commands):
                    item = json.loads(path.read_text(encoding='utf-8'))
                    if item['response'].get('succeeded'):
                        self.cache[json.dumps(item['request'], sort_keys=True)] = path
                    del item

    def call(self, command, parameters=None, tapir=True):
        key = POSITIONAL.get(command)
        items = (parameters or {}).get('elements')
        if not key or not items:
            return self._call(command, parameters, tapir)

        def fetch(batch):
            return self._call(command, dict(parameters, elements=batch), tapir)

        rows = []
        for batch, data in read_batches(command, items, len(items), fetch, self.batch_limits, self.timeout):
            if len(batch) == len(items):
                return data
            rows.extend(row for _, row in aligned(data, key, batch))
        return {key: rows}

    def _call(self, command, parameters=None, tapir=True):
        if tapir:
            payload = {'command': 'API.ExecuteAddOnCommand', 'parameters': {
                'addOnCommandId': {'commandNamespace': 'TapirCommand', 'commandName': command}}}
            if parameters is not None:
                payload['parameters']['addOnCommandParameters'] = parameters
        else:
            payload = {'command': 'API.' + command}
            if parameters is not None:
                payload['parameters'] = parameters
        cache_key = json.dumps(payload, sort_keys=True)
        self.last_archive = self.cache.get(cache_key) if command not in ('GetProjectInfo', 'GetStories', 'GetProductInfo', 'GetAddOnVersion') else None
        result = None
        if self.last_archive:
            with self.last_archive.open(encoding='utf-8') as stream:
                result = json.load(stream)['response']
        if result is None:
            request = urllib.request.Request(self.url, data=json.dumps(payload).encode('utf-8'),
                                             headers={'Content-Type': 'application/json'})
            try:
                with urllib.request.urlopen(request, timeout=self.timeout) as response:
                    result = json.loads(response.read())
            except (TimeoutError, URLError) as exc:
                if isinstance(exc, URLError) and not isinstance(exc.reason, TimeoutError):
                    raise
                raise TimeoutError(f'{command}: Archicad не ответил за {self.timeout} с.') from exc
            self.sequence += 1
            if self.archive:
                path = self.archive / f'{self.sequence:06d}_{command}.json'
                write_json(path, {'request': payload, 'response': result}, compact=True)
                self.last_archive = path
        if result.get('succeeded') is not True:
            error = result.get('error', result)
            raise ApiError(f'{command}: {error}', command=command,
                           code=error.get('code') if isinstance(error, dict) else None)
        body = result.get('result', {})
        if tapir:
            body = body.get('addOnCommandResponse', {})
        if 'error' in body:
            error = body['error']
            raise ApiError(f'{command}: {error}', command=command,
                           code=error.get('code') if isinstance(error, dict) else None)
        return body


def chunks(items, size):
    for start in range(0, len(items), size):
        yield items[start:start+size]


def aligned(response, key, inputs):
    """Tapir responses are positional, including errors. Never filter before zipping."""
    rows = response.get(key)
    if not isinstance(rows, list) or len(rows) != len(inputs):
        raise ApiError(f'{key}: response count differs from request ({len(inputs)})')
    return zip(inputs, rows)
