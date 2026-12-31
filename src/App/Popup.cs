using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Threading;

namespace Trove
{
    public sealed class ModeTab : INotifyPropertyChanged
    {
        readonly Action<ModeTab> chosen;
        bool isSelected;

        public ModeTab(IMode mode, string shortcut, Action<ModeTab> chosen)
        {
            Mode = mode;
            Shortcut = shortcut;
            this.chosen = chosen;
        }

        public event PropertyChangedEventHandler PropertyChanged;

        public IMode Mode { get; private set; }
        public string Shortcut { get; private set; }
        public string Title { get { return Mode.Title; } }
        public string AutomationId { get { return "Tab." + Mode.Id; } }

        /// <summary>화면이나 UI 자동화가 켜면 chosen을 부른다.</summary>
        public bool IsSelected
        {
            get { return isSelected; }
            set
            {
                if (isSelected == value) return;
                isSelected = value;
                if (PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs("IsSelected"));
                if (value) chosen(this);
            }
        }
    }

    /// <summary>모드 하나를 보여주는 창. 모드를 구분하지 않고 Outcome만 해석한다.</summary>
    public sealed class Popup
    {
        readonly Window window;
        readonly TextBox query;
        readonly ListBox results;
        const string CommandHint = "j/k 이동 · h/l 뒤로·앞으로 · gg/G 처음·끝 · y 복사 · dd 삭제 · / 검색";
        // 목록을 빠르게 훑는 동안 지나가는 이미지까지 읽지 않는다.
        static readonly TimeSpan PictureDelay = TimeSpan.FromMilliseconds(80);

        readonly TextBlock placeholder, location, status, hints, empty, previewText, previewInfo, badge;
        readonly FrameworkElement preview;
        readonly ImageViewer viewer;
        readonly Image previewPicture;
        readonly ModeTab[] tabs;
        readonly Func<string, Task<bool>> copy;
        readonly Action<Exception> failed;
        readonly double width, height;

        ModeTab current;
        IntPtr handle;
        IntPtr previousForeground;
        bool isOpen;

        // 창을 열거나 닫거나 모드를 바꾸면 달라진다. 그 전에 눌린 키의 명령은 버린다.
        int session;
        CancellationTokenSource searchCancel = new CancellationTokenSource();
        Task searching = Task.FromResult(0);
        Task lastCommand = Task.FromResult(0);
        bool settingQuery;
        bool enterHeld;
        // 글자 키를 검색어 대신 명령으로 읽는다.
        bool commanding;
        // 마지막으로 한 일이 글자 입력이 아니라 키보드로 목록을 옮긴 것이다.
        bool onList;
        readonly KeyMap keyMap = new KeyMap();
        readonly DispatcherTimer pictureTimer;
        int wheelRemainder;
        int dragAnchor;
        Point? mouseAt;
        // 결과에서 폴더로 들어가며 떠난 탭과 검색어. 그 탭으로 돌아오면 되살린다.
        ModeTab leftTab;
        string leftQuery;
        Key imePending = Key.None;

        /// <summary>붙여넣을 창이 앞에 오지 않아 클립보드에만 올렸다.</summary>
        public event Action PasteFailed;
        public event Action Closed;

