# 생성선수 외형 진단 · DLL 0.1.3

제품 앱 1.0.5에 포함된 **요청 시에만 동작하는 별도 진단 플러그인**이다. 기존 FMFaceRefresh.dll 0.2.4는 변경하지 않는다.
자동 얼굴 생성 기능은 아직 연결하지 않았다. 게임에 등록된 원값과 기본 3D 얼굴을 대조하기 위한 첫 실게임 검증 단계다.

0.1.3은 자체 영역이 없는 컨테이너 안의 사진도 확인하도록 한다. 부모 사각형/800px 너비로 화면을 판단하지 않고,
사진 자체의 표시·패널 연결·조상의 display 상태와 요청한 선수 ID로 확인한다. 이름 검색은 Query().ToList()로 동명 후보만 읽는다.
이전 DLL을 설치했다면 게임을 종료하고 아래 설치 단계를 다시 실행한다. 기존 새로고침 DLL 재설치는 필요 없다.

## 사용자 테스트

1. 프로그램 파일을 업데이트한다. 소스 사용자는 `git pull` 후 기존 `.venv`를 사용하면 된다.
2. **FM27을 완전히 종료**하고 앱 폴더에서 `install_newgen_diagnostics.bat`를 실행한다.
   PowerShell에서는 `.\install_newgen_diagnostics.bat` 형식으로 실행한다.
3. FM27을 실행하고 세이브를 불러온다. **게임의 기본 3D 얼굴이 보이는 생성선수 한 명**의 전체 프로필을 연다.
   실존 선수·외부 페이스팩 사진·실루엣은 대상이 아니다. 사진이 적용된 선수 대신 아직 기본 얼굴인 생성선수를 선택한다.
   기존 사진을 삭제하거나 config.xml을 수정할 필요는 없다.
4. 앱 폴더의 `export_newgen_diagnostics.bat`를 실행하고 해당 선수의 숫자 ID를 입력한다.
   진단 중에는 그 선수 프로필을 유지하고 진행/저장/경기를 시작하지 않는다. 최대 95초 후 결과를 표시한다.
5. 자동으로 열린 `diagnostics/newgen-날짜-시간-식별자/`의 **newgen-diagnostic.json**과
   **newgen-portrait.png**(생성된 경우)를 함께 전달한다. `partial`/`failed`인 JSON도 분석에 필요하다.
   가능하면 같은 프로필의 게임 화면 캡처도 함께 보내 원본 얼굴과 비교한다.

각 실행은 별도 폴더를 만든다. 결과에는 선수 ID·기본 얼굴 이미지·원시 외형 값·게임 API 형식이 포함될 수 있다.
세이브 원문·계정·로그인 토큰·AI 프롬프트는 수집하지 않는다. 외형을 처음 수집할 때는 게임 실행이 필요하다.

설치 후 테스트를 중단하려면 게임을 종료하고 게임 폴더의
`BepInEx/plugins/FMNewgenDiagnostics/FMNewgenDiagnostics.dll`만 제거한다. 다른 DLL은 유지한다.

## 구현 및 한계

- `GameProfiles.cs`의 기존 **26620374 / 26797085** 세 파일 SHA-256 조합만 허용한다. 빌드 번호만 맞아도 허용하지 않는다.
- 메인 Tick에서만 조회한다. 기존 `QueryState`/`GameStatePolicy`를 재사용해 저장·진행·경기 중에는 기다린다.
  게임 진행을 막거나 UI 화면을 자동으로 이동하지 않는다.
- 기본 얼굴의 주소가 요청한 `newgen_<ID>`인지 확인한다. 이미 존재하는 UI 바인딩의 person 키에 읽기 그룹을 만들고,
  `UniqueId`가 요청 ID와 일치한 뒤에만 외형 값을 보고한다. 임시 루트를 만들거나 Set/채널 명령을 실행하지 않는다.
- `NewgenAppearanceDescriptionReference`의 실제 스키마에 존재하는 피부색·머리·눈·수염·체형 후보만 조회한다.
  지원되지 않는 값은 오류/미확인으로 남긴다. 국적으로 피부색을 추정하거나 원시 숫자를 임의로 해석하지 않는다.
- 기본 얼굴은 현재 화면의 Texture를 읽어 최대 512px PNG로 저장한다. 최종 페이스팩의 350px 출력과는 별개인 참고 이미지다.
  렌더 타깃과 활성 상태를 복원하며 읽기 그룹을 Dispose한다. 그룹 정리가 불확실하면 재진단을 막고 게임 재시작을 요구한다.
- 외형 정보와 이미지가 함께 확보되어야 `captured`다. 일부만 확보되면 `partial`이며, 이는 실게임 외형 일치 검증 완료를 뜻하지 않는다.
- 메모리 오프셋을 추측하지 않는다. 정확한 런타임 서명을 확인하고 맞지 않으면 진단 오류를 남긴다.
- 이름 조회 후보는 128개로 제한하며 검색 단계/일치 개수를 ui_search에 남긴다. 이는 전체 화면 요소 수 제한이 아니다.
  0 크기 부모 안에 표시된 사진도 확인하지만 display:none인 이전 화면, visibility:hidden·분리된 사진,
  요청 ID와 다른 사진은 거부한다. 조상/이름 조회 횟수는 128개/회로 제한한다.
- 최초 진단으로 사용자 Windows에서 실제 조회·텍스처 추출이 되는지 확인해야 한다. Linux 빌드/모의 파일 통신 성공을 실게임 성공으로 취급하지 않는다.

소스는 `plugin-src/FMNewgenDiagnostics/`, 기존 숫자/스키마 디코더는 소스 링크로 재사용한다.
과거 FMTeamBindings.dll을 설치하거나 앱의 팀 분류에 다시 연결하지 않는다.
외부 참고: [RegenerateFM의 게임 외형 조회](https://github.com/robdmac/RegenerateFM/blob/main/src/RegenerateFM.FM26/Ethnicity.cs),
[기본 얼굴 추출 경로](https://github.com/robdmac/RegenerateFM/blob/main/src/RegenerateFM.FM26/Generation.cs).
[Unity의 ToList API](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/UIElements.UQueryBuilder_1.ToList.html)는
선택 규칙에 맞는 요소 목록을 반환한다. 실제 게임 래퍼의 서명·반환 형식도 호출 전에 별도로 검사한다.
다른 프로젝트 코드를 복사하거나 해당 프로그램과 연결하지 않았다.

개발자 빌드:

```console
dotnet run --project plugin-src/FMNewgenDiagnostics.Tests -c Release
dotnet build plugin-src/FMNewgenDiagnostics -c Release -p:BepInExCoreDir=/path/to/BepInEx/core
```

빌드한 DLL을 이 폴더에 복사하고 SHA256SUMS를 갱신한다. 일반 사용자는 포함된 DLL을 설치하므로 .NET SDK가 필요 없다.
