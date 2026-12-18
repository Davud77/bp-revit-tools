"""Export deliverables and scope, separate from the immutable diagnostic source capture."""
import copy
import json
import shutil
from pathlib import Path
from ac2r.jsonio import write_json
from ac2r.normalize import digest

KINDS = ('Wall','Slab','Door','Window','Zone','Column','Beam','Object','Lamp','Roof',
         'Shell','Mesh','Morph','Stair','Railing','CurtainWall','Skylight','Opening','Grid','Dimension')


def selected_kinds(value=None):
    selected = list(KINDS) if value is None else list(dict.fromkeys(value))
    if not selected or set(selected)-set(KINDS):
        raise ValueError('Выберите хотя бы одну известную категорию экспорта.')
    return selected


def layer_manifest(manifest, keep_excluded_identities=False):
    scope = manifest.get('source', {}).get('layerCombination')
    if not scope:
        return manifest
    visible = set(scope['visibleLayerIndices'])
    elements = [e for e in manifest['elements'] if e['raw'].get('layerIndex') in visible]
    keys = {e['sourceGuid'] for e in elements}
    if not elements:
        raise ValueError(f"Комбинация «{scope['name']}» не содержит доступных элементов экспорта.")
    result = dict(manifest, elements=elements, dimensionAnchors=[a for a in manifest.get('dimensionAnchors', [])
                  if (a['layerIndex'] in visible if a.get('layerIndex') is not None else a['sourceGuid'] in keys)],
                  issues=[i for i in manifest.get('issues', []) if i.get('sourceGuid') in keys])
    if keep_excluded_identities:
        # Suppress independently identified hidden products encountered when traversing IFC parts.
        result['layerExcludedIdentities'] = manifest.get('layerExcludedIdentities', []) + [{'sourceGuid': e['sourceGuid'],
            'raw': {'ifcIdentifiers': e['raw'].get('ifcIdentifiers', {})}}
            for e in manifest['elements'] if e['sourceGuid'] not in keys]
    else:
        result.pop('layerExcludedIdentities', None)
    result.pop('manifestHash', None)
    result['manifestHash'] = digest(result)
    return result


def json_deliverable(manifest, selected, target):
    result = copy.deepcopy(layer_manifest(manifest))
    result['elements'] = [e for e in result['elements'] if e['kind'] in selected]
    selected_ids = {e['sourceGuid'] for e in result['elements']}
    for e in result['elements']:
        missing = set(e.get('dependencies', []))-selected_ids
        if missing:
            e.update(status='unsupported',reason='Хост исключён из экспорта; выберите его категорию: '+', '.join(sorted(missing)))
            e['contentHash']=digest({k:v for k,v in e.items() if k!='contentHash'})
    result['issues'] = [i for i in result.get('issues',[]) if i.get('sourceGuid') in selected_ids]
    result['source']['exportKinds']=list(selected)
    result.pop('manifestHash',None);result['manifestHash']=digest(result)
    write_json(target,result)
    write_json(target.parent/'mapping.json',dict(allowPartial=True,zoneMode='room',roomAreaToleranceSquareMeters=1.0,connectWalls=True,families={}))
    return result


