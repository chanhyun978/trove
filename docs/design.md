# Trove 설계

Trove는 클립보드 기록(Win+V), 파일 검색(Win+F), 자주 가는 폴더(Win+Z)를 한 창에서 여는 Windows 트레이 프로그램이다.

## 플랫폼

- .NET Framework 4.8 WPF. Windows 11에 런타임과 컴파일러(`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`)가 들어 있어 설치 없이 빌드하고 실행한다. 이 컴파일러는 C# 5까지만 지원한다. `?.`, `$""`, `nameof`, `out var`, 식 본문 멤버를 쓸 수 없다.
- XAML은 임베디드 리소스로 넣고 `XamlReader`로 읽는다.
- 저장소는 Windows에 포함된 `winsqlite3.dll`이다.
- 파일 검색은 실행 중인 Everything 1.4에 `WM_COPYDATA`(QUERY2W, `dwData`=18)로 묻는다. 창 클래스는 `EVERYTHING_TASKBAR_NOTIFICATION`이다. SDK DLL은 쓰지 않는다.

## 모듈

| 폴더 | 내용 | 의존 |
| --- | --- | --- |
| `src/Core` | 퍼지 매칭, frecency, 클립보드 기록 규칙, 폴더 탐색 상태, 단축키 판정(`HotkeyChords`), 창 안의 키 해석(`KeyMap`), SQLite 저장소 | WPF와 user32를 참조하지 않는다 |
| `src/Win` | 키보드 훅, 클립보드 입출력, Everything IPC, 탐색기 추적, 붙여넣기, 셸 열기 | Core |
| `src/App` | 창, 모드 3개, 트레이, 시작점 | Core, Win |
| `tests/unit` | Core 자동 테스트를 돌리는 콘솔 exe | Core |
| `tests/e2e` | 실제 프로그램에 키와 마우스를 보내는 드라이버 | 없음 |

## 핵심 타입

```csharp
sealed class FuzzyQuery { static FuzzyQuery Parse(string text); bool IsEmpty; FuzzyMatch Match(string candidate); } // 불일치는 null
sealed class FuzzyMatch { int Score; int[] Positions; }

enum ClipKind { Text, Image, Files }
sealed class ClipContent { ClipKind Kind; string Text; IDictionary<string, byte[]> Formats; string Key; } // Key = 종류 + 기본 데이터의 SHA-256
sealed class Clip { long Id; ClipKind Kind; string Text; DateTime LastUsedUtc; }
sealed class ClipHistory { Clip Record(ClipContent c, DateTime now); IReadOnlyList<Clip> Items; ClipContent Load(long id); void Delete(long id); }

sealed class FolderVisit { string Path; double Rank; DateTime LastVisitUtc; }
sealed class FolderRanking { void Visit(string path, DateTime now); void Forget(string path); IReadOnlyList<RankedFolder> Search(string query, DateTime now, IEnumerable<string> others); }

interface IMode {
    ModeId Id; string Title; string Hint;
    void Opened();                                            // 창이 열리거나 이 모드로 바뀔 때
    Task<ResultPage> Search(string query, CancellationToken ct);
    Task<Outcome> Activate(Row row, bool alternate);          // Enter, Ctrl+Enter
    Task<Outcome> Copy(Row row);                              // Ctrl+Y
    Outcome Step(Row row, int direction);                     // Ctrl+H/L, 목록이 비면 row는 null
    Outcome Back();                                           // 빈 검색어에서 Backspace
    Outcome Remove(Row row);                                  // Shift+Delete
}
```

`Outcome`은 `Ignored`, `Refresh`, `ClearQuery`(검색어를 비우고 새로 고침), `Page(±1)`, `SwitchTo(mode)`(검색어를 비우고 모드 전환), `Close`, `CloseAndPaste`, `Error(message)` 중 하나다. 창은 Outcome만 해석하고 모드별 분기를 갖지 않는다. `Activate`는 클립보드 재시도, 이미지 변환, 셸 열기가 UI 스레드를 막지 않도록 비동기다. `Page(±1)`은 선택을 화면 한 쪽만큼 옮긴다. 모드는 `ModeId` 순서의 배열에 등록하며 Tab은 그 배열을 순환한다.

## 동작

### 창

