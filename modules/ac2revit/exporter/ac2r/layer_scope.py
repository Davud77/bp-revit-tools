"""Saved Archicad layer combination resolved through attribute GUIDs, never current visibility."""
from .normalize import guid


def combinations(api):
    attributes = api.call('GetAttributesByType', {'attributeType': 'LayerCombination'})['attributes']
    return [{'guid': guid(row['attributeId']), 'name': row['name']} for row in attributes]


def read_scope(api, combination_id):
    layers = api.call('GetAttributesByType', {'attributeType': 'Layer'})['attributes']
    result = api.call('GetLayerCombinations', {'attributes': [{'attributeId': {'guid': combination_id}}]})
    rows = result['layerCombinations']
    if len(rows) != 1 or 'layerCombination' not in rows[0]:
        raise ValueError('Не удалось прочитать выбранную комбинацию слоёв Archicad.')
    combo = rows[0]['layerCombination']
    if guid(combo['attributeId']) != combination_id.upper():
        raise ValueError('Archicad вернул другую комбинацию слоёв.')
    states = {}
    for state in combo['layers']:
        key = guid(state['attributeId'])
        if not key or key in states or type(state['isHidden']) is not bool:
            raise ValueError('Некорректное состояние слоя в комбинации Archicad.')
        states[key] = state['isHidden']
    # Only layers with an explicit visible state are eligible.
    visible = sorted({row['index'] for row in layers if states.get(guid(row['attributeId'])) is False})
    if not visible:
        raise ValueError('В выбранной комбинации нет подтверждённых видимых слоёв.')
    return {'guid': combination_id.upper(), 'name': combo['name'], 'visibleLayerIndices': visible}


def partition_layers(api, ids, scope, batch_size=500):
    """Keep input order. Never treat a failed header as a hidden element."""
    from .client import chunks, aligned
    visible = set(scope['visibleLayerIndices'])
    selected, hidden = [], []
    for batch in chunks(ids, batch_size):
        result = api.call('GetDetailsOfElements', {'elements': batch, 'fields': ['layerIndex']})
        for item, row in aligned(result, 'detailsOfElements', batch):
            layer = row.get('layerIndex')
            if type(layer) is not int:
                raise ValueError('Не определён слой элемента '+guid(item['elementId'])+
                                 '. Отключите быстрое чтение и повторите экспорт.')
            (selected if layer in visible else hidden).append(item)
    return selected, hidden
