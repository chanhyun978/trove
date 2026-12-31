using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace Trove.Tests
{
    [AttributeUsage(AttributeTargets.Method)]
    sealed class TestAttribute : Attribute { }

    sealed class AssertionException : Exception
    {
        public AssertionException(string message) : base(message) { }
    }

    static class Check
    {
        public static void Equal<T>(T expected, T actual)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
                throw new AssertionException("기대 <" + expected + ">, 실제 <" + actual + ">");
        }

        public static void Sequence<T>(IEnumerable<T> expected, IEnumerable<T> actual)
        {
            if (!expected.SequenceEqual(actual))
                throw new AssertionException("기대 [" + string.Join(" | ", expected) + "], 실제 [" + string.Join(" | ", actual) + "]");
        }

        public static void Near(double expected, double actual)
        {
            if (Math.Abs(expected - actual) > 1e-6) throw new AssertionException("기대 " + expected + ", 실제 " + actual);
        }

        public static void Throws<T>(Action body) where T : Exception
        {
            try { body(); }
            catch (T) { return; }
            throw new AssertionException(typeof(T).Name + "이 발생하지 않음");
        }
    }

    sealed class TempFolder : IDisposable
    {
        public readonly string Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "trove-test-" + Guid.NewGuid().ToString("N"));
        public TempFolder() { Directory.CreateDirectory(Path); }
        public string File(string name) { return System.IO.Path.Combine(Path, name); }
        public void Dispose() { Directory.Delete(Path, true); }
    }

    static class Runner
    {
        static int Main()
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            int passed = 0, failed = 0;
            var tests = Assembly.GetExecutingAssembly().GetTypes()
                .SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.Public))
                .Where(m => m.IsDefined(typeof(TestAttribute), false));
            foreach (var test in tests)
            {
                string name = test.DeclaringType.Name + "." + test.Name;
                try
                {
                    test.Invoke(null, null);
                    passed++;
                }
                catch (TargetInvocationException e)
                {
                    failed++;
                    Console.WriteLine("FAIL " + name + "\n" + e.InnerException);
                }
            }
            Console.WriteLine("passed " + passed + ", failed " + failed);
            return failed == 0 && passed > 0 ? 0 : 1;
        }
    }
}
