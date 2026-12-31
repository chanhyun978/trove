using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;

// 실제 Trove.exe에 키와 마우스를 보내고 UI 자동화로 결과를 읽는다.
// 사람이 키나 마우스 버튼을 누르면 즉시 멈춘다.
// 사용법: e2e.exe <Trove.exe> [시작 전 유휴 초] [화면 갈무리 폴더] [이 시나리오만]
static class E2E
{
    static string root, shots, only;
    static Process app;
    static TargetForm target;
    static int passed, failed;
    static volatile bool humanInput;

    [STAThread]
    static int Main(string[] args)
    {
        string exe = Path.GetFullPath(args[0]);
        int idleSeconds = args.Length > 1 ? int.Parse(args[1]) : 20;
        root = Path.Combine(Path.GetTempPath(), "trove-e2e-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        shots = Path.GetFullPath(args.Length > 2 ? args[2] : Path.Combine(root, "shots"));
        only = args.Length > 3 ? args[3] : null;
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(shots);

        if (!WaitForIdle(idleSeconds, 540))
        {
            Directory.Delete(root, true);
            Console.WriteLine("SKIPPED: 사용자가 계속 입력 중이라 시작하지 않았다.");
            return 3;
        }

        // 눌린 채 걸린 마우스 버튼이 있으면 클릭이 다른 창에 붙잡혀 결과를 믿을 수 없다.
        int[] stuck = new[] { 1, 2, 4, 5, 6 }.Where(k => GetAsyncKeyState(k) < 0).ToArray();
        if (stuck.Length > 0)
        {
            Directory.Delete(root, true);
            Console.WriteLine("SKIPPED: 마우스 버튼이 눌린 채로 있다. 가상 키 " + string.Join(", ", stuck));
            return 3;
        }

        IDataObject saved = CopyClipboard();
        var ui = new Thread(() => { target = new TargetForm(); Application.Run(target); });
        ui.SetApartmentState(ApartmentState.STA);
        ui.IsBackground = true;
        ui.Start();
        StartHumanWatch();
        try
        {
            Until(() => target != null && target.IsHandleCreated && target.Visible, 5000);
            Start(exe);
            Run("클립보드", Clipboards);
            Run("한글 입력기", KoreanIme);
            Run("검색창 편집", Editing);
            Run("닫기", Dismissal);
            Run("모드 전환", Modes);
            Run("파일", Files);
            Run("폴더", Folders);
            Run("폴더 전체 검색", FoldersAnywhere);
            Run("명령 모드", VimKeys);
            Run("파일 이미지", FilePictures);
            Run("마우스 휠", Wheel);
            Run("이미지와 비공개 복사", ImagesAndPrivate);
            Run("큰 이미지 미리보기", LargePicture);
            Run("메모리", Memory);
            Check("오류 로그가 없다", () => !File.Exists(Path.Combine(root, "data", "trove.log")));
        }
        catch (HumanInputException) { Console.WriteLine("ABORTED: 사용자 입력이 감지되어 멈췄다."); failed++; }
        finally
        {
            ReleaseModifiers();
            CloseTestExplorers();
            if (app != null && !app.HasExited) { app.Kill(); app.WaitForExit(); }
            if (saved != null) try { Clipboard.SetDataObject(saved, true, 10, 100); } catch (ExternalException e) { Console.WriteLine("클립보드 복원 실패: " + e.Message); }
            try { Directory.Delete(root, true); } catch (IOException e) { Console.WriteLine("임시 폴더 삭제 실패: " + e.Message); }
        }
        Console.WriteLine("{0} passed, {1} failed", passed, failed);
        return failed == 0 ? 0 : 1;
    }

    static void Start(string exe)
    {
        app = Process.Start(new ProcessStartInfo(exe, "--data-dir \"" + Path.Combine(root, "data") + "\"") { UseShellExecute = false });
        app.WaitForInputIdle(10000);
        Thread.Sleep(1500);
        if (app.HasExited) throw new Exception("Trove가 시작 직후 종료됐다: " + app.ExitCode);
    }

    // ---- 시나리오 ----

    static void Clipboards()
    {
        Copy("trove-e2e alpha first");
        Copy("trove-e2e bravo second");
        Copy("trove-e2e charlie third");
        FocusTarget();
        Win(Keys.V);
        Check("Win+V로 클립보드 모드가 열린다", () => IsOpen() && Mode() == "Clipboard");
        Check("검색창이 키보드 포커스를 가진다", () => Query().Current.HasKeyboardFocus);
        Check("시작 메뉴가 뜨지 않고 Trove가 앞에 있다", () => ForegroundPid() == app.Id);
        Check("최근 복사한 순서다", () => Top(3).SequenceEqual(new[] { "trove-e2e charlie third", "trove-e2e bravo second", "trove-e2e alpha first" }));
        Shot("clipboard");
        Check("첫 행이 선택돼 있다", () => Selected() == "trove-e2e charlie third");
        Ctrl(Keys.J);
        Check("Ctrl+J가 아래로 옮긴다", () => Selected() == "trove-e2e bravo second");
        Press(Keys.Down);
        Check("아래 방향키가 아래로 옮긴다", () => Selected() == "trove-e2e alpha first");
        Ctrl(Keys.K);
        Check("Ctrl+K가 위로 옮긴다", () => Selected() == "trove-e2e bravo second");
        Press(Keys.Up);
        Check("위 방향키가 위로 옮긴다", () => Selected() == "trove-e2e charlie third");
        Ctrl(Keys.L);
        Check("Ctrl+L이 뒤쪽으로 옮긴다", () => Selected() != "trove-e2e charlie third");
        Ctrl(Keys.H);
        Check("Ctrl+H가 앞쪽으로 옮긴다", () => Selected() == "trove-e2e charlie third");

        TypeText("tealpfi");
        Check("퍼지 검색이 떨어진 글자를 맞춘다", () => Top(5).SequenceEqual(new[] { "trove-e2e alpha first" }));
        Shot("clipboard-search");
        Press(Keys.Enter);
        Check("Enter가 이전 창에 붙여넣는다", () => TargetText() == "trove-e2e alpha first");
        Check("Enter 뒤 창이 닫힌다", () => !IsOpen());
        Win(Keys.V);
        Check("다시 고른 항목이 맨 위로 온다", () => Top(3).SequenceEqual(new[] { "trove-e2e alpha first", "trove-e2e charlie third", "trove-e2e bravo second" }));
        Check("열 때 검색어가 비어 있다", () => QueryText() == "");
        Press(Keys.Escape);
        Copy("trove-e2e bravo second");
        Win(Keys.V);
        Check("다른 프로그램에서 다시 복사해도 맨 위로 온다", () => Top(3).SequenceEqual(new[] { "trove-e2e bravo second", "trove-e2e alpha first", "trove-e2e charlie third" }));
        Check("중복 항목이 생기지 않는다", () => Top(50).Count(t => t == "trove-e2e bravo second") == 1);
        Press(Keys.Down);
        Until(() => Selected() == "trove-e2e alpha first", 2000);
        SetTargetText("");
        Ctrl(Keys.Enter);
        Check("클립보드에서 Ctrl+Enter는 아무 일도 하지 않는다", IsOpen);
        Ctrl(Keys.Y);
        Check("Ctrl+Y는 복사만 한다", () => !IsOpen() && Clipboard.GetText() == "trove-e2e alpha first" && TargetText() == "");
    }

    static void KoreanIme()
    {
        Copy("trove-e2e 한글 항목");
        FocusTarget();
        Win(Keys.V);
        Until(IsOpen, 3000);
        Press(Keys.HangulMode);
        foreach (Keys k in new[] { Keys.G, Keys.K, Keys.S }) Press(k);
        if (!Until(() => QueryText() == "한", 1500))
        {
            Console.WriteLine("  SKIP 한글 입력기로 전환되지 않아 확인하지 못했다. 검색창: " + QueryText());
            Press(Keys.HangulMode);
            Press(Keys.Escape);
            return;
        }
        Check("조합 중인 글자로 검색한다", () => Top(5).SequenceEqual(new[] { "trove-e2e 한글 항목" }));
        SetTargetText("");
        Press(Keys.Enter);
        Check("조합 중 Enter 한 번으로 붙여넣는다", () => TargetText() == "trove-e2e 한글 항목");
        Win(Keys.V);
        Until(IsOpen, 3000);
        Ctrl(Keys.J);
        Check("한글 상태에서도 Ctrl+J가 동작한다", () => Selected() == Top(2)[1]);
        Press(Keys.HangulMode);
        Press(Keys.Escape);
    }

    static void Dismissal()
    {
        FocusTarget();
        Win(Keys.V);
        Check("창이 열린다", IsOpen);
        Click(target.ClickPoint);
        Check("창 밖을 클릭하면 닫힌다", () => !IsOpen());
        Win(Keys.V);
        Until(IsOpen, 3000);
        Press(Keys.Escape);
        Check("Esc로 닫힌다", () => !IsOpen());
        Win(Keys.F);
        Until(IsOpen, 3000);
        Win(Keys.F);
        Check("같은 단축키를 다시 누르면 닫힌다", () => !IsOpen());
    }

    static void Modes()
    {
        string[] order = { "Clipboard", "Files", "Folders" };
        Keys[] keys = { Keys.V, Keys.F, Keys.Z };
        for (int start = 0; start < 3; start++)
        {
            FocusTarget();
            Win(keys[start]);
            string first = order[start];
            Check("Win+" + keys[start] + "가 " + first + " 모드로 연다", () => IsOpen() && Mode() == first);
            for (int step = 1; step <= 3; step++)
            {
                Press(Keys.Tab);
                string next = order[(start + step) % 3];
                Check("  Tab " + step + "번이면 " + next, () => IsOpen() && Mode() == next);
            }
            Shift(Keys.Tab);
            string previous = order[(start + 2) % 3];
            Check("  Shift+Tab은 거꾸로 돈다", () => Mode() == previous);
            Press(Keys.Escape);
            Until(() => !IsOpen(), 2000);
        }
        Win(Keys.V);
        Until(IsOpen, 3000);
        Win(Keys.Z);
        Check("열린 채 다른 단축키를 누르면 모드가 바뀐다", () => IsOpen() && Mode() == "Folders");
        Press(Keys.Escape);
    }

    static void Files()
    {
        string stem = Path.GetFileName(root).Replace("trove-e2e-", "tvfile");
        string marker = Path.Combine(root, "opened.marker");
        File.WriteAllText(Path.Combine(root, stem + ".cmd"), "@echo opened> \"" + marker + "\"\r\n");
        // Trove는 검색어가 바뀔 때만 묻는다. Everything이 새 파일을 색인한 뒤에 검색한다.
        Thread.Sleep(3000);
        FocusTarget();
        Win(Keys.F);
        Until(IsOpen, 3000);
        TypeText(stem);
        Check("방금 만든 파일을 Everything으로 찾는다", () => Top(1).SequenceEqual(new[] { stem + ".cmd" }), 8000);
        Shot("files");
        Press(Keys.Enter);
        Check("Enter가 파일을 연다", () => File.Exists(marker), 6000);
        Check("파일을 열면 창이 닫힌다", () => !IsOpen());
        FocusTarget();
        Win(Keys.F);
        Until(IsOpen, 3000);
        TypeText(stem);
        Until(() => Top(1).SequenceEqual(new[] { stem + ".cmd" }), 5000);
        Ctrl(Keys.Enter);
        Check("Ctrl+Enter가 탐색기에서 위치를 연다", () => ExplorerShows(root), 10000);
        CloseTestExplorers();

        string dir = Path.Combine(root, stem + "dir");
        string inner = Path.Combine(dir, "inner");
        Directory.CreateDirectory(inner);
        MakeShortcut(Path.Combine(dir, "link.lnk"), root);
        FocusTarget();
        Win(Keys.F);
        Until(IsOpen, 3000);
        TypeText(stem + "dir");
        Until(() => Top(1).SequenceEqual(new[] { stem + "dir" }), 8000);
        Press(Keys.Enter);
        Check("파일 검색에서 폴더에 Enter를 누르면 안을 보여준다", () => IsOpen() && Mode() == "Folders" && Location() == dir && QueryText() == "" && Top(5).SequenceEqual(new[] { "inner", "link.lnk" }));
        Check("이때 탐색기는 열리지 않는다", () => TestExplorers().Count == 0);
        Press(Keys.Down);
        Press(Keys.Enter);
        Check("폴더 바로가기에서 Enter를 누르면 그 폴더로 들어간다", () => IsOpen() && Location() == root);
        Thread.Sleep(1000);
        Check("바로가기도 탐색기를 열지 않는다", () => TestExplorers().Count == 0);
        Shift(Keys.Tab);
        Check("파일 탭으로 돌아오면 검색어가 되살아난다", () => Mode() == "Files" && QueryText() == stem + "dir");
        Press(Keys.Escape);
        FocusTarget();
        Win(Keys.F);
        Until(IsOpen, 3000);
        TypeText(stem + "dir");
        Until(() => Top(1).SequenceEqual(new[] { stem + "dir" }), 5000);
        Ctrl(Keys.Enter);
        Check("파일 검색에서 폴더에 Ctrl+Enter를 누르면 탐색기로 연다", () => ExplorerShows(dir), 10000);
        CloseTestExplorers();
        FocusTarget();
        Win(Keys.F);
        Until(IsOpen, 3000);
        TypeText(stem + ".cmd");
        Until(() => Top(1).SequenceEqual(new[] { stem + ".cmd" }), 5000);
        Ctrl(Keys.Y);
        Check("파일에서 Ctrl+Y가 경로를 복사하고 닫는다", () => !IsOpen() && Clipboard.GetText() == Path.Combine(root, stem + ".cmd"));
        Win(Keys.F);
        Until(IsOpen, 3000);
        TypeText(stem + "dir");
        Until(() => Top(1).SequenceEqual(new[] { stem + "dir" }), 5000);
        Press(Keys.Enter);
        Until(() => Mode() == "Folders" && Selected() == "inner", 3000);
        Ctrl(Keys.Y);
        Check("폴더에서 Ctrl+Y가 경로를 복사하고 닫는다", () => !IsOpen() && Clipboard.GetText() == inner);
        Win(Keys.V);
        Check("복사한 경로가 클립보드 기록 맨 위에 있다", () => Top(1).SequenceEqual(new[] { inner }));
        Press(Keys.Escape);
    }

    static void FoldersAnywhere()
    {
        // 임시 폴더는 AppData 아래라 전체 검색에서 빠진다. 사용자 폴더에 잠깐 만든다.
        string stem = "tvany" + Path.GetFileName(root).Substring(10);
        string home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "trove-e2e-home");
        string dir = Path.Combine(home, stem + "-project"), often = Path.Combine(home, "x-" + stem + "-often");
        Directory.CreateDirectory(dir);
        Directory.CreateDirectory(often);
        try
        {
            Thread.Sleep(3000);
            FocusTarget();
            Win(Keys.Z);
            Until(IsOpen, 3000);
            string scattered = stem.Substring(0, 3) + stem.Substring(5) + "prjct";
            TypeText(scattered);
            Check("가 본 적 없는 폴더도 퍼지로 찾는다", () => Top(1).SequenceEqual(new[] { stem + "-project" }), 6000);
            Shot("folders-anywhere");
            Press(Keys.Escape);
            Until(() => !IsOpen(), 2000);

            Win(Keys.Z);
            Until(IsOpen, 3000);
            TypeText(stem);
            Check("더 정확한 것이 먼저다", () => Top(2).SequenceEqual(new[] { stem + "-project", "x-" + stem + "-often" }), 6000);
            Press(Keys.Down);
            Press(Keys.Enter);
            Until(() => Location() == often, 3000);
            Press(Keys.Escape);
            Until(() => !IsOpen(), 2000);
            Win(Keys.Z);
            Until(IsOpen, 3000);
            TypeText(stem);
            Check("들어가 본 폴더가 앞선다", () => Top(2).SequenceEqual(new[] { "x-" + stem + "-often", stem + "-project" }), 6000);
            Press(Keys.Escape);
            Until(() => !IsOpen(), 2000);
        }
        finally { Directory.Delete(home, true); }
    }

