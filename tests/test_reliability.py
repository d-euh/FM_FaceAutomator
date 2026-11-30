import copy
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

from PIL import Image

from engine import DEFAULTS, Engine, detection_messages, load_config, write_atomic
from scope_rules import DEFAULT_SCOPE
from tests import test_engine as fixtures


class ReliabilityTests(unittest.TestCase):
    def setUp(self):
        self.fixture = fixtures.EngineTests()
        self.fixture.setUp()
        self.addCleanup(self.fixture.doCleanups)
        self.addCleanup(self.fixture.tearDown)
        self.e, self.c, self.root = self.fixture.e, self.fixture.c, self.fixture.root

    def league_scope(self, **changes):
        self.c['scope_rules'] = copy.deepcopy(DEFAULT_SCOPE) | {'preset': 'premier_league'} | changes

    def snap(self, club='10', day='2027-08-01', resolved=True, members=None, season='2027/2028'):
        snapshot = fixtures.membership_snapshot(club, club, False, day)
        snapshot['players'][0]['registered_team_id'] = int(club)
        members = {'10': [], '20': ['11'], '30': []} if members is None else members
        snapshot['clubs'] = [{'id': cid, 'name': 'Club ' + cid,
                              'league_ids': leagues if resolved else []} for cid, leagues in members.items()]
        snapshot['league_status'] = {'requested': True, 'resolved': ['11'] if resolved else [],
                                     'error': '' if resolved else 'unresolved', 'season': season}
        snapshot['catalog_key'] = 'leagues'
        return snapshot

    def held(self):
        return self.e.db.execute('SELECT count(*) FROM league_holds').fetchone()[0]

    def test_unresolved_transfer_survives_restart_and_queues_once_after_evidence_recovers(self):
        self.league_scope()
        self.e.ingest(self.snap())
        self.assertEqual(self.e.ingest(self.snap('20', '2027-08-02', False)), 0)
        self.assertEqual(self.held(), 1)
        self.assertFalse(self.e.run_one(lambda *a, **k: self.fail('Unknown leagues must not call AI')))
        report = json.loads(self.e.meta('detection_summary'))
        self.assertEqual(report['filtered'], 0)
        self.assertIn('리그 정보 대기 1명', '\n'.join(detection_messages(report)))
        self.e.close()
        self.e = self.fixture.e = Engine(self.c)
        self.assertEqual(self.held(), 1)
        recovered = self.snap('20', '2027-08-03')
        self.assertEqual(self.e.ingest(recovered), 1)
        self.assertEqual(self.held(), 0)
        self.assertEqual(self.e.ingest(recovered), 0)
        self.assertEqual(len(self.e.jobs()), 1)
        event = json.loads(self.e.jobs()[0]['data'])
        self.assertEqual((event['from_club_id'], event['club_id']), ('10', '20'))

    def test_first_baseline_without_leagues_is_not_treated_as_a_transfer(self):
        self.league_scope()
        self.e.ingest(self.snap(resolved=False))
        self.assertEqual(self.held(), 0)
        self.assertEqual(self.e.ingest(self.snap(day='2027-08-02')), 0)

    def test_outgoing_hold_keeps_previous_registration_and_uses_same_season_club_evidence(self):
        self.league_scope(direction='outgoing')
        self.e.ingest(self.snap(resolved=False))
        self.e.ingest(self.snap('20', '2027-08-02', False))
        self.assertEqual(self.held(), 1)
        result = self.e.ingest(self.snap('20', '2027-08-03', members={'10': ['11'], '20': [], '30': []}))
        self.assertEqual(result, 1)
        event = json.loads(self.e.jobs()[0]['data'])
        self.assertEqual(event['from_team_id'], 10)
        self.assertEqual(event['registered_team_id'], 20)
        self.assertEqual(event['from_league_ids'], ['11'])
        self.assertEqual(event['league_ids'], [])

    def test_second_move_replaces_intermediate_hold_and_only_latest_club_is_queued(self):
        self.league_scope()
        self.e.ingest(self.snap())
        self.e.ingest(self.snap('20', '2027-08-02', False))
        self.e.ingest(self.snap('30', '2027-08-03', False))
        self.assertEqual(self.held(), 1)
        self.assertEqual(self.e.ingest(self.snap('30', '2027-08-04', members={'10': [], '20': [], '30': ['11']})), 1)
        event = json.loads(self.e.jobs()[0]['data'])
        self.assertEqual((event['from_club_id'], event['club_id']), ('20', '30'))

    def test_new_season_does_not_invent_previous_season_membership(self):
        self.league_scope()
        self.e.ingest(self.snap())
        self.e.ingest(self.snap('20', '2027-08-02', False))
        self.assertEqual(self.e.ingest(self.snap('20', '2028-08-02', season='2028/2029')), 0)
        self.assertEqual(self.held(), 0)
        self.assertEqual(json.loads(self.e.meta('detection_summary'))['league_holds_expired'], 1)

    def test_scope_change_and_manual_request_do_not_replay_held_transfers(self):
        self.league_scope()
        self.e.ingest(self.snap())
        self.e.ingest(self.snap('20', '2027-08-02', False))
        self.c['scope_rules']['preset'] = 'all'
        self.assertEqual(self.e.ingest(self.snap('20', '2027-08-03')), 0)
        self.assertEqual(self.held(), 0)
        self.league_scope()
        self.e.ingest(self.snap('10', '2027-08-04', False))
        self.e.ingest(self.snap('20', '2027-08-05', False))
        manual = self.e.enqueue_manual('900001')
        self.assertEqual(self.e.ingest(self.snap('20', '2027-08-06')), 0)
        self.assertEqual(self.held(), 0)
        self.assertEqual([job['id'] for job in self.e.jobs() if job['status'] == 'pending'], [manual])

    def test_excluded_types_and_players_stay_excluded_despite_unknown_leagues(self):
        self.league_scope(transfer_types=[])
        self.e.ingest(self.snap())
        self.e.ingest(self.snap('20', '2027-08-02', False))
        self.assertEqual(self.held(), 0)
        self.c['scope_rules']['transfer_types'] = list(DEFAULT_SCOPE['transfer_types'])
        self.c['exclude_player_ids'] = ['900001']
        self.e.ingest(self.snap('10', '2027-08-03', False))
        self.assertEqual(self.held(), 0)

    def test_partial_catalog_does_not_hold_a_transfer_already_confirmed_in_scope(self):
        self.league_scope(preset='top5')
        self.e.ingest(self.snap())
        self.assertEqual(self.e.ingest(self.snap('20', '2027-08-02')), 1)
        self.assertEqual(self.held(), 0)

    def test_resolved_membership_outside_scope_is_discarded_without_ai(self):
        self.league_scope()
        self.e.ingest(self.snap())
        self.e.ingest(self.snap('20', '2027-08-02', False))
        self.assertEqual(self.e.ingest(self.snap('20', '2027-08-03', members={'10': [], '20': ['32']})), 0)
        self.assertEqual(self.held(), 0)
        self.assertEqual(self.e.jobs(), [])

    def test_staging_permission_error_is_preflight_and_retry_does_not_lose_job(self):
        jid = self.fixture.transfer()
        self.fixture.refs()
        original = write_atomic
        def failing(path, data):
            if Path(path).name == 'original.png':
                raise PermissionError('test write denied')
            return original(path, data)
        with patch('engine.write_atomic', side_effect=failing):
            self.e.run_one(lambda *a, **k: self.fail('No AI before staging succeeds'))
        job = self.e.jobs()[0]
        self.assertEqual(job['status'], 'blocked')
        self.assertIn('작업 파일 준비 실패', job['note'])
        self.assertEqual(self.e.db.execute('SELECT count(*) FROM attempts').fetchone()[0], 0)
        self.e.retry(jid)
        self.e.run_one(self.fixture.good_runner)
        self.assertEqual(self.e.jobs()[0]['status'], 'applied')

    def test_readonly_ai_claim_is_distinguished_from_an_os_permission_check(self):
        self.fixture.transfer()
        self.fixture.refs()
        def unavailable(cmd, **kwargs):
            folder = Path(cmd[cmd.index('--cd') + 1])
            write_atomic(folder / 'reply.json', json.dumps({'status': 'unavailable', 'reason':
                'The working directory is read-only, so portrait.png could not be saved there.'}).encode())
            return type('Result', (), {'returncode': 0})()
        self.e.run_one(unavailable)
        self.assertEqual(self.e.jobs()[0]['status'], 'blocked')
        self.assertIn('실제 폴더 권한은 미확인', self.e.jobs()[0]['note'])

    def test_missing_english_name_can_be_fixed_without_buying_another_image(self):
        jid = self.fixture.transfer()
        self.fixture.refs()
        with self.e.db:
            row = json.loads(self.e.db.execute('SELECT data FROM people').fetchone()[0])
            row.update(name='제드 스펜스', english_name='')
            self.e.db.execute('UPDATE people SET data=?', (json.dumps(row),))
        def nameless(cmd, **kwargs):
            result = self.fixture.good_runner(cmd, **kwargs)
            folder = Path(cmd[cmd.index('--cd') + 1])
            write_atomic(folder / 'reply.json', json.dumps({'status': 'generated', 'english_name': None}).encode())
            return result
        self.e.run_one(nameless)
        self.assertEqual(self.e.jobs()[0]['status'], 'failed')
        self.e.begin_job_edit(jid)
        self.e.finish_job_edit(jid, {'display_name': 'Djed Spence'})
        self.e.retry(jid)
        self.e.run_one(lambda *a, **k: self.fail('Caption correction must reuse the image'))
        self.assertEqual(self.e.jobs()[0]['status'], 'applied')


