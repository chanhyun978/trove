# 개발 가이드

Windows에 들어 있는 .NET Framework 컴파일러를 쓰므로 SDK가 필요 없다.

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1 -Test
```

`-Test`를 빼면 `dist\Trove.exe`만 만든다. `dist`의 Trove가 켜져 있으면 파일이 잠겨 있으므로 `-Out obj\verify`로 다른 곳에 만든다.

실제 창에 키와 마우스를 보내는 검증은 따로 돌린다. 실행 중인 Trove를 먼저 종료한다. PC가 20초 동안 쉬면 시작하고, 사람이 키나 마우스 버튼을 누르면 멈춘다. 테스트 문구가 Ditto와 Windows 클립보드 기록에 남는다.

```powershell
powershell -ExecutionPolicy Bypass -File tests\e2e\build-e2e.ps1
dist\e2e.exe dist\Trove.exe
```

일부만 돌리려면 유휴 초, 화면 갈무리 폴더, 쉼표로 이은 시나리오 이름을 덧붙인다.

```powershell
dist\e2e.exe dist\Trove.exe 20 obj\shots "명령 모드,파일 이미지"
```

화면 모양은 창을 띄우지 않고 지어낸 데이터로 그려 볼 수 있다. `docs/images`의 그림도 이렇게 만든다.

```powershell
powershell -ExecutionPolicy Bypass -File tests\ui\snapshot.ps1
```

구조와 설계 결정은 [design.md](design.md)에 있다.

## 배포

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1 -Test
powershell -ExecutionPolicy Bypass -File packaging\package.ps1
```

`dist\Trove.zip`이 생긴다. GitHub Releases에 올린다. `packaging`의 스크립트는 zip에 함께 들어간다.
