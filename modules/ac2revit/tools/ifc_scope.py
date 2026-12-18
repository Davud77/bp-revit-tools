"""Preflight the Archicad window before a named-translator IFC save."""
from contextlib import contextmanager
from ac2r.client import aligned, chunks
from ac2r.normalize import guid
from export_options import KINDS

PHYSICAL = set(KINDS) - {'Dimension'}


def ids_of(rows):
    keys = {guid(e['elementId']) for e in rows}
    if '' in keys:
        raise ValueError('Archicad вернул пустой GUID в выделении.')
    return keys


def selected_ids(api):
    return ids_of(api.call('GetSelectedElements')['elements'])


def change(api, keys, add):
    field = 'addElementsToSelection' if add else 'removeElementsFromSelection'
    for batch in chunks(sorted(keys), 300):
        api.call('ChangeSelectionOfElements', {field:[{'elementId':{'guid':k}} for k in batch]})


def replace(api, current, wanted):
    change(api, current-wanted, False)
    change(api, wanted-current, True)
    return selected_ids(api)


def target_keys(manifest, kinds):
    keys = {e['sourceGuid'].upper() for e in manifest['elements']
            if e['kind'] != 'Dimension' and e['kind'] in kinds}
    if 'Grid' in kinds:
        keys.update(a['sourceGuid'].upper() for a in manifest.get('dimensionAnchors', []))
    return keys


def matching_plan(api, name):
    """Look at saved plans only. Never create, edit or delete Navigator items."""
    def plans(item):
        if item.get('type') == 'StoryItem' and guid(item.get('navigatorItemId')):
            yield {'navigatorItemId':item['navigatorItemId']}
        for child in item.get('children', []):
            yield from plans(child['navigatorItem'])

    tree = api.call('GetNavigatorItemTree', {'navigatorMapId':'PublicViewMap'})['navigatorItemTree']
    for batch in chunks(list(plans(tree)), 100):
        settings = api.call('GetViewSettings', {'navigatorItemIds':batch})
        for view, row in aligned(settings, 'viewSettings', batch):
            if row.get('layerCombination') == name:
                return view
    return None


def is_active(api, scope):
    return guid(api.call('GetCurrentLayerCombination').get('layerCombinationId')) == scope['guid'].upper()


def activate(api, project, scope, window="FloorPlan"):
    """Use the native active combination. GetCurrentLayerCombination is window-dependent."""
    current = api.call('GetCurrentWindowType').get('currentWindowType')
    if current == window and is_active(api, scope):
        return
    name = scope['name']
    if window != 'FloorPlan':
        raise ValueError('В 3D другая комбинация слоёв. IFC не записан.')
    plan = matching_plan(api, name)
    if api.call('GetProjectInfo') != project:
        raise ValueError('Перед переключением комбинации сменился проект Archicad.')
    if not plan and current != 'FloorPlan':
        # A layout may hide the already active combination on the working floor plan.
        api.call('ChangeWindow', {'windowType':'FloorPlan'})
        if api.call('GetCurrentWindowType').get('currentWindowType')=='FloorPlan' and is_active(api,scope):
            return
    if not plan:
        raise ValueError(f'Нет сохранённого плана с комбинацией «{name}». '
                         f'На плане Archicad выберите Документ → Слои → {name} и повторите экспорт. '
                         'Для автоматического переключения сохраните план с этой комбинацией в Карте видов.')
    print(f'Archicad — включаю комбинацию «{name}» через сохранённый план.', flush=True)
    result = api.call('ChangeWindow', plan)
    if (not result.get('success', result.get('succeeded', False))
            or api.call('GetCurrentWindowType').get('currentWindowType')!='FloorPlan'
            or not is_active(api,scope)):
        raise ValueError(f'Archicad не подтвердил комбинацию «{name}». Запись IFC отменена.')


@contextmanager
def export_scope(api, project, manifest, kinds, window="FloorPlan"):
    scope = manifest.get('source',{}).get('layerCombination')
    if scope:
        activate(api, project, scope, window)
        print(f"IFC — видимые элементы всех этажей, комбинация «{scope['name']}».", flush=True)
        yield 'VisibleElementsOnAllStories'
        return
    if PHYSICAL.issubset(kinds):
        yield 'EntireProject'
        return
    # Only the explicit all-layers + category subset mode needs a selection.
    wanted = target_keys(manifest, kinds)
    if not wanted:
        raise ValueError('Для IFC нет выбранных элементов модели. Проверьте категории.')
    print(f'IFC: проверка выделения {len(wanted)} элементов. Не меняйте окно Archicad.', flush=True)
    before = selected_ids(api)
    try:
        actual = replace(api, before, wanted)
        if actual != wanted:
            raise ValueError(f'Archicad не подтвердил выбор IFC. Недоступно {len(wanted-actual)}, лишних {len(actual-wanted)}. '
                             'Откройте план с нужной комбинацией слоёв и проверьте видимость элементов. Весь проект не выгружался.')
        yield 'SelectedElementsOnly'
    finally:
        if api.call('GetProjectInfo') != project:
            raise ValueError('Сменился PLN. Выделение другого проекта не изменялось.')
        if replace(api, selected_ids(api), before) != before:
            raise ValueError('Проверьте выделение в Archicad: исходный набор не удалось полностью восстановить.')
        print('IFC: выделение восстановлено',flush=True)