        /// <param name="copy">글을 클립보드에 올린다. 못 올리면 false.</param>
        public Popup(IList<IMode> modes, IList<string> shortcuts, Func<string, Task<bool>> copy, Action<Exception> failed)
        {
            this.copy = copy;
            this.failed = failed;
            using (var xaml = Assembly.GetExecutingAssembly().GetManifestResourceStream("Popup.xaml"))
                window = (Window)XamlReader.Load(xaml);
            width = window.Width;
            height = window.Height;
            query = (TextBox)window.FindName("Query");
            results = (ListBox)window.FindName("Results");
            placeholder = (TextBlock)window.FindName("Placeholder");
            location = (TextBlock)window.FindName("Location");
            status = (TextBlock)window.FindName("Status");
            hints = (TextBlock)window.FindName("Hints");
            empty = (TextBlock)window.FindName("Empty");
            preview = (FrameworkElement)window.FindName("Preview");
            previewText = (TextBlock)window.FindName("PreviewText");
            previewInfo = (TextBlock)window.FindName("PreviewInfo");
            previewPicture = (Image)window.FindName("PreviewPicture");
            viewer = new ImageViewer(window, failed);
            viewer.Dismissed += viewer.Hide;
            viewer.Unreadable += () => SetStatus("이미지를 열 수 없습니다.", true);
            viewer.Toggled += UpdateTyping;
            badge = (TextBlock)window.FindName("Badge");
            pictureTimer = new DispatcherTimer { Interval = PictureDelay };
            pictureTimer.Tick += (s, e) => { pictureTimer.Stop(); previewPicture.DataContext = SelectedRow; };
            previewPicture.MouseLeftButtonUp += (s, e) => ToggleViewer();
            results.SelectionChanged += (s, e) => ShowPreview(SelectedRow);

            tabs = modes.Select((m, i) => new ModeTab(m, shortcuts[i], SwitchTo)).ToArray();
            ((ItemsControl)window.FindName("Tabs")).ItemsSource = tabs;

            var container = new Style(typeof(ListBoxItem), results.ItemContainerStyle);
            container.Setters.Add(new EventSetter(UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(OnRowPressed)));
            container.Setters.Add(new EventSetter(UIElement.PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler(OnRowReleased)));
            container.Setters.Add(new EventSetter(UIElement.MouseMoveEvent, new MouseEventHandler(OnRowMouseMove)));
            results.ItemContainerStyle = container;

            query.TextChanged += (s, e) =>
            {
                placeholder.Visibility = query.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
                viewer.Hide();
                onList = false;
                if (!settingQuery && isOpen) searching = Refresh(null);
            };
            var field = (FrameworkElement)window.FindName("Field");
            field.PreviewMouseLeftButtonDown += OnFieldPressed;
            field.MouseMove += OnFieldDragged;
            field.MouseLeftButtonUp += (s, e) => field.ReleaseMouseCapture();
            CommandManager.AddPreviewExecutedHandler(query, OnQueryCommand);
            window.PreviewKeyDown += OnKeyDown;
            window.PreviewKeyUp += (s, e) => { if (e.Key == Key.Return || e.ImeProcessedKey == Key.Return) enterHeld = false; };
            window.PreviewMouseWheel += OnWheel;
            window.Deactivated += (s, e) => Close(false);
            window.Closing += (s, e) => { e.Cancel = true; Close(true); };
        }

        public Window Window { get { return window; } }

        /// <summary>창 핸들을 미리 만들어 첫 단축키에도 빨리 뜨게 한다.</summary>
        public void Prepare()
        {
            handle = new WindowInteropHelper(window).EnsureHandle();
            WindowPlacement.StylePopup(handle);
        }

        /// <summary>닫혀 있으면 열고, 같은 모드면 닫고, 다른 모드면 바꾼다.</summary>
        public void Toggle(ModeId id)
        {
            var tab = tabs[(int)id];
            if (!isOpen) Open(tab);
            else if (tab == current) Close(true);
            else tab.IsSelected = true;
        }

        void Open(ModeTab tab)
        {
            previousForeground = Foreground.Current;
            bool dark = Theme.IsDark;
            Theme.Apply(window.Resources, dark);
            WindowPlacement.SetDarkFrame(handle, dark);

            isOpen = true;
            enterHeld = false;
            mouseAt = null;
            wheelRemainder = 0;
            leftTab = null;
            SetQuery("");
            Select(tab);
            SetCommanding(false);

            WindowPlacement.PlaceOnCursorMonitor(handle, width, height);
            window.Show();
            // 숨은 창은 DPI가 바뀌었다는 알림을 보인 뒤에야 받기도 한다.
            WindowPlacement.PlaceOnCursorMonitor(handle, width, height);
            Foreground.Take(handle);
            query.Focus();
        }

        void Close(bool restoreForeground)
        {
            if (!isOpen) return;
            isOpen = false;
            session++;
            searchCancel.Cancel();
            if (restoreForeground && Foreground.Current == handle) Foreground.Restore(previousForeground);
            viewer.Hide();
            window.Hide();
            results.ItemsSource = null;
            if (Closed != null) Closed();
        }

        void SwitchTo(ModeTab tab)
        {
            if (tab != current) Select(tab);
        }

