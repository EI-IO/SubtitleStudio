namespace SubtitleStudio.Tests;

internal static class Assert
{
    public static void True(bool condition, string? message = null)
    {
        if (!condition)
            throw new AssertionException(message ?? "Expected condition to be true.");
    }

    public static void False(bool condition, string? message = null)
    {
        if (condition)
            throw new AssertionException(message ?? "Expected condition to be false.");
    }

    public static void Equal<T>(T expected, T actual, string? message = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new AssertionException(message ?? $"Expected <{expected}>, got <{actual}>.");
    }

    public static void Close(double expected, double actual, double tolerance = 1e-4, string? message = null)
    {
        if (Math.Abs(expected - actual) > tolerance)
            throw new AssertionException(message ?? $"Expected {expected} ± {tolerance}, got {actual}.");
    }

    public static void NotNull(object? value, string? message = null)
    {
        if (value is null)
            throw new AssertionException(message ?? "Expected non-null value.");
    }

    public static void Null(object? value, string? message = null)
    {
        if (value is not null)
            throw new AssertionException(message ?? $"Expected null, got <{value}>.");
    }

    public static void Contains(string substring, string actual, string? message = null)
    {
        if (!actual.Contains(substring, StringComparison.Ordinal))
            throw new AssertionException(message ?? $"Expected string to contain '{substring}', actual: '{actual}'.");
    }

    public static void DoesNotContain(string substring, string actual, string? message = null)
    {
        if (actual.Contains(substring, StringComparison.Ordinal))
            throw new AssertionException(message ?? $"Expected string not to contain '{substring}', actual: '{actual}'.");
    }

    public static TException Throws<TException>(Action action, string? message = null) where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException ex)
        {
            return ex;
        }
        catch (Exception ex)
        {
            throw new AssertionException(message ?? $"Expected {typeof(TException).Name}, got {ex.GetType().Name}: {ex.Message}");
        }

        throw new AssertionException(message ?? $"Expected {typeof(TException).Name}, but no exception was thrown.");
    }
}

internal sealed class AssertionException(string message) : Exception(message);

internal sealed class TestRunner
{
    private readonly List<(string Name, Func<Task> Run)> _tests = new();

    public void Add(string name, Action test) =>
        _tests.Add((name, () => { test(); return Task.CompletedTask; }));

    public void AddAsync(string name, Func<Task> test) =>
        _tests.Add((name, test));

    public async Task<int> RunAllAsync()
    {
        var passed = 0;
        var failed = 0;

        foreach (var (name, run) in _tests)
        {
            try
            {
                await run();
                passed++;
                Console.WriteLine($"[PASS] {name}");
            }
            catch (Exception ex)
            {
                failed++;
                Console.Error.WriteLine($"[FAIL] {name}: {ex.Message}");
                if (ex is not AssertionException)
                    Console.Error.WriteLine(ex.ToString());
            }
        }

        Console.WriteLine($"\nSummary: {passed} passed, {failed} failed (total {_tests.Count}).");
        return failed == 0 ? 0 : 1;
    }
}
