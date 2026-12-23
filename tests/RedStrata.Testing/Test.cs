using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

namespace RedStrata.Testing;

/// <summary>Marks a public method (void or Task, no parameters) as a test.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class TestAttribute : Attribute
{
    /// <summary>Tests with a category are skipped unless requested with <c>--category</c> (e.g. "slow", "soak").</summary>
    public string? Category { get; init; }
}

public sealed class AssertionException(string message) : Exception(message);

public static class Assert
{
    public static void True(bool condition, string? message = null)
    {
        if (!condition) throw new AssertionException(message ?? "Expected true.");
    }

    public static void False(bool condition, string? message = null)
    {
        if (condition) throw new AssertionException(message ?? "Expected false.");
    }

    public static void Equal<T>(T expected, T actual, string? message = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new AssertionException($"{message}{(message is null ? "" : ": ")}expected <{expected}> but was <{actual}>.");
    }

    public static void NotEqual<T>(T notExpected, T actual, string? message = null)
    {
        if (EqualityComparer<T>.Default.Equals(notExpected, actual))
            throw new AssertionException($"{message}{(message is null ? "" : ": ")}did not expect <{actual}>.");
    }

    public static void Near(double expected, double actual, double tolerance, string? message = null)
    {
        if (!(Math.Abs(expected - actual) <= tolerance))
            throw new AssertionException($"{message}{(message is null ? "" : ": ")}expected {expected:R} ± {tolerance} but was {actual:R}.");
    }

    public static T NotNull<T>(T? value, string? message = null) where T : class =>
        value ?? throw new AssertionException(message ?? "Expected non-null.");

    public static void Null(object? value, string? message = null)
    {
        if (value is not null) throw new AssertionException(message ?? $"Expected null but was <{value}>.");
    }

    public static void SequenceEqual<T>(IEnumerable<T> expected, IEnumerable<T> actual, string? message = null)
    {
        T[] e = expected.ToArray(), a = actual.ToArray();
        if (e.Length != a.Length) throw new AssertionException($"{message}{(message is null ? "" : ": ")}length {a.Length}, expected {e.Length}.");
        for (int i = 0; i < e.Length; i++)
        {
            if (!EqualityComparer<T>.Default.Equals(e[i], a[i]))
                throw new AssertionException($"{message}{(message is null ? "" : ": ")}differs at {i}: expected <{e[i]}> but was <{a[i]}>.");
        }
    }

    public static TException Throws<TException>(Action action, string? message = null) where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException e)
        {
            return e;
        }
        catch (Exception e)
        {
            throw new AssertionException($"{message}{(message is null ? "" : ": ")}expected {typeof(TException).Name} but got {e.GetType().Name}: {e.Message}");
        }
        throw new AssertionException($"{message}{(message is null ? "" : ": ")}expected {typeof(TException).Name} but nothing was thrown.");
    }

    public static void InRange(double value, double min, double max, string? message = null)
    {
        if (!(value >= min && value <= max))
            throw new AssertionException($"{message}{(message is null ? "" : ": ")}{value} not in [{min}, {max}].");
    }

    public static void Fail(string message) => throw new AssertionException(message);
}

/// <summary>Discovers and runs tests. Arguments: <c>--filter text</c>, <c>--category name</c>, <c>--list</c>.</summary>
public static class TestRunner
{
    public static int Run(Assembly assembly, string[] args)
    {
        string? filter = Arg(args, "--filter");
        string? category = Arg(args, "--category");
        bool list = args.Contains("--list");

        var tests = assembly.GetTypes()
            .Where(t => t.IsClass && t.IsPublic)
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
                .Select(m => (Type: t, Method: m, Attr: m.GetCustomAttribute<TestAttribute>())))
            .Where(x => x.Attr is not null)
            .Where(x => filter is null || $"{x.Type.FullName}.{x.Method.Name}".Contains(filter, StringComparison.OrdinalIgnoreCase))
            .Where(x => category is null ? x.Attr!.Category is null : string.Equals(x.Attr!.Category, category, StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => x.Type.FullName, StringComparer.Ordinal).ThenBy(x => x.Method.Name, StringComparer.Ordinal)
            .ToList();

        if (list)
        {
            foreach (var t in tests) Console.WriteLine($"{t.Type.FullName}.{t.Method.Name}");
            return 0;
        }

        int passed = 0, failed = 0;
        var total = Stopwatch.StartNew();
        var failures = new List<string>();
        foreach (var (type, method, _) in tests)
        {
            string name = $"{type.Name}.{method.Name}";
            var sw = Stopwatch.StartNew();
            try
            {
                object? instance = method.IsStatic ? null : Activator.CreateInstance(type);
                try
                {
                    object? result = method.Invoke(instance, null);
                    if (result is Task task) task.GetAwaiter().GetResult();
                }
                finally
                {
                    (instance as IDisposable)?.Dispose();
                }
                passed++;
                Console.WriteLine($"  PASS {name} ({sw.ElapsedMilliseconds} ms)");
            }
            catch (Exception e)
            {
                Exception inner = e is TargetInvocationException { InnerException: { } ie } ? ie : e;
                failed++;
                string line = $"  FAIL {name} ({sw.ElapsedMilliseconds} ms): {inner.GetType().Name}: {inner.Message}";
                Console.WriteLine(line);
                if (inner is not AssertionException) Console.WriteLine(inner.StackTrace);
                failures.Add(line);
            }
        }

        Console.WriteLine();
        foreach (string f in failures) Console.WriteLine(f);
        Console.WriteLine($"{passed} passed, {failed} failed, {tests.Count} total in {total.Elapsed.TotalSeconds:0.00} s");
        return failed == 0 ? 0 : 1;
    }

    private static string? Arg(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
