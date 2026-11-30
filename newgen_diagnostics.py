"""Explicit, single-player appearance/portrait capture. Never calls AI or edits a facepack."""
from __future__ import annotations

import hashlib
import io
import json
import os
from pathlib import Path
import re
import tempfile
import time
import uuid

from PIL import Image

from live_refresh import PROFILES, read_json, write_json

KIND = 'fm_newgen_appearance_diagnostic'
PLUGIN = 'FMNewgenDiagnostics'
PLUGIN_VERSION = '0.1.1'


def install(game, bundle):
    from refresh_diagnostics import game_process_running, install_component, validate_game, REFRESH_BUILDS
    if game_process_running():
        raise ValueError('FM27을 완전히 종료한 뒤 생성선수 진단 플러그인을 설치하세요.')
    game = validate_game(game, builds=REFRESH_BUILDS)
    bundle = Path(bundle)
    binary = bundle / (PLUGIN + '.dll')
    fields = (bundle / 'SHA256SUMS').read_text(encoding='ascii').split()
    if fields != [hashlib.sha256(binary.read_bytes()).hexdigest(), binary.name]:
        raise ValueError('생성선수 진단 DLL이 손상됐습니다. 업데이트를 다시 받아 주세요.')
    return install_component(game, bundle, binary.name, PLUGIN)


def bridge_root():
    location = os.environ.get('LOCALAPPDATA')
    if os.name != 'nt' or not location:
        raise ValueError('생성선수 외형 진단은 Windows PC에서 실행하세요.')
    return Path(location) / 'FMFaceAutomator' / 'newgen-diagnostics'


def connection(root, now):
    sessions = []
    for path in sorted((Path(root) / 'sessions').glob('*/status.json'))[-64:]:
        try:
            value = read_json(path)
            session, pid = value.get('session', ''), value.get('pid')
            if (value.get('kind') == 'fm_newgen_diagnostics_session' and value.get('protocol') == 1
                    and re.fullmatch('[a-f0-9]{32}', session) and type(pid) is int and pid > 0
                    and path.parent.name == f'{pid}-{session}' and value.get('profile') in PROFILES
                    and 0 <= now - float(value['heartbeat']) <= 5):
                sessions.append((path.parent, value))
        except (OSError, ValueError, TypeError, KeyError):
            continue
    if len(sessions) > 1:
        raise ValueError('FM27이 여러 개 연결되어 있습니다. 테스트할 게임 하나만 실행하세요.')
    if not sessions:
        raise ValueError('생성선수 진단 플러그인 연결이 없습니다. 설치 후 FM27을 실행하세요.')
    path, value = sessions[0]
    if value.get('plugin_version') != PLUGIN_VERSION:
        raise ValueError('생성선수 진단 DLL 업데이트 필요 · 게임을 종료하고 install_newgen_diagnostics.bat를 다시 실행하세요.')
    if value.get('available') is not True:
        raise ValueError('생성선수 진단 플러그인 사용 불가: ' + str(value.get('reason', '버전 확인 필요')))
    if value.get('request_id'):
        raise ValueError('이미 생성선수 진단이 진행 중입니다. 이전 요청이 끝난 뒤 다시 실행하세요.')
    return path, value


def validate_result(directory, request, profile):
    directory = Path(directory)
    source = directory / 'newgen-diagnostic.json'
    if source.stat().st_size > 1024 * 1024:
        raise ValueError('생성선수 진단 보고서가 예상 크기를 넘었습니다.')
    raw = source.read_bytes()
    value = json.loads(raw.decode('utf-8-sig'))
    if (not isinstance(value, dict) or value.get('kind') != KIND or value.get('schema_version') != 1
            or value.get('protocol') != 1 or value.get('profile') != profile or type(value.get('player_id')) is not int
            or any(value.get(key) != request[key] for key in ('id', 'session', 'player_id'))
            or value.get('status') not in ('captured', 'partial', 'failed')
            or any(value.get(key) is not False for key in ('ai_called', 'gameplay_state_modified', 'save_files_modified', 'facepack_modified'))):
        raise ValueError('생성선수 진단 응답의 요청·선수 ID 또는 읽기 전용 정보가 일치하지 않습니다.')
    if value.get('status') == 'captured' and value.get('identity_verified') is not True:
        raise ValueError('선수 신원이 검증되지 않은 성공 응답입니다.')
    files = {'newgen-diagnostic.json': raw}
    portrait = value.get('portrait_file')
    if portrait is not None:
        if portrait != 'newgen-portrait.png' or value.get('portrait_address') != f"newgen_{request['player_id']}":
            raise ValueError('요청한 선수의 기본 생성선수 얼굴이 아닙니다.')
        image = directory / portrait
        if image.stat().st_size > 8 * 1024 * 1024:
            raise ValueError('기본 얼굴 이미지가 예상 크기를 넘었습니다.')
        data = image.read_bytes()
        if hashlib.sha256(data).hexdigest() != value.get('portrait_sha256'):
            raise ValueError('기본 얼굴 이미지 체크섬이 일치하지 않습니다.')
        with Image.open(io.BytesIO(data)) as png:
            if png.format != 'PNG' or not all(16 <= size <= 1024 for size in png.size):
                raise ValueError('기본 얼굴 이미지 형식이나 크기가 올바르지 않습니다.')
            png.verify()
        files[portrait] = data
    return value, files


def capture(player_id, destination, *, root=None, clock=time.time, monotonic=time.monotonic, sleep=time.sleep):
    text = str(player_id).strip()
    if not re.fullmatch('[0-9]{1,10}', text) or not 0 < int(text) <= 4294967295:
        raise ValueError('게임에 표시된 선수 숫자 ID를 입력하세요.')
    root = bridge_root() if root is None else Path(root)
    destination = Path(destination)
    if destination.exists():
        raise ValueError('기존 진단을 보존하기 위해 새로운 저장 폴더를 지정하세요.')
    directory, session = connection(root, clock())
    now = clock()
    request = dict(protocol=1, id=uuid.uuid4().hex, session=session['session'], player_id=int(text),
                   created_at=now, expires_at=now + 90)
    pending = root / 'requests' / session['session'] / (request['id'] + '.json')
    result_dir = directory / 'results' / request['id']
    write_json(pending, request)
    deadline = monotonic() + 95
    try:
        while monotonic() < deadline:
            if (result_dir / 'newgen-diagnostic.json').is_file():
                report, files = validate_result(result_dir, request, session['profile'])
                destination.parent.mkdir(parents=True, exist_ok=True)
                # Validate both files before publishing a new directory. Never overwrite a previous capture.
                with tempfile.TemporaryDirectory(prefix='.newgen-export-', dir=destination.parent) as temporary:
                    stage = Path(temporary) / 'result'
                    stage.mkdir()
                    for name, data in files.items():
                        (stage / name).write_bytes(data)
                    if destination.exists():
                        raise ValueError('저장 폴더가 이미 생겼습니다. 기존 진단은 변경하지 않았습니다.')
                    os.rename(stage, destination)
                return report
            try:
                current = read_json(directory / 'status.json')
                if current.get('session') != session['session'] or clock() - float(current['heartbeat']) > 10:
                    raise ValueError('진단 중 게임 연결이 끊겼습니다. FM27 실행 상태를 확인하세요.')
            except (OSError, KeyError, json.JSONDecodeError):
                pass
            sleep(0.25)
        raise ValueError('외형 진단 응답 시간이 초과됐습니다. 게임에서 해당 생성선수의 전체 프로필을 열고 다시 실행하세요.')
    finally:
        pending.unlink(missing_ok=True)  # Cancel only this unclaimed request; never delete game results.