    /// <summary>탐색기를 거치지 않고 폴더 모드에서 path를 연다.</summary>
    static void Browse(string path)
    {
        FocusTarget();
        Win(Keys.F);
        Until(IsOpen, 3000);
        TypeText(Path.GetFileName(path));
        Until(() => Top(1).SequenceEqual(new[] { Path.GetFileName(path) }), 8000);
        Press(Keys.Enter);
        if (!Until(() => Mode() == "Folders" && Location() == path, 4000)) throw new Exception("폴더로 들어가지 못했다: " + path);
    }

    static void VimKeys()
    {
        string dir = Path.Combine(root, "tvvim" + Path.GetFileName(root).Substring(10));
        Directory.CreateDirectory(Path.Combine(dir, "a-sub"));
        for (int i = 0; i < 40; i++) File.WriteAllText(Path.Combine(dir, "v" + i.ToString("00") + ".txt"), "");
        Thread.Sleep(3000);
        Browse(dir);
        Until(() => Selected() == "a-sub", 3000);
        Ctrl(Keys.D);
        Check("Ctrl+D가 반 페이지 내려간다", () => Selected() == "v03.txt" || Selected() == "v04.txt" || Selected() == "v05.txt");
        Ctrl(Keys.U);
        Check("Ctrl+U가 반 페이지 올라간다", () => Selected() == "a-sub");
        TypeText("v3 zz");
        Ctrl(Keys.W);
        Check("Ctrl+W가 낱말을 지운다", () => QueryText() == "v3 ");
        Ctrl(Keys.W);
        Until(() => QueryText() == "", 1000);

        // 한글 상태로 명령 모드에 들어가도 글자 키가 명령이어야 한다.
        Press(Keys.HangulMode);
        Ctrl(Keys.OemOpenBrackets);
        Check("Ctrl+[가 명령 모드를 켠다", () => Shown("Badge"));
        Press(Keys.J);
        Press(Keys.J);
        Check("한글 상태에서도 jj가 두 줄 내려간다", () => Selected() == "v01.txt" && QueryText() == "");
        Shot("command-mode");
        Press(Keys.K);
        Check("k가 올라간다", () => Selected() == "v00.txt");
        Shift(Keys.G);
        Check("G가 맨 끝으로 간다", () => Selected() == "v39.txt");
        Press(Keys.G);
        Press(Keys.G);
        Check("gg가 맨 처음으로 간다", () => Selected() == "a-sub");
        Shift(Keys.L);
        Check("L이 화면 맨 아래 행으로 간다", () => Selected() != "a-sub" && RowVisible(Selected()));
        Shift(Keys.H);
        Check("H가 화면 맨 위 행으로 간다", () => Selected() == "a-sub");
        Press(Keys.L);
        Check("l이 폴더로 들어간다", () => Location() == Path.Combine(dir, "a-sub"));
        Press(Keys.H);
        Check("h가 상위 폴더로 간다", () => Location() == dir);
        Press(Keys.G);
        Press(Keys.T);
        Check("gt가 다음 기능으로 간다", () => Mode() == "Clipboard");
        Press(Keys.G);
        Shift(Keys.T);
        Check("gT가 이전 기능으로 간다", () => Mode() == "Folders");
        Press(Keys.OemQuestion);
        Check("/가 검색으로 돌아온다", () => !Shown("Badge") && QueryText() == "");
        foreach (Keys k in new[] { Keys.G, Keys.K, Keys.S }) Press(k);
        Check("돌아오면 한글 입력도 이어진다", () => QueryText() == "한");
        Press(Keys.HangulMode);
        Ctrl(Keys.OemOpenBrackets);
        Press(Keys.Q);
        Check("q가 창을 닫는다", () => !IsOpen());
        Win(Keys.F);
        Until(IsOpen, 3000);
        TypeText("jk");
        Check("다시 열면 검색 상태다", () => QueryText() == "jk");
        Press(Keys.Escape);
    }

