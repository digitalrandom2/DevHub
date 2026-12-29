using System.Reflection;

namespace MyApp.Checks;

/// <summary>Marks a check with the number of the promise it proves.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class PromiseAttribute(int number) : Attribute
{
    public int Number { get; } = number;
}

public static class Expect
{
    public static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"expected {expected} but got {actual}");
    }

    public static void True(bool condition, string because)
    {
        if (!condition) throw new Exception(because);
    }

    public static void Throws(Action action)
    {
        try { action(); }
        catch (NotImplementedException) { throw; }
        catch (Exception) { return; }
        throw new Exception("expected an error, but there was none");
    }
}

public static class Program
{
    public static int Main()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var failed = false;
        var checks =
            from type in Assembly.GetExecutingAssembly().GetTypes()
            from method in type.GetMethods(BindingFlags.Public | BindingFlags.Static)
            let promise = method.GetCustomAttribute<PromiseAttribute>()
            where promise is not null
            orderby promise.Number, method.Name
            select (promise.Number, method);

        foreach (var (number, method) in checks)
        {
            // Every check starts with no saved data.
            Storage.Folder = System.IO.Directory.CreateTempSubdirectory("devhub-check-").FullName;
            try
            {
                method.Invoke(null, null);
                Console.WriteLine($"PASS|{number}|{method.Name}|");
            }
            catch (Exception e)
            {
                failed = true;
                var problem = e is TargetInvocationException { InnerException: { } inner } ? inner : e;
                var message = $"{problem.GetType().Name}: {problem.Message}".ReplaceLineEndings(" ");
                Console.WriteLine($"FAIL|{number}|{method.Name}|{message}");
            }
            finally
            {
                System.IO.Directory.Delete(Storage.Folder, recursive: true);
            }
        }
        return failed ? 1 : 0;
    }
}