class ConfigPathTests(unittest.TestCase):
    def test_cli_paths_are_relative_to_config_instead_of_process_working_directory(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / 'config.json'
            write_atomic(path, json.dumps({'codex': '"tools/codex.exe"', 'gemini': 'tools/gemini-api.exe'}).encode())
            result = load_config(path)
            self.assertEqual(result['codex'], str(Path(folder) / 'tools/codex.exe'))
            self.assertEqual(result['gemini'], str(Path(folder) / 'tools/gemini-api.exe'))
            write_atomic(path, json.dumps({'codex': 'codex', 'gemini': 'gemini-api'}).encode())
            self.assertEqual(load_config(path)['gemini'], 'gemini-api')

    def test_invalid_config_values_get_a_clear_error_without_overwriting_the_file(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / 'config.json'
            for saved in ([], {'image_provider': []}, {'codex': None}, {'gemini': 1}, {'name_font_path': None}):
                with self.subTest(saved=saved):
                    raw = json.dumps(saved).encode()
                    write_atomic(path, raw)
                    with self.assertRaises(ValueError):
                        load_config(path)
                    self.assertEqual(path.read_bytes(), raw)

    def test_startup_error_is_shown_without_running_a_broken_window(self):
        from types import SimpleNamespace
        import app
        with patch.object(app, 'os', SimpleNamespace(name='posix')), \
             patch.object(app.argparse.ArgumentParser, 'parse_args', return_value=SimpleNamespace(scan=False, config='existing-config.json')), \
             patch.object(app.tk, 'Tk') as create, \
             patch.object(app, 'App', side_effect=ValueError('invalid settings')), \
             patch.object(app.messagebox, 'showerror') as show:
            app.main()
            self.assertIn('invalid settings', show.call_args.args[1])
            create.return_value.destroy.assert_called_once()
            create.return_value.mainloop.assert_not_called()