    static void FilePictures()
    {
        string dir = Path.Combine(root, "tvpic" + Path.GetFileName(root).Substring(10));
        Directory.CreateDirectory(dir);
        SavePicture(Path.Combine(dir, "p1.png"), 1200, 600, System.Drawing.Imaging.ImageFormat.Png, 96, 1);
        // 눕혀 저장하고 돌리라고 적은 휴대폰 사진. 인쇄용 DPI도 적혀 있다.
        SavePicture(Path.Combine(dir, "p2.jpg"), 1200, 600, System.Drawing.Imaging.ImageFormat.Jpeg, 300, 6);
        File.WriteAllText(Path.Combine(dir, "p3.png"), "not a picture");
        File.WriteAllText(Path.Combine(dir, "p2a.txt"), "x");
        Thread.Sleep(3000);

        FocusTarget();
        Win(Keys.F);
        Until(IsOpen, 3000);
        TypeText(Path.GetFileName(dir) + "\\ p1.png");
        Check("파일 검색에서 이미지를 고르면 미리보기가 나온다", () => Top(1).SequenceEqual(new[] { "p1.png" }) && ById("PreviewPicture").Current.BoundingRectangle.Width > 200, 8000);
        Shot("file-picture");
        Press(Keys.Space);
        Check("검색어를 치던 중의 Space는 띄어쓰기다", () => QueryText().EndsWith("p1.png ") && Viewer() == null);
        Until(() => Top(1).Count == 1, 3000);
        Press(Keys.Down);
        Press(Keys.Space);
        Check("목록을 옮긴 뒤 Space가 크게 띄운다", () => Near(Picture().Width / Picture().Height * 100, 200) && Picture().Width > 1000, 5000);
        Shot("file-picture-large");
        double width = Picture().Width;
        Press(Keys.Oemplus);
        Check("크게 보는 중 +가 키운다", () => Near(Picture().Width, width * 1.2));
        Press(Keys.D0);
        Check("0이 처음 크기로 되돌린다", () => Near(Picture().Width, width));
        Press(Keys.Space);
        Check("Space를 다시 누르면 목록으로 돌아온다", () => IsOpen() && Viewer() == null);
        Press(Keys.Escape);

        Browse(dir);
        Until(() => Selected() == "p1.png", 3000);
        Press(Keys.Space);
        Until(() => Picture().Width > 1000, 4000);
        Press(Keys.J);
        Check("크게 보는 중 j가 다음 이미지로 가고, 세워서 보여준다", () => Selected() == "p2.jpg" && Near(Picture().Height / Picture().Width * 100, 200), 5000);
        Press(Keys.J);
        Check("깨진 이미지는 알리고 목록으로 돌아온다", () => Selected() == "p3.png" && Viewer() == null && StatusText().Contains("열 수 없습니다"), 5000);
        Press(Keys.Up);
        Until(() => Selected() == "p2a.txt", 2000);
        Check("글 파일에는 미리보기가 없다", () => !Shown("PreviewPicture"));
        Press(Keys.Up);
        Check("300dpi 사진도 미리보기 칸을 채운다", () => Selected() == "p2.jpg" && ById("PreviewPicture").Current.BoundingRectangle.Height > 400, 4000);
        Press(Keys.Escape);
    }