        void Select(ModeTab tab)
        {
            session++;
            current = tab;
            if (tab == leftTab)
            {
                SetQuery(leftQuery);
                leftTab = null;
            }
            foreach (var t in tabs) t.IsSelected = t == tab;
            placeholder.Text = tab.Title + " 검색";
            if (!commanding) TextRuns.SetKeyHints(hints, tab.Mode.Hint);
            tab.Mode.Opened();
            searching = Refresh(null);
        }

        void SetQuery(string text)
        {
            settingQuery = true;
            query.Text = text;
            query.CaretIndex = text.Length;
            settingQuery = false;
        }

        /// <param name="keepIndex">null이면 모드가 정한 행을 고른다.</param>
        async Task Refresh(int? keepIndex)
        {
            searchCancel.Cancel();
            searchCancel = new CancellationTokenSource();
            var token = searchCancel.Token;

            ResultPage page;
            var canceled = new TaskCompletionSource<ResultPage>();
            // 끊긴 네트워크 폴더를 읽는 검색은 취소해도 한참 뒤에 끝난다. 기다리지 않는다.
            using (token.Register(() => canceled.TrySetCanceled()))
            {
                try
                {
                    page = await await Task.WhenAny(current.Mode.Search(query.Text, token), canceled.Task);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception e)
                {
                    failed(e);
                    page = new ResultPage { Notice = "검색하지 못했습니다: " + e.Message };
                }
            }
            if (!token.IsCancellationRequested) Show(page, keepIndex ?? page.Selected);
        }

        void Show(ResultPage page, int selected)
        {
            results.ItemsSource = page.Rows;
            empty.Text = page.Rows.Count == 0 && page.Notice == null ? page.EmptyText : "";
            location.Text = page.Location ?? "";
            location.Visibility = page.Location == null ? Visibility.Collapsed : Visibility.Visible;
            SetStatus(page.Notice ?? page.Status, page.Notice != null);
            MoveTo(selected);
        }

        void ShowPreview(Row row)
        {
            var content = row == null || row.LoadPreview == null ? null : row.LoadPreview();
            preview.Visibility = content == null ? Visibility.Collapsed : Visibility.Visible;
            previewText.Text = content == null ? "" : content.Text;
            previewInfo.Text = content == null ? "" : content.Info;
            previewPicture.DataContext = null;
            pictureTimer.Stop();
            if (content != null && row.LoadLargePicture != null) pictureTimer.Start();
            // 크게 보는 중에 다른 이미지로 옮기면 그 이미지를 이어서 보여준다.
            if (!viewer.IsOpen) return;
            if (row != null && row.LoadFullPicture != null) viewer.Show(row);
            else viewer.Hide();
        }

        /// <summary>고른 이미지를 크게 띄우거나 되돌린다. 키는 검색창이 계속 받는다.</summary>
        void ToggleViewer()
        {
            if (viewer.IsOpen) viewer.Hide();
            else if (SelectedRow == null) return;
            else if (SelectedRow.LoadFullPicture != null) viewer.Show(SelectedRow);
            else SetStatus("미리 볼 이미지가 아닙니다.", true);
        }

        void SetStatus(string text, bool warning)
        {
            status.Text = text;
            status.SetResourceReference(TextBlock.ForegroundProperty, warning ? "Warning" : "Muted");
        }

        /// <summary>
        /// WPF의 잘라내기는 Ditto 같은 다른 프로그램이 클립보드를 잠깐 열어 두면 글을 지우지 않고 조용히 그만둔다.
        /// 재시도하는 우리 경로로 대신한다.
        /// </summary>
        async void OnQueryCommand(object sender, ExecutedRoutedEventArgs e)
        {
            bool cut = e.Command == ApplicationCommands.Cut;
            if ((!cut && e.Command != ApplicationCommands.Copy) || query.SelectionLength == 0) return;
            e.Handled = true;
            string text = query.SelectedText;
            int startedIn = session;
            try
            {
                bool copied = await copy(text);
                if (startedIn != session) return;
                if (!copied) SetStatus("다른 프로그램이 클립보드를 쓰고 있어 복사하지 못했습니다.", true);
                else if (cut && query.SelectedText == text) query.SelectedText = "";
            }
            catch (Exception error)
            {
                failed(error);
            }
        }