- 단축키가 있는 모니터(커서가 있는 모니터)의 가운데 위쪽에 뜨고 검색창이 키보드 입력을 받는다. 열 때마다 검색어를 비운다.
- 같은 단축키를 다시 누르면 닫는다. 다른 단축키를 누르면 그 모드로 바뀐다.
- Tab은 다음 모드, Shift+Tab은 이전 모드다. 검색어는 유지한다.
- 창이 비활성화되면(창 밖 클릭, 다른 창으로 전환) 닫는다. Esc도 닫는다.
- ↑/↓와 Ctrl+K/Ctrl+J는 한 줄, PageUp/PageDown은 한 페이지 이동한다. Ctrl+H/Ctrl+L은 `Step`이다. ←/→는 검색어가 비어 있을 때 `Step`이고, 아니면 커서를 옮긴다. 마우스 휠은 한 칸에 한 줄씩 선택을 옮기고, 마우스를 움직이면 가리킨 행을 고른다. 하이라이트는 항상 하나다. 마우스 클릭은 Enter와 같다.
- 키의 뜻은 `KeyMap`의 표가 정한다. `Search`에서는 글자 키가 검색어이고, `Command`(Ctrl+[)와 `Viewer`(크게 보는 중)에서는 명령이다. 창은 `Command` 값만 실행한다. 글자 키가 명령인 동안 검색창을 읽기 전용으로 하고 입력기를 꺼서 한글 상태에서도 글자 키가 그대로 온다. 포커스는 검색창에 둔다.
- Space는 검색어가 비었거나 마지막으로 한 일이 키보드로 목록을 옮긴 것일 때만 미리보기다. 그 밖에는 fzf의 AND인 띄어쓰기다.
- Esc는 명령 모드를 거치지 않고 바로 닫는다. Win+V처럼 한 번에 닫히는 쪽을 골랐다.
- 결과에서 폴더로 들어가 모드가 바뀌면 떠난 검색어를 기억했다가 그 모드로 돌아올 때 되살린다.
- `ImageViewer`는 작업 영역을 덮는 투명한 창에 이미지만 그린다. 창 크기를 바꾸지 않아 휠로 조절할 때 깜박이지 않고, 이미지 밖의 클릭은 뒤로 지나간다. 활성화되면 주인 창이 비활성화되어 함께 닫히므로 `WS_EX_NOACTIVATE`를 쓴다. 키는 주인 창이 처리한다. 경계는 그림자와 얇은 선 두 개로 보여주고, 느린 흐림 효과 대신 옅은 선을 겹쳐 그린다. 처음에는 작업 영역의 80%에 맞추되 200%를 넘지 않는다. 숨긴 창도 화면 크기의 버퍼(2880×1800이면 약 20MB)를 쥐므로 닫을 때마다 없앤다.
- 검색창은 돋보기와 여백까지 클릭과 끌기를 받는다. 복사와 잘라내기는 WPF 대신 재시도가 있는 `ClipboardService`로 하고, 클립보드에 올린 뒤에만 글을 지운다.
- `Row.LoadPreview`가 있는 행을 고르면 오른쪽에 미리보기를 보여준다. 클립보드의 모든 항목과 이미지 파일(`PictureFiles`)이 쓴다. 빠르게 훑을 때 지나가는 이미지를 읽지 않도록 80ms 머문 행만 읽는다. 파일은 EXIF 방향대로 돌리고 DPI를 96으로 맞춘다. 이미지는 목록의 썸네일과 따로 최대 800px로 읽고, 고른 동안만 들고 있는다.
- 검색은 UI 스레드 밖에서 돌고, 늦게 도착한 이전 검색 결과는 버린다. 이동과 실행 키는 누른 순서대로, 진행 중인 검색이 끝난 뒤 처리하므로 빨리 치고 Enter를 눌러도 이전 결과를 열지 않는다. 맞은 글자는 강조한다.

### 클립보드 (Win+V)

- 텍스트(HTML, RTF 서식 포함), 이미지(PNG), 파일 목록을 최근 사용 순으로 보여준다.
- 같은 내용을 다시 복사하면 새 항목을 만들지 않고 기존 항목이 맨 위로 온다. 목록에서 고른 경우도 같은 `Record` 경로를 탄다.
- Enter는 클립보드에 올리고 이전 창에 붙여넣는다. Ctrl+Y는 클립보드에 올리기만 한다. Ctrl+P는 이미지를 크게 띄운다. Shift+Delete는 항목을 지운다.
- `ExcludeClipboardContentFromMonitorProcessing`, `Clipboard Viewer Ignore`가 있거나 `CanIncludeInClipboardHistory`가 0이면 저장하지 않는다. 비밀번호 관리자가 쓰는 표시다.
- 최대 5,000개를 보관하고, 이미지는 최근 200개만 남긴다.
- 검색은 fzf 확장 문법을 따른다. 공백은 AND, `'단어`는 정확히 포함, `^`는 시작, `$`는 끝, `!`는 제외. 대문자가 있으면 대소문자를 가린다.

### 파일 (Win+F)

- Everything 문법을 그대로 전달하고 최대 200개를 보여준다. 전체 개수는 상태 줄에 쓴다. 검색어가 비어 있으면 묻지 않고 입력 안내만 보여준다.
- 파일에서 Enter는 열고, Ctrl+Enter는 탐색기에서 선택한 상태로 보여준다. 폴더에서 Enter는 폴더 모드로 바꿔 그 안을 보여주고, Ctrl+Enter는 탐색기에서 연다. 폴더를 가리키는 바로가기의 Enter는 폴더와 같다(폴더 모드도 같다). Ctrl+Y는 경로를 복사한다. Ctrl+H/L은 페이지 이동이다.
- Everything이 꺼져 있으면 그 사실과 "Enter를 누르면 시작"을 행으로 보여준다.

### 폴더 (Win+Z)

- 처음 화면은 frecency 순 목록이다. 점수는 zoxide와 같다: 방문마다 rank +1, 마지막 방문이 1시간 이내면 ×4, 1일 ×2, 1주 ×0.5, 그 이상 ×0.25. rank 합이 10,000을 넘으면 모두 0.9배로 줄이고 1 미만은 지운다.
- 검색은 경로에 퍼지로 맞춘다. 마지막 단어가 폴더 이름에 맞아야 이름에서 맞은 것으로 친다. 순서는 이름이 맞은 자주 가는 폴더, 이름이 맞은 그 밖의 폴더(200개까지), 상위 경로만 맞은 자주 가는 폴더다. 마지막 묶음은 `C:\Users\이름` 같은 공통 경로에 우연히 맞은 것이 많아 뒤로 보낸다.
- 자주 가는 폴더의 점수는 퍼지 점수 + 16×log2(1+frecency)다. frecency가 두 배면 글자 하나가 더 맞은 것과 같다. 폴더 안을 검색할 때도 하위 폴더에 같은 점수를 더한다.
- 그 밖의 폴더는 Everything에서 찾는다. Everything은 퍼지를 모르므로 `trv`를 `*t*r*v*`로 바꿔 넉넉히 받고 `FuzzyQuery`로 다시 거른다. 붙어서 맞는 것이 잘리지 않게 `*trv*`도 따로 묻고, 각각 3,000개까지 받는다. Everything은 같은 창에서 새 질의가 오면 앞의 질의를 버리므로 차례로 묻는다. 1초가 지나면 그때까지 찾은 것만 보여준다.
- Enter는 폴더 안으로 들어가 하위 폴더와 파일을 보여주고 방문으로 기록한다. 파일에서 Enter는 연다. Ctrl+Enter는 탐색기에서 연다(파일은 선택 상태로). Ctrl+Y는 경로를 복사한다.
- Ctrl+L은 들어가기, Ctrl+H와 빈 검색어의 Backspace는 상위 폴더로 가기다. 드라이브 루트에서 올라가면 frecency 목록으로 돌아간다.
- 방문은 탐색기에서도 모은다. 1초마다 `Shell.Application`의 창 목록을 읽어 (창, 경로) 쌍이 새로 생기면 방문 1회다. 처음 실행 때는 Windows의 "자주 사용하는 폴더"로 채운다.
- 없어진 폴더는 들어가려 할 때 목록에서 지우고 알린다. 폴더가 열리는지는 `Activate`가 아니라 뒤이은 `Search`가 확인하고, 안 열리면 이전 위치로 돌아간다.
- frecency 목록에서 Shift+Delete는 폴더를 목록에서 지운다. 디스크의 폴더는 건드리지 않는다.

### 단축키

- `WH_KEYBOARD_LL` 훅을 전용 스레드에서 돌린다. Win만 눌린 상태의 V, F, Z 누름과 뗌을 삼키고, 시작 메뉴가 뜨지 않게 의미 없는 키(0xE8)를 한 번 보낸다. 자기가 보낸 키는 `dwExtraInfo` 표식으로 거른다. 다른 프로그램이 주입한 키는 처리한다.
- 관리자 권한 창이 앞에 있으면 Windows가 훅에 키를 주지 않는다. 이때는 동작하지 않는다.

### 실행

- 인스턴스는 데이터 폴더당 하나다. 데이터는 `%LOCALAPPDATA%\Trove`에 두고 `--data-dir <경로>`로 바꿀 수 있다.
- 트레이 메뉴: 세 모드 열기, 기록 일시 중지, Windows 시작 시 실행(기본 꺼짐), 종료.
- 처리하지 못한 예외는 데이터 폴더의 `trove.log`에 남긴다.

### 메모리

- 소프트웨어 렌더링을 쓴다. 하드웨어 렌더링은 그래픽 드라이버의 버퍼와 스레드 때문에 전용 메모리를 30MB쯤 더 쓴다.
- 창을 닫거나 이미지·큰 글을 복사하고 3초 동안 조용하면 `MemoryTrimmer`가 썸네일 캐시를 버리고 큰 객체 힙까지 정리한다.
- 측정(Intel 내장 그래픽, 켠 뒤 12초, 빈 기록): 121MB에서 88MB. 빈 WPF 창과 트레이 아이콘만 있는 프로그램이 79MB라 WPF를 쓰는 한 더 줄일 폭은 작다.
- 작업 집합을 강제로 비우지 않는다. 작업 관리자 숫자만 줄고 다음에 열 때 느려진다.

## UI 자동화 이름

창 제목 `Trove`. AutomationId: 검색창 `Query`, 목록 `Results`, 상태 줄 `Status`, 현재 경로 `Location`, 미리보기 `PreviewText`·`PreviewInfo`·`PreviewPicture`, 명령 모드 표시 `Badge`, 크게 보기 창 제목 `Trove 이미지`와 그 안의 `FullPicture`, 탭 `Tab.Clipboard`, `Tab.Files`, `Tab.Folders`(선택 여부는 SelectionItem 패턴). 목록 항목의 Name은 행 제목이다.