    static string StatusText() { return ById("Status").Current.Name; }

    static void SavePicture(string path, int width, int height, System.Drawing.Imaging.ImageFormat format, float dpi, short orientation)
    {
        using (var image = new Bitmap(width, height))
        {
            image.SetResolution(dpi, dpi);
            using (Graphics g = Graphics.FromImage(image)) { g.Clear(Color.SteelBlue); g.FillRectangle(Brushes.Gold, 0, 0, width / 4, height / 2); }
            if (orientation != 1)
            {
                var tag = (System.Drawing.Imaging.PropertyItem)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(System.Drawing.Imaging.PropertyItem));
                tag.Id = 0x112;
                tag.Type = 3;
                tag.Len = 2;
                tag.Value = BitConverter.GetBytes(orientation);
                image.SetPropertyItem(tag);
            }
            image.Save(path, format);
        }
    }

    static void Wheel()
    {
        string dir = Path.Combine(root, "wheel");
        Directory.CreateDirectory(dir);
        for (int i = 0; i < 30; i++) File.WriteAllText(Path.Combine(dir, "w" + i.ToString("00") + ".txt"), "");
        string stem = Path.GetFileName(root).Replace("trove-e2e-", "tvfile") + "dir";
        FocusTarget();
        Win(Keys.F);
        Until(IsOpen, 3000);
        TypeText(stem);
        Until(() => Top(1).SequenceEqual(new[] { stem }), 8000);
        Press(Keys.Enter);
        Until(() => Mode() == "Folders" && QueryText() == "", 3000);
        Press(Keys.Back);
        Until(() => Location() == root, 3000);
        TypeText("^wheel$");
        Until(() => Top(2).SequenceEqual(new[] { "wheel" }), 3000);
        Press(Keys.Enter);
        Until(() => Location() == dir && Selected() == "w00.txt", 3000);
        System.Windows.Rect list = ById("Results").Current.BoundingRectangle;
        SetCursorPos((int)(list.X + list.Width / 2), (int)(list.Y + list.Height / 2));
        Thread.Sleep(200);
        Scroll(-120);
        Check("휠을 한 칸 내리면 선택이 한 줄 내려간다", () => Selected() == "w01.txt");
        for (int i = 0; i < 19; i++) Scroll(-120);
        Check("계속 내리면 선택과 목록이 함께 내려간다", () => Selected() == "w20.txt" && RowVisible("w20.txt") && !RowVisible("w00.txt"));
        Scroll(-60);
        Scroll(-60);
        Check("잘게 나뉜 휠은 모아서 한 줄로 센다", () => Selected() == "w21.txt");
        for (int i = 0; i < 25; i++) Scroll(120);
        Check("휠을 올리면 맨 위에서 멈춘다", () => Selected() == "w00.txt" && RowVisible("w00.txt"));
        SetCursorPos((int)(list.X + list.Width / 2), (int)(list.Y + list.Height / 2) + 4);
        Check("마우스를 움직이면 그 행을 고른다", () => Selected() != "w00.txt");
        int under = int.Parse(Selected().Substring(1, 2));
        Scroll(-120);
        Check("휠은 고른 행에서 이어서 움직인다", () => Selected() == "w" + (under + 1).ToString("00") + ".txt");
        Press(Keys.Escape);
        Until(() => !IsOpen(), 2000);
        Win(Keys.V);
        Until(() => IsOpen() && Top(3).Count == 3, 3000);
        Check("멈춘 커서 아래에 창이 떠도 첫 행을 고른다", () => Selected() == Top(1)[0]);
        Scroll(-120);
        Check("창이 뜬 직후의 첫 휠도 선택을 옮긴다", () => Selected() == Top(2)[1]);
        Press(Keys.Escape);
    }

    static void LargePicture()
    {
        using (var image = new Bitmap(1600, 900))
        {
            using (Graphics g = Graphics.FromImage(image)) { g.Clear(Color.SteelBlue); g.FillEllipse(Brushes.Gold, 500, 150, 600, 600); }
            Clipboard.SetDataObject(image, true, 20, 50);
        }
        Thread.Sleep(1000);
        FocusTarget();
        Win(Keys.V);
        Until(() => IsOpen() && Selected() == "이미지 1600×900", 4000);
        Check("캡처 이미지가 미리보기 칸을 가로로 채운다", () =>
        {
            System.Windows.Rect picture = ById("PreviewPicture").Current.BoundingRectangle, window = Window().Current.BoundingRectangle;
            return picture.Width > window.Width * 0.42 && Math.Abs(picture.Width / picture.Height - 16.0 / 9) < 0.03;
        });
        Shot("large-picture");
        Ctrl(Keys.P);
        Rectangle area = Screen.PrimaryScreen.WorkingArea;
        double fit = Math.Min(2, 0.8 * Math.Min(area.Width / 1600.0, area.Height / 900.0));
        Check("Ctrl+P가 이미지를 크게 띄운다", () => Near(Picture().Width, 1600 * fit) && Near(Picture().Height, 900 * fit));
        Check("화면 가운데에 뜬다", () => Near(Picture().X + Picture().Width / 2, area.X + area.Width / 2.0) && Near(Picture().Y + Picture().Height / 2, area.Y + area.Height / 2.0));
        Check("키보드는 Trove 창이 계속 받는다", () => ForegroundPid() == app.Id && Query().Current.HasKeyboardFocus);
        Thread.Sleep(300);
        System.Windows.Rect first = Picture();
        double middle = first.Y + first.Height / 2, center = first.X + first.Width / 2;
        Check("이미지가 네 변 끝까지 그려진다", () => IsBlue(first.X + 3, middle) && IsBlue(first.Right - 4, middle) && IsBlue(center, first.Y + 3) && IsBlue(center, first.Bottom - 4));
        Check("모서리가 둥글다", () => !IsBlue(first.X + 1, first.Y + 1) && !IsBlue(first.Right - 2, first.Bottom - 2));
        Check("이미지 밖은 뒤의 창이 클릭을 받는다", () => PidAt(area.X + 5, area.Y + 5) != app.Id && PidAt((int)first.X + 20, (int)first.Y + 20) == app.Id);

        var at = new Point((int)(first.X + first.Width / 4), (int)(first.Y + first.Height / 3));
        SetCursorPos(at.X, at.Y);
        Thread.Sleep(150);
        Stopwatch clock = Stopwatch.StartNew();
        for (int i = 0; i < 3; i++) Scroll(-120);
        Check("휠을 내리면 이미지가 작아진다", () => Near(Picture().Width, 1600 * fit / Math.Pow(1.2, 3)));
        Console.WriteLine("  세 칸 줄이는 데 " + clock.ElapsedMilliseconds + "ms (입력 간격 150ms 포함)");
        System.Windows.Rect less = Picture();
        Check("커서 아래의 점이 제자리에 있다", () => Near((at.X - less.X) / less.Width * 100, 25) && Near((at.Y - less.Y) / less.Height * 100, 33.3));
        Check("휠은 뒤의 목록을 움직이지 않는다", () => Selected() == "이미지 1600×900");
        Drag(at, new Point(at.X + 120, at.Y - 60));
        Check("끌면 이미지가 따라 움직이고 닫히지 않는다", () => Viewer() != null && Math.Abs(Picture().X - (less.X + 120)) < 12 && Math.Abs(Picture().Y - (less.Y - 60)) < 12);
        for (int i = 0; i < 6; i++) Scroll(120);
        Check("휠을 올리면 이미지가 커진다", () => Near(Picture().Width, 1600 * fit * Math.Pow(1.2, 3)));

        Press(Keys.Escape);
        Check("Esc는 크게 보기만 닫는다", () => IsOpen() && Viewer() == null);
        Ctrl(Keys.P);
        Until(() => Picture().Width > 1000, 3000);
        Click(new Point(area.X + area.Width / 2, area.Y + area.Height / 2));
        Check("이미지를 클릭하면 목록으로 돌아온다", () => IsOpen() && Viewer() == null);
        Ctrl(Keys.P);
        Until(() => Picture().Width > 1000, 3000);
        Press(Keys.Down);
        Check("크게 보는 중의 아래 키는 다음 이미지로 건너뛴다", () => Viewer() != null && Selected() == "이미지 64×48");
        Press(Keys.Down);
        Check("이미지가 더 없으면 그대로 있는다", () => Viewer() != null && Selected() == "이미지 64×48");
        Press(Keys.Up);
        Until(() => Selected() == "이미지 1600×900", 2000);
        Press(Keys.Space);
        Until(() => Viewer() == null, 2000);
        Press(Keys.Down);
        Until(() => Selected() != "이미지 1600×900", 2000);
        Ctrl(Keys.P);
        Check("글 항목에서는 Ctrl+P가 아무 일도 하지 않는다", () => IsOpen() && Viewer() == null);
        Press(Keys.Up);
        Until(() => Selected() == "이미지 1600×900", 2000);
        System.Windows.Rect small = ById("PreviewPicture").Current.BoundingRectangle;
        Click(new Point((int)(small.X + small.Width / 2), (int)(small.Y + small.Height / 2)));
        Check("미리보기 이미지를 클릭해도 크게 보인다", () => Picture().Width > 1000);
        SetTargetText("");
        Press(Keys.Enter);
        Check("크게 보는 중에 Enter를 누르면 붙여넣고 모두 닫힌다", () => !IsOpen() && Viewer() == null && GetForegroundWindow() == target.WindowHandle);
    }

    static AutomationElement Viewer()
    {
        var match = new AndCondition(new PropertyCondition(AutomationElement.ProcessIdProperty, app.Id), new PropertyCondition(AutomationElement.NameProperty, "Trove 이미지"));
        AutomationElement w = Window();
        AutomationElement v = AutomationElement.RootElement.FindFirst(TreeScope.Children, match) ?? (w == null ? null : w.FindFirst(TreeScope.Children, match));
        return v == null || v.Current.IsOffscreen ? null : v;
    }

    static AutomationElement InViewer(string id)
    {
        AutomationElement v = Viewer();
        if (v == null) throw new ElementNotAvailableException("뷰어가 없다");
        AutomationElement e = v.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id));
        if (e == null) throw new ElementNotAvailableException(id + "가 없다");
        return e;
    }

    static System.Windows.Rect Picture() { return InViewer("FullPicture").Current.BoundingRectangle; }

    static bool Near(double a, double b) { return Math.Abs(a - b) < 4; }

    static bool IsBlue(double x, double y)
    {
        using (var pixel = new Bitmap(1, 1))
        {
            using (Graphics g = Graphics.FromImage(pixel)) g.CopyFromScreen((int)x, (int)y, 0, 0, pixel.Size);
            Color c = pixel.GetPixel(0, 0), want = Color.SteelBlue;
            return Math.Abs(c.R - want.R) + Math.Abs(c.G - want.G) + Math.Abs(c.B - want.B) < 12;
        }
    }

    static int PidAt(int x, int y)
    {
        int pid;
        GetWindowThreadProcessId(WindowFromPoint(new Point(x, y)), out pid);
        return pid;
    }

    static void Memory()
    {
        Thread.Sleep(6000);
        app.Refresh();
        long megabytes = app.PrivateMemorySize64 >> 20;
        Console.WriteLine("  창을 닫고 6초 뒤 전용 메모리 " + megabytes + "MB");
        Check("쉬는 동안 전용 메모리가 130MB보다 작다", () => megabytes < 130);
    }

    static string SelectedQuery()
    {
        return string.Concat(((TextPattern)Query().GetCurrentPattern(TextPattern.Pattern)).GetSelection().Select(r => r.GetText(-1)));
    }

    static void Editing()
    {
        FocusTarget();
        Win(Keys.V);
        Until(IsOpen, 3000);
        TypeText("hello world");
        Ctrl(Keys.A);
        Check("Ctrl+A가 검색어를 모두 고른다", () => SelectedQuery() == "hello world");
        Shot("select-all");
        Ctrl(Keys.C);
        Check("Ctrl+C가 고른 검색어를 복사한다", () => Clipboard.GetText() == "hello world" && QueryText() == "hello world");
        Ctrl(Keys.X);
        Check("Ctrl+X가 검색어를 잘라낸다", () => QueryText() == "" && Clipboard.GetText() == "hello world");
        Ctrl(Keys.V);
        Check("Ctrl+V가 검색창에 붙여넣는다", () => QueryText() == "hello world");
        Ctrl(Keys.Z);
        Check("Ctrl+Z가 되돌린다", () => QueryText() == "");
        TypeText("hello world");
        System.Windows.Rect box = Query().Current.BoundingRectangle;
        int y = (int)(box.Y + box.Height / 2);
        Drag(new Point((int)box.X + 2, y), new Point((int)box.X + 400, y));
        Check("마우스로 끌어 검색어를 고른다", () => IsOpen() && SelectedQuery() == "hello world");
        Click(new Point((int)box.X + 400, y));
        Drag(new Point((int)box.X - 25, y), new Point((int)box.X + 400, y));
        Check("돋보기에서 끌기 시작해도 고른다", () => IsOpen() && SelectedQuery() == "hello world");
        Click(new Point((int)box.X + 400, y));
        Drag(new Point((int)box.X + 400, (int)box.Y + 4), new Point((int)box.X + 6, (int)box.Y + 4));
        Check("글자 위쪽 여백에서 거꾸로 끌어도 고른다", () => IsOpen() && SelectedQuery() == "hello world");
        Click(new Point((int)box.X + 400, y));
        Check("검색창을 클릭하면 선택이 풀리고 창은 그대로다", () => IsOpen() && SelectedQuery() == "");
        Click(new Point((int)box.X + 15, y));
        Thread.Sleep(30);
        Click(new Point((int)box.X + 15, y));
        Check("두 번 클릭하면 낱말을 고른다", () => SelectedQuery().Trim() == "hello");
        Shift(Keys.Home);
        Ctrl(Keys.A);
        Press(Keys.Back);
        Check("모두 고르고 지울 수 있다", () => QueryText() == "");

        Press(Keys.HangulMode);
        foreach (Keys k in new[] { Keys.G, Keys.K, Keys.S, Keys.R, Keys.M, Keys.F }) Press(k);
        Check("한글을 조합 중이다", () => QueryText() == "한글");
        Ctrl(Keys.A);
        Check("한글 조합 중 Ctrl+A가 모두 고른다", () => SelectedQuery() == "한글");
        Ctrl(Keys.X);
        Check("한글 조합 중이던 검색어를 Ctrl+X로 잘라낸다", () => QueryText() == "" && Clipboard.GetText() == "한글");
        Press(Keys.HangulMode);
        Press(Keys.Escape);
        FocusTarget();
        Check("닫은 뒤 다른 창을 클릭할 수 있다", () => GetForegroundWindow() == target.WindowHandle);
    }

    static void Drag(Point from, Point to)
    {
        if (humanInput) throw new HumanInputException();
        SetCursorPos(from.X, from.Y);
        Thread.Sleep(100);
        MouseButton(2);
        for (int i = 1; i <= 8; i++) { SetCursorPos(from.X + (to.X - from.X) * i / 8, from.Y + (to.Y - from.Y) * i / 8); Thread.Sleep(25); }
        MouseButton(4);
        Thread.Sleep(100);
    }

    static void MouseButton(uint flag)
    {
        var button = new INPUT { type = 0 };
        button.u.mi.dwFlags = flag;
        SendInput(1, new[] { button }, Marshal.SizeOf(typeof(INPUT)));
    }

    static bool RowVisible(string name)
    {
        AutomationElement list = ById("Results");
        AutomationElement row = list.FindFirst(TreeScope.Children, new PropertyCondition(AutomationElement.NameProperty, name));
        return row != null && !row.Current.IsOffscreen && list.Current.BoundingRectangle.Contains(row.Current.BoundingRectangle);
    }

    static void MakeShortcut(string path, string target)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        dynamic link = shell.CreateShortcut(path);
        link.TargetPath = target;
        link.Save();
    }

    static void Folders()
    {
        string stem = Path.GetFileName(root).Replace("trove-e2e-", "tvdir");
        string dir = Path.Combine(root, stem);
        string inner = Path.Combine(dir, "inner");
        Directory.CreateDirectory(inner);
        File.WriteAllText(Path.Combine(dir, "note.txt"), "x");
        Process.Start("explorer.exe", "\"" + dir + "\"");
        if (!Until(() => ExplorerShows(dir), 10000)) throw new Exception("탐색기가 열리지 않았다");
        Thread.Sleep(2500);
        CloseTestExplorers();
        FocusTarget();
        Win(Keys.Z);
        Until(IsOpen, 3000);
        Shot("folders");
        TypeText(stem);
        Check("탐색기에서 들어간 폴더가 목록에 있다", () => Top(1).SequenceEqual(new[] { stem }), 4000);
        Press(Keys.Enter);
        Check("Enter로 폴더 안에 들어간다", () => IsOpen() && Location() == dir && Top(5).SequenceEqual(new[] { "inner", "note.txt" }));
        Check("들어가면 검색어가 비워진다", () => QueryText() == "");
        Shot("folders-browse");
        Ctrl(Keys.L);
        Check("Ctrl+L이 하위 폴더로 들어간다", () => Location() == inner);
        Ctrl(Keys.H);
        Check("Ctrl+H가 상위 폴더로 간다", () => Location() == dir);
        Press(Keys.Back);
        Check("빈 검색어에서 Backspace가 상위 폴더로 간다", () => Location() == root);
        TypeText(stem);
        Until(() => Top(1).SequenceEqual(new[] { stem }), 3000);
        Press(Keys.Enter);
        Until(() => Location() == dir && Selected() == "inner", 3000);
        Ctrl(Keys.Enter);
        Check("Ctrl+Enter가 폴더를 탐색기로 연다", () => ExplorerShows(inner), 10000);
        Check("탐색기로 열면 창이 닫힌다", () => !IsOpen());
        Check("연 탐색기가 앞에 온다", () => TestExplorers().Any(e => (int)e.Value.HWND == GetForegroundWindow().ToInt32()));
        CloseTestExplorers();
    }

    static void ImagesAndPrivate()
    {
        using (var red = new Bitmap(64, 48))
        {
            using (Graphics g = Graphics.FromImage(red)) g.Clear(Color.Red);
            Clipboard.SetDataObject(red, true, 20, 50);
        }
        Thread.Sleep(600);
        Copy("trove-e2e after image");
        var secret = new DataObject();
        secret.SetData(DataFormats.UnicodeText, "trove-e2e private");
        secret.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(new byte[4]));
        secret.SetData("Clipboard Viewer Ignore", new MemoryStream(new byte[4]));
        Clipboard.SetDataObject(secret, true, 20, 50);
        Thread.Sleep(600);
        FocusTarget();
        Win(Keys.V);
        Check("비공개로 표시한 복사는 기록하지 않는다", () => Top(2).SequenceEqual(new[] { "trove-e2e after image", "이미지 64×48" }));
        Shot("clipboard-image");
        Press(Keys.Down);
        Until(() => Selected() == "이미지 64×48", 2000);
        Check("미리보기에 고른 항목이 보인다", () => ById("PreviewInfo").Current.Name == "이미지 64×48");
        Ctrl(Keys.Y);
        Check("이미지를 다시 클립보드에 올린다", () =>
        {
            using (var image = Clipboard.GetImage() as Bitmap)
                return image != null && image.Width == 64 && image.Height == 48 && image.GetPixel(10, 10).ToArgb() == Color.Red.ToArgb();
        });
        FocusTarget();
        Win(Keys.V);
        Until(() => Top(2).Count == 2 && Top(2)[1] == "trove-e2e after image", 3000);
        System.Windows.Rect row = ById("Results").FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem))[1].Current.BoundingRectangle;
        Click(new Point((int)(row.X + row.Width / 2), (int)(row.Y + row.Height / 2)));
        Check("행을 클릭하면 붙여넣는다", () => !IsOpen() && TargetText() == "trove-e2e after image");
    }

    // ---- 화면 읽기 ----

    static AutomationElement Window()
    {
        return AutomationElement.RootElement.FindFirst(TreeScope.Children, new AndCondition(
            new PropertyCondition(AutomationElement.ProcessIdProperty, app.Id),
            new PropertyCondition(AutomationElement.NameProperty, "Trove")));
    }

    static bool IsOpen()
    {
        AutomationElement w = Window();
        return w != null && !w.Current.IsOffscreen;
    }

    static AutomationElement ById(string id)
    {
        AutomationElement w = Window();
        if (w == null) throw new ElementNotAvailableException("창이 없다");
        AutomationElement e = w.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id));
        if (e == null) throw new ElementNotAvailableException(id + "가 없다");
        return e;
    }

    /// <summary>접힌 요소는 자동화 트리에서 아예 빠진다.</summary>
    static bool Shown(string id)
    {
        AutomationElement e = Window().FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id));
        return e != null && !e.Current.IsOffscreen;
    }

    static AutomationElement Query() { return ById("Query"); }
    static string QueryText() { return ((ValuePattern)Query().GetCurrentPattern(ValuePattern.Pattern)).Current.Value; }
    static string Location() { return ById("Location").Current.Name; }

    static string Mode()
    {
        return new[] { "Clipboard", "Files", "Folders" }.FirstOrDefault(m =>
            ((SelectionItemPattern)ById("Tab." + m).GetCurrentPattern(SelectionItemPattern.Pattern)).Current.IsSelected);
    }

    static List<string> Top(int count)
    {
        return ById("Results").FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem))
            .Cast<AutomationElement>().Take(count).Select(e => e.Current.Name).ToList();
    }

    static string Selected()
    {
        AutomationElement[] s = ((SelectionPattern)ById("Results").GetCurrentPattern(SelectionPattern.Pattern)).Current.GetSelection();
        return s.Length == 1 ? s[0].Current.Name : null;
    }

    static void Shot(string name)
    {
        Thread.Sleep(350);
        AutomationElement w = Window();
        if (w == null) return;
        System.Windows.Rect r = w.Current.BoundingRectangle;
        if (r.IsEmpty) return;
        using (var bmp = new Bitmap((int)r.Width, (int)r.Height))
        {
            using (Graphics g = Graphics.FromImage(bmp)) g.CopyFromScreen((int)r.X, (int)r.Y, 0, 0, bmp.Size);
            bmp.Save(Path.Combine(shots, name + ".png"));
        }
    }

    // ---- 탐색기: 이 테스트의 임시 폴더를 보여주는 창만 다룬다 ----

    static List<KeyValuePair<string, dynamic>> TestExplorers()
    {
        var found = new List<KeyValuePair<string, dynamic>>();
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
        dynamic windows = shell.Windows();
        for (int i = 0; i < windows.Count; i++)
        {
            try
            {
                dynamic w = windows.Item(i);
                if (w == null) continue;
                string url = w.LocationURL;
                if (string.IsNullOrEmpty(url)) continue;
                string path = new Uri(url).LocalPath;
                if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) found.Add(new KeyValuePair<string, dynamic>(path, w));
            }
            catch (COMException) { }
        }
        return found;
    }

    static bool ExplorerShows(string path) { return TestExplorers().Any(e => string.Equals(e.Key, path, StringComparison.OrdinalIgnoreCase)); }

    static void CloseTestExplorers()
    {
        foreach (KeyValuePair<string, dynamic> e in TestExplorers())
            try { e.Value.Quit(); } catch (COMException) { }
    }

    // ---- 클립보드와 대상 창 ----

    static IDataObject CopyClipboard()
    {
        IDataObject live = Clipboard.GetDataObject();
        if (live == null) return null;
        var copy = new DataObject();
        bool any = false;
        foreach (string f in new[] { DataFormats.UnicodeText, DataFormats.Html, DataFormats.Rtf, DataFormats.FileDrop, DataFormats.Bitmap })
        {
            object data = live.GetDataPresent(f) ? live.GetData(f) : null;
            if (data != null) { copy.SetData(f, data); any = true; }
        }
        return any ? copy : null;
    }

    static void Copy(string text) { Clipboard.SetDataObject(text, true, 20, 50); Thread.Sleep(400); }
    static string TargetText() { return (string)target.Invoke((Func<string>)(() => target.Box.Text)); }
    static void SetTargetText(string text) { target.Invoke((Action)(() => target.Box.Text = text)); }

    static void FocusTarget()
    {
        SetTargetText("");
        Click(target.ClickPoint);
        if (!Until(() => GetForegroundWindow() == target.WindowHandle, 3000)) throw new Exception("대상 창에 포커스를 주지 못했다");
    }

    static int ForegroundPid() { int pid; GetWindowThreadProcessId(GetForegroundWindow(), out pid); return pid; }

    // ---- 실행 도우미 ----

    static void Run(string name, Action scenario)
    {
        if (only != null && !only.Split(',').Contains(name)) return;
        Console.WriteLine("[" + name + "]");
        try { scenario(); }
        catch (HumanInputException) { throw; }
        catch (Exception e) { failed++; Console.WriteLine("  FAIL 시나리오 중단: " + e.Message); }
    }

    static void Check(string what, Func<bool> condition, int timeout = 3000)
    {
        if (Until(condition, timeout)) { passed++; Console.WriteLine("  ok   " + what); return; }
        failed++;
        string state;
        try { state = IsOpen() ? "mode=" + Mode() + " query='" + QueryText() + "' selected='" + Selected() + "' top=[" + string.Join(" | ", Top(4)) + "]" : "창 닫힘, target='" + TargetText() + "'"; }
        catch (Exception e) { state = e.Message; }
        Console.WriteLine("  FAIL " + what + "  (" + state + ")");
    }

    static bool Until(Func<bool> condition, int timeout)
    {
        Stopwatch sw = Stopwatch.StartNew();
        do
        {
            if (humanInput) throw new HumanInputException();
            try { if (condition()) return true; }
            catch (ElementNotAvailableException) { }
            catch (InvalidOperationException) { }
            catch (ExternalException) { }
            Thread.Sleep(40);
        } while (sw.ElapsedMilliseconds < timeout);
        return false;
    }

    static bool WaitForIdle(int seconds, int limit)
    {
        for (int i = 0; i < limit; i++)
        {
            var info = new LASTINPUTINFO { cbSize = 8 };
            GetLastInputInfo(ref info);
            if ((uint)Environment.TickCount - info.dwTime >= seconds * 1000) return true;
            Thread.Sleep(1000);
        }
        return false;
    }

    // ---- 입력 ----

    static void Win(Keys k) { Chord(Keys.LWin, k); }
    static void Ctrl(Keys k) { Chord(Keys.ControlKey, k); }
    static void Shift(Keys k) { Chord(Keys.ShiftKey, k); }
    static void Chord(Keys modifier, Keys k) { Key(modifier, true); Key(k, true); Key(k, false); Key(modifier, false); Thread.Sleep(150); }
    static void Press(Keys k) { Key(k, true); Key(k, false); Thread.Sleep(80); }

    static void ReleaseModifiers()
    {
        foreach (Keys k in new[] { Keys.LWin, Keys.ControlKey, Keys.ShiftKey })
            if (GetAsyncKeyState((int)k) < 0) SendKey(k, false);
    }

    static void Key(Keys k, bool down)
    {
        if (humanInput) throw new HumanInputException();
        SendKey(k, down);
        Thread.Sleep(20);
    }

    static void SendKey(Keys k, bool down)
    {
        bool extended = k == Keys.LWin || k == Keys.Up || k == Keys.Down;
        var input = new INPUT { type = 1 };
        input.u.ki = new KEYBDINPUT { wVk = (ushort)k, wScan = (ushort)MapVirtualKey((uint)k, 0), dwFlags = (extended ? 1u : 0u) | (down ? 0u : 2u) };
        SendInput(1, new[] { input }, Marshal.SizeOf(typeof(INPUT)));
    }

    static void TypeText(string text)
    {
        foreach (char c in text)
        {
            if (humanInput) throw new HumanInputException();
            var down = new INPUT { type = 1 };
            down.u.ki = new KEYBDINPUT { wScan = c, dwFlags = 4 };
            var up = down;
            up.u.ki.dwFlags = 6;
            SendInput(2, new[] { down, up }, Marshal.SizeOf(typeof(INPUT)));
            Thread.Sleep(25);
        }
    }

    static void Click(Point p)
    {
        if (humanInput) throw new HumanInputException();
        SetCursorPos(p.X, p.Y);
        var down = new INPUT { type = 0 };
        down.u.mi.dwFlags = 2;
        var up = new INPUT { type = 0 };
        up.u.mi.dwFlags = 4;
        SendInput(2, new[] { down, up }, Marshal.SizeOf(typeof(INPUT)));
        Thread.Sleep(150);
    }

    static void Scroll(int delta)
    {
        if (humanInput) throw new HumanInputException();
        var wheel = new INPUT { type = 0 };
        wheel.u.mi.dwFlags = 0x800;
        wheel.u.mi.mouseData = unchecked((uint)delta);
        SendInput(1, new[] { wheel }, Marshal.SizeOf(typeof(INPUT)));
        Thread.Sleep(50);
    }

    static HookProc keyboardProc, mouseProc;

    static void StartHumanWatch()
    {
        var ready = new ManualResetEvent(false);
        var t = new Thread(() =>
        {
            keyboardProc = (code, w, l) =>
            {
                if (code >= 0 && (Marshal.ReadInt32(l, 8) & 0x10) == 0) humanInput = true;
                return CallNextHookEx(IntPtr.Zero, code, w, l);
            };
            // SetCursorPos로 옮긴 이동은 주입 표시가 없을 수 있어 버튼과 휠만 사람 입력으로 본다.
            mouseProc = (code, w, l) =>
            {
                if (code >= 0 && (int)w != 0x200 && (Marshal.ReadInt32(l, 12) & 1) == 0) humanInput = true;
                return CallNextHookEx(IntPtr.Zero, code, w, l);
            };
            SetWindowsHookEx(13, keyboardProc, GetModuleHandle(null), 0);
            SetWindowsHookEx(14, mouseProc, GetModuleHandle(null), 0);
            ready.Set();
            Application.Run();
        });
        t.IsBackground = true;
        t.Start();
        ready.WaitOne();
    }

    sealed class HumanInputException : Exception { }

    sealed class TargetForm : Form
    {
        public readonly TextBox Box = new TextBox { Multiline = true, Dock = DockStyle.Fill };
        public IntPtr WindowHandle;
        public Point ClickPoint;

        public TargetForm()
        {
            Text = "Trove E2E 테스트 중";
            StartPosition = FormStartPosition.Manual;
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            Bounds = new Rectangle(area.Left + 10, area.Bottom - 170, 420, 160);
            TopMost = true;
            Controls.Add(Box);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            WindowHandle = Handle;
            ClickPoint = PointToScreen(new Point(60, 60));
        }
    }

    delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);
    struct LASTINPUTINFO { public int cbSize; public uint dwTime; }
    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Explicit)] struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public InputUnion u; }
    [DllImport("user32")] static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32")] static extern uint MapVirtualKey(uint code, uint type);
    [DllImport("user32")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32")] static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
    [DllImport("user32")] static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
    [DllImport("user32")] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
    [DllImport("user32")] static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
}