        // TextBox는 글자 영역 안에서 누른 경우만 선택을 시작한다. 돋보기나 가장자리에서 끌기 시작해도 고를 수 있게 한다.
        void OnFieldPressed(object sender, MouseButtonEventArgs e)
        {
            if (commanding) SetCommanding(false);
            const double Edge = 3;
            double x = e.GetPosition(query).X;
            if (x >= Edge && x <= query.ActualWidth - Edge) return;
            e.Handled = true;
            query.Focus();
            dragAnchor = CaretAt(x);
            query.Select(dragAnchor, 0);
            ((UIElement)sender).CaptureMouse();
        }

        void OnFieldDragged(object sender, MouseEventArgs e)
        {
            if (!((UIElement)sender).IsMouseCaptured) return;
            int caret = CaretAt(e.GetPosition(query).X);
            query.Select(Math.Min(dragAnchor, caret), Math.Abs(caret - dragAnchor));
        }

        int CaretAt(double x)
        {
            int index = query.GetCharacterIndexFromPoint(new Point(x, query.ActualHeight / 2), true);
            if (index < 0) return 0;
            double left = query.GetRectFromCharacterIndex(index).X, right = query.GetRectFromCharacterIndex(index, true).X;
            return x > (left + right) / 2 ? Math.Min(index + 1, query.Text.Length) : index;
        }

        void MoveTo(int index)
        {
            if (results.Items.Count == 0) return;
            results.SelectedIndex = Math.Max(0, Math.Min(index, results.Items.Count - 1));
            results.ScrollIntoView(results.SelectedItem);
        }

        void MovePage(int direction)
        {
            MoveTo(results.SelectedIndex + direction * Math.Max(1, VisibleRows - 1));
        }

        // 항목 단위 스크롤이라 높이와 위치가 행 수다.
        ScrollViewer Scroll { get { return (ScrollViewer)results.Template.FindName("Scroll", results); } }
        int VisibleRows { get { return (int)Scroll.ViewportHeight; } }
        int FirstVisibleRow { get { return (int)Math.Ceiling(Scroll.VerticalOffset); } }

        /// <summary>명령은 누른 순서대로, 앞선 입력의 검색 결과가 나온 뒤에 돈다. 빨리 치고 Enter를 눌러도 옛 결과를 열지 않는다.</summary>
        void Enqueue(Func<Task> command)
        {
            lastCommand = RunAfter(lastCommand, command, session);
        }

        async Task RunAfter(Task previous, Func<Task> command, int startedIn)
        {
            await previous;
            try
            {
                while (!searching.IsCompleted) await searching;
                if (startedIn == session) await command();
            }
            catch (Exception e)
            {
                failed(e);
                if (startedIn == session) SetStatus(e.Message, true);
            }
        }

        void Enqueue(Action command)
        {
            Enqueue(() => { command(); return Task.FromResult(0); });
        }

        Row SelectedRow { get { return (Row)results.SelectedItem; } }

        Task Activate(bool alternate)
        {
            return RunOnRow(row => current.Mode.Activate(row, alternate));
        }

        async Task RunOnRow(Func<Row, Task<Outcome>> action)
        {
            if (SelectedRow == null) return;
            int startedIn = session;
            var outcome = await action(SelectedRow);
            if (startedIn == session) await Interpret(outcome);
        }

        async Task Interpret(Outcome outcome)
        {
            switch (outcome.Kind)
            {
                case OutcomeKind.Refresh:
                    searching = Refresh(results.SelectedIndex);
                    break;
                case OutcomeKind.ClearQuery:
                    SetQuery("");
                    searching = Refresh(null);
                    break;
                case OutcomeKind.Page:
                    MovePage(outcome.Direction);
                    break;
                case OutcomeKind.SwitchMode:
                    leftTab = current;
                    leftQuery = query.Text;
                    SetQuery("");
                    tabs[(int)outcome.Mode].IsSelected = true;
                    break;
                case OutcomeKind.Close:
                    Close(true);
                    break;
                case OutcomeKind.CloseAndPaste:
                    Close(true);
                    if (!await Foreground.PasteInto(previousForeground) && PasteFailed != null) PasteFailed();
                    break;
                case OutcomeKind.Error:
                    SetStatus(outcome.Message, true);
                    break;
            }
        }

