using System;
using System.Runtime;
using System.Threading;

namespace Trove
{
    /// <summary>
    /// 창을 닫거나 큰 내용을 복사한 뒤 잠잠해지면 메모리를 돌려준다.
    /// 거의 늘 쉬는 프로그램이라 다음 GC가 언제 돌지 알 수 없다.
    /// </summary>
    public sealed class MemoryTrimmer : IDisposable
    {
        const int QuietMs = 3000;
        readonly Timer timer;

        /// <param name="release">다시 만들 수 있는 캐시를 버린다. 스레드 풀에서 불린다.</param>
        public MemoryTrimmer(Action release)
        {
            timer = new Timer(_ =>
            {
                release();
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect();
            });
        }

        public void Request()
        {
            timer.Change(QuietMs, Timeout.Infinite);
        }

        public void Dispose()
        {
            timer.Dispose();
        }
    }
}
