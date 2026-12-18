from pathlib import Path
import sys
import argparse
import json
import tempfile
import unittest
from unittest.mock import patch

sys.path[:0]=[str(Path(__file__).resolve().parents[1]/'tools')]
import revit_session as worker
from export_options import KINDS
from ac2r.client import ApiError
from ifc_scope import ids_of


class Model:
    def __init__(self):
        self.project={'projectPath':'test.pln'}
        self.window='FloorPlan'
        self.combo='A'
        self.selected={'OLD'}
        self.saves=[]
        self.failed=False
        self.view="Test"
        self.switch=True
        self.calls=[]
        self.block=set()
        self.visible={7}
        self.rows=[dict(sourceGuid=key,kind=kind,raw=dict(layerIndex=layer))
                   for key,kind,layer in [('W','Wall',7),('H','Wall',8),('D','Door',7),('DIM','Dimension',7)]]
        self.manifest=dict(source=dict(layerCombination=dict(guid='A',name='Test',visibleLayerIndices=[7])),elements=self.rows)

    def call(self, name, params=None):
        self.calls.append(name)
        if name=='GetCurrentWindowType':return dict(currentWindowType=self.window)
        if name=='GetNavigatorItemTree':
            return dict(navigatorItemTree=dict(children=[dict(navigatorItem=dict(type=t,navigatorItemId=dict(guid=t)))
                                                     for t in ['SectionItem','StoryItem']]))
        if name=='GetViewSettings':
            assert params=={'navigatorItemIds':[dict(navigatorItemId=dict(guid='StoryItem'))]}
            return dict(viewSettings=[dict(layerCombination=self.view)])
        if name=='ChangeWindow':self.window=params.get('windowType','FloorPlan')
        if name=='ChangeWindow' and 'navigatorItemId' in params and self.switch:self.combo='A'
        if name=='GetProjectInfo' :return self.project
        if name=='GetCurrentLayerCombination':return dict(layerCombinationId=dict(guid=self.combo))
        if name=='GetSelectedElements':return dict(elements=[dict(elementId=dict(guid=k)) for k in self.selected])
        if name=='ChangeSelectionOfElements':
            self.selected.update(ids_of(params.get('addElementsToSelection',[]))-self.block)
            self.selected.difference_update(ids_of(params.get('removeElementsFromSelection',[])))
        elif name=='IFCFileOperation':
            self.saves.append((params['elementsToExport'],self.selected.copy()))
            if self.failed:raise TimeoutError()
            Path(params['ifcFilePath']).write_bytes(b'x'*1024+b'END-ISO-10303-21;')
        elif name!='ChangeWindow':raise AssertionError(name)
        return dict(success=True)

    def export(self,kinds=KINDS):
        with tempfile.TemporaryDirectory() as tmp, patch.object(worker,'verify_layer_scope'):
            worker.save_scoped(self,self.project,'Exact',Path(tmp)/'test.ifc',self.manifest,kinds)


class TestScope(unittest.TestCase):
    def test_current_combo_is_visible_on_all_stories(self):
        model=Model();model.export()
        self.assertEqual(model.saves,[('VisibleElementsOnAllStories',{'OLD'})])

    def test_other_combo_uses_saved_plan_and_leaves_selection_alone(self):
        model=Model();model.combo='B';model.export(['Wall'])
        self.assertEqual(model.saves,[('VisibleElementsOnAllStories',{'OLD'})])
        self.assertEqual(model.calls.count('ChangeWindow'),1)
        self.assertFalse(any('Select' in cmd for cmd in model.calls))

    def test_layout_goes_straight_to_saved_plan(self):
        model=Model();model.window='Layout';model.combo='B';model.export()
        self.assertEqual(model.calls.count('ChangeWindow'),1)
        self.assertEqual(model.saves,[('VisibleElementsOnAllStories',{'OLD'})])

    def test_missing_exact_view_or_wrong_guid_never_exports(self):
        for view,switch in [('Test*',True),('Test',False)]:
            model=Model();model.combo='B';model.view=view;model.switch=switch
            with self.assertRaises(ValueError):model.export()
            self.assertEqual(model.saves,[])
            self.assertFalse(any('Select' in cmd for cmd in model.calls))

    def test_direct_ifc_without_inventory_or_post_processing(self):
        model=Model();model.combo='B'
        with tempfile.TemporaryDirectory() as temp:
            root=Path(temp)
            args=argparse.Namespace(output=root/'artifacts/sessions/test',port=19723,project_id='p',
                project_path='test.pln',mode='ifc',kinds=['Wall'],translator='Exact',properties=False,layer_combination='A')
            info=dict(projectId='p',project=model.project,translators=[dict(name='Exact')])
            with patch.object(worker,'ROOT',root),patch.object(worker,'probe',return_value=info),patch.object(
                worker,'TapirClient',return_value=model),patch.object(worker,'read_scope',return_value=model.manifest['source']['layerCombination']):
                state=worker.run(args)
            self.assertEqual(Path(state['outputs']['ifc']).read_bytes(),(args.output/'source/model.ifc').read_bytes())
            self.assertTrue(json.loads((args.output/'export/ifc-scope-report.json').read_text())['native'])
            self.assertFalse(any('Select' in cmd or 'Elements' in cmd for cmd in model.calls))
            from export_options import ifc_deliverable
            with (args.output/'source/model.ifc').open('ab') as f:f.write(b'changed')
            with self.assertRaises(ValueError):ifc_deliverable(model.manifest,KINDS,args.output/'source/model.ifc',root/'test.ifc')

    def test_timeout_never_replayed(self):
        model=Model();model.failed=True
        with self.assertRaises(TimeoutError):model.export(['Wall'])
        self.assertEqual(len(model.saves),1)
        self.assertFalse(any('Select' in cmd for cmd in model.calls))

    def test_entire_project_is_only_used_when_unrestricted(self):
        model=Model();model.manifest['source']={};model.export()
        self.assertEqual(model.saves,[('EntireProject',{'OLD'})])
        model.saves.clear();model.export(['Wall'])
        self.assertEqual(model.saves,[('SelectedElementsOnly',{'W','H'})])

    def test_empty_scope_is_not_a_full_export(self):
        model=Model();model.manifest['source']={}
        with self.assertRaises(ValueError):model.export(['Beam'])
        self.assertFalse(model.saves)