        void OnKeyDown(object sender, KeyEventArgs e)
        {
            var modifiers = Keyboard.Modifiers;
            if (e.Key == Key.ImeProcessed)
            {
                // 한글 조합 중의 Enter 등은 IME가 조합을 끝낸 뒤 같은 키를 다시 보내기도 하고 안 보내기도 한다.
                // 잠시 미뤄 두고, 다시 오면 그쪽만 처리한다.
                var key = e.ImeProcessedKey;
                var deferred = key == Key.Back ? null : CommandFor(key, modifiers);
                if (deferred == null) return;
                imePending = key;
                window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
                {
                    if (imePending != key) return;
                    imePending = Key.None;
                    Perform(deferred.Value, key == Key.Return);
                    enterHeld = Keyboard.IsKeyDown(Key.Return);
                }));
                return;
            }
            var real = e.Key == Key.System ? e.SystemKey : e.Key;
            if (real == imePending) imePending = Key.None;
            var command = CommandFor(real, modifiers);
            if (command == null) return;
            e.Handled = true;
            if (!e.IsRepeat || KeyMap.Repeats(command.Value)) Perform(command.Value, real == Key.Return);
        }

        void Perform(Command command, bool byEnter)
        {
            if (KeyMap.IsOnList(command)) onList = true;
            else if (command == Command.StartSearch) onList = false;
            Execute(command, byEnter);
        }

        KeyMode KeysNow { get { return viewer.IsOpen ? KeyMode.Viewer : commanding ? KeyMode.Command : KeyMode.Search; } }

        Command? CommandFor(Key key, ModifierKeys modifiers)
        {
            var held = Modifiers.None;
            if ((modifiers & ModifierKeys.Control) != 0) held |= Modifiers.Ctrl;
            if ((modifiers & ModifierKeys.Shift) != 0) held |= Modifiers.Shift;
            if ((modifiers & ModifierKeys.Alt) != 0) held |= Modifiers.Alt;
            if ((modifiers & ModifierKeys.Windows) != 0) held |= Modifiers.Win;
            return keyMap.Resolve(KeysNow, query.Text.Length == 0, onList, KeyInterop.VirtualKeyFromKey(key), held);
        }

        void Execute(Command command, bool byEnter)
        {
            switch (command)
            {
                case Command.Dismiss:
                    if (viewer.IsOpen) viewer.Hide();
                    else Close(true);
                    break;
                case Command.Quit: Close(true); break;
                case Command.NextMode: CycleMode(1); break;
                case Command.PreviousMode: CycleMode(-1); break;
                case Command.Activate:
                case Command.ActivateAlternate:
                    // 누르고 있는 동안의 반복 입력이 방금 들어간 폴더의 첫 항목까지 열지 않게 한다.
                    if (byEnter && enterHeld) return;
                    enterHeld |= byEnter;
                    Enqueue(() => Activate(command == Command.ActivateAlternate));
                    break;
                case Command.Copy: Enqueue(() => RunOnRow(row => current.Mode.Copy(row))); break;
                case Command.Remove: Enqueue(() => SelectedRow == null ? Task.FromResult(0) : Interpret(current.Mode.Remove(SelectedRow))); break;
                case Command.Look: Enqueue(() => ToggleViewer()); break;
                case Command.Up: MoveBy(-1); break;
                case Command.Down: MoveBy(1); break;
                case Command.PageUp: Enqueue(() => MovePage(-1)); break;
                case Command.PageDown: Enqueue(() => MovePage(1)); break;
                case Command.HalfUp: Enqueue(() => MoveTo(results.SelectedIndex - Math.Max(1, VisibleRows / 2))); break;
                case Command.HalfDown: Enqueue(() => MoveTo(results.SelectedIndex + Math.Max(1, VisibleRows / 2))); break;
                case Command.First: Enqueue(() => MoveTo(0)); break;
                case Command.Last: Enqueue(() => MoveTo(results.Items.Count - 1)); break;
                case Command.ScreenTop: Enqueue(() => MoveTo(FirstVisibleRow)); break;
                case Command.ScreenMiddle: Enqueue(() => MoveTo(FirstVisibleRow + (Math.Min(VisibleRows, results.Items.Count) - 1) / 2)); break;
                case Command.ScreenBottom: Enqueue(() => MoveTo(FirstVisibleRow + VisibleRows - 1)); break;
                case Command.StepBack: Enqueue(() => Interpret(current.Mode.Step(SelectedRow, -1))); break;
                case Command.StepForward: Enqueue(() => Interpret(current.Mode.Step(SelectedRow, 1))); break;
                case Command.Back: Enqueue(() => Interpret(current.Mode.Back())); break;
                case Command.DeleteWord: EditingCommands.DeletePreviousWord.Execute(null, query); break;
                case Command.StartCommands: SetCommanding(true); break;
                case Command.StartSearch:
                    viewer.Hide();
                    SetCommanding(false);
                    break;
                case Command.ZoomIn: viewer.Zoom(1); break;
                case Command.ZoomOut: viewer.Zoom(-1); break;
                case Command.ZoomFit: viewer.ResetZoom(); break;
            }
        }

        void MoveBy(int by)
        {
            Enqueue(() =>
            {
                if (viewer.IsOpen) MoveToPicture(by);
                else MoveTo(results.SelectedIndex + by);
            });
        }

        /// <summary>크게 보는 중에는 이미지가 아닌 행을 건너뛴다. 더 없으면 그대로 있는다.</summary>
        void MoveToPicture(int by)
        {
            for (int i = results.SelectedIndex + by; i >= 0 && i < results.Items.Count; i += by)
            {
                if (((Row)results.Items[i]).LoadFullPicture == null) continue;
                MoveTo(i);
                return;
            }
        }

        void SetCommanding(bool value)
        {
            commanding = value;
            keyMap.Reset();
            badge.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            TextRuns.SetKeyHints(hints, value ? CommandHint : current.Mode.Hint);
            UpdateTyping();
        }

        /// <summary>글자 키가 명령일 때는 검색창과 한글 입력기가 받지 않게 한다. 포커스는 그대로 둔다.</summary>
        void UpdateTyping()
        {
            bool typing = KeysNow == KeyMode.Search;
            query.IsReadOnly = !typing;
            InputMethod.SetIsInputMethodEnabled(query, typing);
        }

        void CycleMode(int by)
        {
            int index = (Array.IndexOf(tabs, current) + by + tabs.Length) % tabs.Length;
            tabs[index].IsSelected = true;
        }

        /// <summary>휠 한 칸에 선택을 한 줄 옮긴다. 목록은 선택을 따라 스크롤된다.</summary>
        void OnWheel(object sender, MouseWheelEventArgs e)
        {
            e.Handled = true;
            // "비활성 창 스크롤"을 끈 Windows는 커서가 뷰어 위에 있어도 휠을 이 창에 보낸다.
            if (viewer.IsOpen)
            {
                viewer.Zoom(e);
                return;
            }
            // 터치패드와 정밀 휠은 한 칸보다 잘게 보내므로 한 칸이 될 때까지 모은다.
            if (Math.Sign(e.Delta) != Math.Sign(wheelRemainder)) wheelRemainder = 0;
            wheelRemainder += e.Delta;
            int rows = wheelRemainder / Mouse.MouseWheelDeltaForOneLine;
            if (rows == 0) return;
            wheelRemainder -= rows * Mouse.MouseWheelDeltaForOneLine;
            MoveBy(-rows);
        }

        /// <summary>마우스를 움직이면 그 행을 고른다. 하이라이트가 둘로 갈리지 않는다.</summary>
        void OnRowMouseMove(object sender, MouseEventArgs e)
        {
            // 창이 커서 아래에 뜨거나 목록이 스크롤될 때도 WPF가 이 이벤트를 만든다. 실제로 움직였을 때만 따른다.
            var at = e.GetPosition(window);
            bool moved = mouseAt.HasValue && mouseAt.Value != at;
            mouseAt = at;
            if (moved) results.SelectedItem = ((ListBoxItem)sender).DataContext;
        }

        void OnRowPressed(object sender, MouseButtonEventArgs e)
        {
            results.SelectedItem = ((ListBoxItem)sender).DataContext;
            e.Handled = true;
        }

        void OnRowReleased(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            bool alternate = Keyboard.Modifiers == ModifierKeys.Control;
            if (((ListBoxItem)sender).DataContext == results.SelectedItem) Enqueue(() => Activate(alternate));
        }
    }
}
