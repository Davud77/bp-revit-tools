import json
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch
from urllib.error import URLError

sys.path.insert(0, str(Path(__file__).resolve().parents[1]/'exporter'))
from ac2r.relations import capture_relations, restore_relations
from ac2r.client import ApiError, TapirClient, read_batches


class RelationTests(unittest.TestCase):
    def setUp(self):
        self.rows = {str(i): dict(type=kind) for i, kind in enumerate(['Window']+['Zone']*8+['Beam'])}
        self.ids = [dict(elementId=dict(guid=k)) for k in self.rows]
        self.warnings = []
        self.calls = []

    def call(self, name, params):
        self.assertEqual(name, 'GetRelationsOfElements')
        keys = [e['elementId']['guid'] for e in params['elements']]
        kind, = {self.rows[key]['type'] for key in keys}
        self.calls.append((kind,len(keys)))
        if kind=='Zone' and len(keys)>2:
            raise TimeoutError('timed out')
        return dict(relations=[dict(key=k) for k in keys])

    def run_capture(self):
        with patch('builtins.print'):
            capture_relations(self,self.ids,self.rows,100,self.warnings)

    def test_retries_only_failed_batch_without_mixing_types(self):
        self.run_capture()
        self.assertEqual(self.calls,[('Window',1),('Zone',5)]+[('Zone',2)]*4+[('Beam',1)])
        self.assertEqual(len(self.warnings),1)
        for k,row in self.rows.items():
            self.assertEqual(row['relations']['key'],k)

    def test_blocked_category_does_not_block_next_category(self):
        call=self.call
        def blocked(name,params):
            if self.rows[params['elements'][0]['elementId']['guid']]['type']=='Zone':
                raise URLError(TimeoutError())
            return call(name,params)
        with patch.object(self,'call',side_effect=blocked) as api:
            self.run_capture()
        self.assertEqual(api.call_count,5)
        self.assertIn('8 элементов Zone', self.warnings[-1])
        self.assertIn('relations',self.rows['9'])
        self.assertNotIn('relations',self.rows['2'])

    def test_unrelated_network_errors_and_corrupt_data_are_not_timeouts(self):
        with patch.object(self,'call',side_effect=URLError(ConnectionRefusedError())):
            with self.assertRaises(URLError): self.run_capture()
        with patch.object(self,'call',return_value=dict(relations=[])):
            with self.assertRaises(ApiError): self.run_capture()

    def test_restore_legacy_mixed_batch_and_continue_missing_only(self):
        with tempfile.TemporaryDirectory() as tmp:
            item=dict(request=dict(command='API.ExecuteAddOnCommand',parameters=dict(
                addOnCommandId=dict(commandNamespace='TapirCommand',commandName='GetRelationsOfElements'),
                addOnCommandParameters=dict(elements=self.ids[:3]))),
                response=dict(succeeded=True,result=dict(addOnCommandResponse=dict(relations=[dict(saved=i) for i in range(3)]))))
            (Path(tmp)/'000615_GetRelationsOfElements.json').write_text(json.dumps(item))
            restore_relations(Path(tmp),self.rows)
            self.run_capture()
            self.assertEqual(self.calls,[('Zone',5)]+[('Zone',2)]*3+[('Beam',1)])
            self.assertEqual(self.rows['2']['relations'],dict(saved=2))


class AdaptiveReadTests(unittest.TestCase):
    def test_remembers_safe_size_and_reassembles_in_request_order(self):
        client=TapirClient()
        calls=[]
        def request(command, params, tapir):
            batch=params['elements']
            calls.append(len(batch))
            self.assertFalse(tapir)
            self.assertEqual(params['properties'], ['height'])
            if len(batch)>4: raise TimeoutError()
            return {'propertyValuesForElements': batch}
        with patch.object(client, '_call', side_effect=request):
            for first in [0,9]:
                ids=list(range(first, first+9))
                result=client.call('GetPropertyValuesOfElements',dict(elements=ids,properties=['height']),tapir=False)
                self.assertEqual(result['propertyValuesForElements'],ids)
        self.assertEqual(calls,[9,4,4,1,4,4,1])

    def test_no_retry_on_ifc_write_or_change_window(self):
        for command in ('IFCFileOperation','ChangeWindow'):
            with patch('urllib.request.urlopen',side_effect=TimeoutError()) as fetch:
                with self.assertRaisesRegex(TimeoutError,command):
                    TapirClient().call(command,{'elements':[1,2]})
                self.assertEqual(fetch.call_count,1)

    def test_required_geometry_stops_after_bounded_attempts(self):
        with patch('urllib.request.urlopen',side_effect=TimeoutError()) as fetch:
            with self.assertRaisesRegex(TimeoutError,'GetDetailsOfElements'):
                TapirClient().call('GetDetailsOfElements',dict(elements=[1,2,3,4]))
            self.assertEqual(fetch.call_count,3)

    def test_slow_success_reduces_next_mesh_batch(self):
        with patch('ac2r.client.monotonic',side_effect=[0,7,8,9,10,11]):
            pieces=list(read_batches('Get3DGeometryOfElements',list(range(8)),4,lambda rows: rows,timeout=10))
        self.assertEqual([len(rows) for rows,_ in pieces],[4,2,2])
