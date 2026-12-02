import hashlib
import io
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

from PIL import Image

import newgen_diagnostics as diag
from live_refresh import PROFILE, write_json


class NewgenDiagnosticsTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.bridge = self.root / 'bridge'
        self.session = 'a' * 32
        self.directory = self.bridge / 'sessions' / ('21-' + self.session)
        self.status = dict(kind='fm_newgen_diagnostics_session', protocol=1, session=self.session,
                           pid=21, profile=PROFILE, plugin_version=diag.PLUGIN_VERSION, heartbeat=100, available=True)
        write_json(self.directory / 'status.json', self.status)
        output = io.BytesIO()
        Image.new('RGBA', (32, 32), (12, 34, 56, 255)).save(output, 'PNG')
        self.png = output.getvalue()
        self.request = dict(protocol=1, id='b' * 32, session=self.session, player_id=2000000010)
        self.result_dir = self.directory / 'results' / self.request['id']

    def result(self, request=None, **changes):
        request = request or self.request
        directory = self.directory / 'results' / request['id']
        report = dict(kind=diag.KIND, schema_version=1, protocol=1, id=request['id'], session=request['session'],
                      player_id=request['player_id'], profile=PROFILE, status='captured', reason='raw_appearance_values_and_portrait',
                      ai_called=False, gameplay_state_modified=False, save_files_modified=False, facepack_modified=False,
                      identity_verified=True, portrait_address=f"newgen_{request['player_id']}",
                      portrait_file='newgen-portrait.png', portrait_sha256=hashlib.sha256(self.png).hexdigest())
        report.update(changes)
        write_json(directory / 'newgen-diagnostic.json', report)
        (directory / 'newgen-portrait.png').write_bytes(self.png)
        return report

    def test_exports_validated_json_and_portrait_from_one_explicit_request(self):
        def respond(_):
            pending = next((self.bridge / 'requests' / self.session).glob('*.json'))
            self.result(json.loads(pending.read_text()))
        target = self.root / 'export'
        report = diag.capture('2000000010', target, root=self.bridge, clock=lambda: 100, sleep=respond)
        self.assertEqual(report['status'], 'captured')
        self.assertEqual((target / 'newgen-portrait.png').read_bytes(), self.png)
        self.assertEqual(set(p.name for p in target.iterdir()), {'newgen-diagnostic.json', 'newgen-portrait.png'})
        self.assertFalse(list((self.bridge / 'requests' / self.session).glob('*.json')))

    def test_partial_report_without_image_can_be_exported_for_investigation(self):
        self.result(status='partial', identity_verified=False, portrait_file=None)
        result, files = diag.validate_result(self.result_dir, self.request, PROFILE)
        self.assertEqual(result['status'], 'partial')
        self.assertEqual(list(files), ['newgen-diagnostic.json'])

    def test_rejects_wrong_id_unsafe_flags_traversal_and_corrupt_image(self):
        for changes in ({'player_id': 2000000011}, {'ai_called': True}, {'facepack_modified': True},
                        {'portrait_file': '../private.png'}, {'portrait_address': 'person_2000000010'},
                        {'portrait_sha256': '0' * 64}, {'identity_verified': False}):
            with self.subTest(changes=changes):
                self.result(**changes)
                with self.assertRaises(ValueError):
                    diag.validate_result(self.result_dir, self.request, PROFILE)

    def test_rejects_stale_ambiguous_and_busy_sessions(self):
        with self.assertRaisesRegex(ValueError, '연결이 없습니다'):
            diag.connection(self.bridge, 106)
        second = self.bridge / 'sessions' / ('22-' + self.session)
        write_json(second / 'status.json', dict(self.status, pid=22))
        with self.assertRaisesRegex(ValueError, '여러 개'):
            diag.connection(self.bridge, 100)
        (second / 'status.json').unlink()
        write_json(self.directory / 'status.json', dict(self.status, request_id='c' * 32))
        with self.assertRaisesRegex(ValueError, '진행 중'):
            diag.connection(self.bridge, 100)

    def test_timeout_removes_only_own_request_and_does_not_create_export(self):
        ticks = iter((0, 1, 100))
        target = self.root / 'export'
        with self.assertRaisesRegex(ValueError, '초과'):
            diag.capture(2000000010, target, root=self.bridge, clock=lambda: 100,
                         monotonic=lambda: next(ticks), sleep=lambda _: None)
        self.assertFalse(target.exists())
        self.assertFalse(list((self.bridge / 'requests' / self.session).glob('*.json')))

    def test_existing_destination_is_preserved_and_does_not_send_request(self):
        target = self.root / 'export'
        target.mkdir()
        (target / 'keep.txt').write_text('keep')
        with self.assertRaisesRegex(ValueError, '기존 진단'):
            diag.capture(2000000010, target, root=self.bridge)
        self.assertEqual((target / 'keep.txt').read_text(), 'keep')
        self.assertFalse((self.bridge / 'requests').exists())

    def test_old_diagnostic_dll_requires_reinstallation_without_sending_request(self):
        for version in ('0.1.0', '0.1.1', '0.1.2'):
            with self.subTest(version=version):
                write_json(self.directory / 'status.json', dict(self.status, plugin_version=version))
                with self.assertRaisesRegex(ValueError, 'install_newgen_diagnostics.bat'):
                    diag.capture(2000000010, self.root / 'export', root=self.bridge, clock=lambda: 100)
                self.assertFalse((self.bridge / 'requests').exists())

    def test_installer_preserves_refresh_and_refuses_running_game_or_bad_checksum(self):
        game, bundle = self.root / 'game', self.root / 'bundle'
        bundle.mkdir()
        data = b'newgen diagnostic dll'
        (bundle / (diag.PLUGIN + '.dll')).write_bytes(data)
        (bundle / 'SHA256SUMS').write_text(hashlib.sha256(data).hexdigest() + '  ' + diag.PLUGIN + '.dll')
        refresh = game / 'BepInEx/plugins/FMFaceRefresh/FMFaceRefresh.dll'
        refresh.parent.mkdir(parents=True)
        refresh.write_bytes(b'keep refresh')
        with patch('refresh_diagnostics.game_process_running', return_value=False), patch('refresh_diagnostics.validate_game', return_value=game):
            target = diag.install(game, bundle)
        self.assertEqual(target.read_bytes(), data)
        self.assertEqual(refresh.read_bytes(), b'keep refresh')
        with patch('refresh_diagnostics.game_process_running', return_value=True), self.assertRaisesRegex(ValueError, '종료'):
            diag.install(game, bundle)
        (bundle / 'SHA256SUMS').write_text('0' * 64 + '  ' + diag.PLUGIN + '.dll')
        with patch('refresh_diagnostics.game_process_running', return_value=False), patch('refresh_diagnostics.validate_game', return_value=game), self.assertRaisesRegex(ValueError, '손상'):
            diag.install(game, bundle)
        self.assertEqual(target.read_bytes(), data)


if __name__ == '__main__':
    unittest.main()
