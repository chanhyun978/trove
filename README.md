# Trove

클립보드 기록, 파일 검색, 자주 가는 폴더를 한 창에서 여는 Windows 11 트레이 프로그램이다. Ditto, Everything, z가 하던 일을 단축키 세 개로 한다.

| 단축키 | 하는 일 |
| --- | --- |
| **Win+V** | 지금까지 복사한 것을 퍼지 검색해서 붙여넣기 |
| **Win+F** | PC 전체에서 파일과 폴더를 바로 찾기 |
| **Win+Z** | 자주 가는 폴더로 바로 이동하고 그 안을 둘러보기 |

어느 것으로 열어도 **Tab**으로 나머지 기능에 갈 수 있다.

![클립보드 기록과 미리보기](docs/images/clipboard.png)

## 설치

1. [Releases](https://github.com/chanhyun978/trove/releases/latest)에서 `Trove.zip`을 받아 압축을 모두 푼다.
2. `install.cmd`를 두 번 클릭한다. 관리자 권한은 필요 없다.
3. 파일 검색을 쓰려면 [Everything](https://www.voidtools.com/) 1.4를 설치하고 켜 둔다.

   ```powershell
   winget install voidtools.Everything
   ```

시작 메뉴에 Trove가 생기고 바로 켜진다. 서명하지 않은 프로그램이라 Windows가 경고할 수 있다. 직접 받은 파일이 맞으면 "추가 정보 > 실행"을 누른다.

로그인할 때마다 켜려면 트레이 아이콘 메뉴에서 "Windows 시작 시 실행"을 고른다. 업데이트는 새 `Trove.zip`으로 같은 과정을 반복하면 된다. 기록은 그대로 남는다.

## 문서

- [사용 가이드](docs/guide.md): 키 전체, 검색 문법, 문제 해결, 제거
- [개발 가이드](docs/development.md): 빌드, 테스트, 배포
- [설계](docs/design.md): 구조와 결정한 이유
