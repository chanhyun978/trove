using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Trove
{
    /// <summary>자기 메시지 루프와 보이지 않는 창을 가진 STA 스레드.</summary>
    public sealed class MessageThread : IDisposable
    {
        static readonly IntPtr MessageOnlyParent = new IntPtr(-3);
        static readonly TimeSpan ExitWait = TimeSpan.FromSeconds(2);
        readonly Thread thread;
        Dispatcher dispatcher;
        HwndSource source;

        public IntPtr Handle { get; private set; }

        public MessageThread(string name, HwndSourceHook hook)
        {
            var ready = new ManualResetEventSlim();
            thread = new Thread(() =>
            {
                dispatcher = Dispatcher.CurrentDispatcher;
                source = new HwndSource(new HwndSourceParameters(name) { ParentWindow = MessageOnlyParent, WindowStyle = 0 });
                source.AddHook(hook);
                Handle = source.Handle;
                ready.Set();
                Dispatcher.Run();
            });
            thread.Name = name;
            thread.IsBackground = true;
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.Wait();
        }

        public Task Run(Action action)
        {
            return dispatcher.InvokeAsync(action).Task;
        }

        public Task<T> Run<T>(Func<Task<T>> action)
        {
            return dispatcher.InvokeAsync(action).Task.Unwrap();
        }

        public T Invoke<T>(Func<T> action)
        {
            return dispatcher.Invoke(action);
        }

        public void Dispose()
        {
            dispatcher.Invoke(() => source.Dispose());
            dispatcher.InvokeShutdown();
            // WPF는 프로세스가 끝날 때 남은 창을 훑는다. 그사이 이 스레드가 창을 없애면 예외가 난다.
            thread.Join(ExitWait);
        }
    }

    /// <summary>
    /// WPF 이미지 객체를 만드는 스레드. 스레드 풀에서 만들면 풀 스레드마다 Dispatcher와 숨은 창이 생겨 사라지지 않는다.
    /// </summary>
    public static class ImageThread
    {
        static readonly Lazy<MessageThread> thread = new Lazy<MessageThread>(() => new MessageThread("Trove.Images", Ignore));

        static IntPtr Ignore(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled) { return IntPtr.Zero; }

        /// <summary>끝날 때까지 부른 스레드를 막는다. UI 스레드에서 부르지 않는다.</summary>
        public static T Run<T>(Func<T> work) { return thread.Value.Invoke(work); }

        public static void Stop()
        {
            if (thread.IsValueCreated) thread.Value.Dispose();
        }
    }

    public static class StaThread
    {
        /// <summary>셸 COM처럼 STA가 필요하고 오래 막힐 수 있는 일을 전용 스레드에서 한 번 돌린다.</summary>
        public static Task<T> Run<T>(Func<T> work)
        {
            var done = new TaskCompletionSource<T>();
            var thread = new Thread(() =>
            {
                try { done.SetResult(work()); }
                catch (Exception e) { done.SetException(e); }
            });
            thread.IsBackground = true;
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return done.Task;
        }
    }
}