def ifc_deliverable(manifest, selected, source, target):
    """Remove excluded physical products by exact identity; retain spatial containers and wall voids."""
    target.parent.mkdir(parents=True,exist_ok=True)
    scope = manifest.get('source', {}).get('layerCombination')
    # Legacy sessions can contain the whole PLN. Only bypass product filtering for a
    # completed native visible-layer save, never from the selected combination alone.
    proof = source.with_suffix('.scope.json')
    if scope and proof.is_file():
        audit = json.loads(proof.read_text(encoding='utf-8'))
        stat = source.stat()
        if (audit.get('extent')!='VisibleElementsOnAllStories' or audit.get('combination')!=scope
                or audit.get('size')!=stat.st_size or audit.get('mtime')!=stat.st_mtime_ns):
            raise ValueError('Состав или файл IFC изменился после записи Archicad.')
        shutil.copyfile(source,target)
        return dict(audit,filtered=False,native=True)
    if set(selected)==set(KINDS) and not scope:
        shutil.copyfile(source,target);return dict(filtered=False)
    import ifcopenshell
    import ifcopenshell.api.root
    from source_ifc import SourceIfcIndex
    print('Сверка состава IFC по идентификаторам Archicad',flush=True)
    model=ifcopenshell.open(str(source));index=SourceIfcIndex(manifest,model)
    keep=set();remove=set()
    scoped = layer_manifest(manifest)
    accepted = {e['sourceGuid'].upper() for e in scoped['elements'] if e['kind'] in selected}
    excluded = [e for e in manifest['elements'] if e['sourceGuid'].upper() not in accepted]
    excluded.extend(manifest.get('layerExcludedIdentities', []))
    excluded_products = {p.id() for e in excluded for p in index.matches(e)}
    unverified_grids=0
    def visit(product,owner,seen):
        if product.id() in seen:return
        seen.add(product.id())
        if product.id() in excluded_products:return
        own=index.source_guid(product)
        if own and own!=owner:return
        keep.add(product.id())
        for rel in getattr(product,'IsDecomposedBy',()):
            for child in rel.RelatedObjects:visit(child,owner,seen)
    for e in scoped['elements']:
        for product in index.matches(e):
            if e['sourceGuid'].upper() in accepted and (not product.is_a('IfcGrid') or 'Grid' in selected):
                visit(product,e['sourceGuid'].upper(),set())
    for product in model.by_type('IfcProduct'):
        if any(product.is_a(kind) for kind in ('IfcSite','IfcBuilding','IfcBuildingStorey')):continue
        if product.is_a('IfcOpeningElement') and (not scope or product.id() not in excluded_products):
            if any(rel.RelatingBuildingElement.id() in keep for rel in product.VoidsElements):continue
        if product.is_a('IfcGrid'):
            if not scope and 'Grid' in selected:continue
            if scope and 'Grid' in selected and product.id() not in keep:unverified_grids+=1
        if product.id() not in keep:remove.add(product.id())
    print(f'IFC: подтверждено {len(keep)}, дополнительных объектов транслятора {len(remove)}',flush=True)
    if not keep and (scope or selected):
        raise ValueError('В IFC не найдено ни одного выбранного элемента. Проверьте GUID и настройки транслятора.')
    if not remove:
        shutil.copyfile(source,target)
        return dict(filtered=True,removedProducts=0,keptProducts=len(model.by_type('IfcProduct')),
                    layerCombination=scope,unverifiedGridGroupsOmitted=unverified_grids)
    # remove_product can remove dependent openings; re-resolve ids before each deletion.
    for n,step_id in enumerate(sorted(remove,reverse=True)):
        if n%100==0:print(f'Проверка дополнительных объектов IFC: {n} / {len(remove)}',flush=True)
        try:product=model.by_id(step_id)
        except RuntimeError:continue
        if product is not None:ifcopenshell.api.root.remove_product(model,product=product)
    model.write(str(target))
    # Reopen the final file and check excluded source identities cannot leak through.
    reopened=ifcopenshell.open(str(target));check=SourceIfcIndex(manifest,reopened)
    if any(check.matches(e) for e in excluded):
        raise ValueError('Проверка IFC: в итоговом файле остались исключённые элементы.')
    report=dict(filtered=True,removedProducts=len(remove),keptProducts=len(reopened.by_type('IfcProduct')))
    if scope:report.update(layerCombination=scope,unverifiedGridGroupsOmitted=unverified_grids)
    return report


def publish_outputs(session, manifest, selected, mode):
    folder=Path(session)/'export';folder.mkdir(exist_ok=True)
    outputs={}
    if mode!='ifc':
        json_deliverable(manifest,selected,folder/'manifest.json');outputs['json']=str(folder/'manifest.json')
    if mode!='json':
        audit=ifc_deliverable(manifest,selected,Path(session)/'source/model.ifc',folder/'model.ifc')
        write_json(folder/'ifc-scope-report.json',audit);outputs['ifc']=str(folder/'model.ifc')
    return outputs


def restrict_pipeline(path, selected):
    path=Path(path);plan=json.loads(path.read_text(encoding='utf-8-sig'))
    plan['exportKinds']=selected_kinds(selected);write_json(path,plan)
