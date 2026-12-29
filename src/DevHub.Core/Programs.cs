using System.Diagnostics;
using System.Text;

namespace DevHub.Core;

internal static class Programs
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// Runs a program without a window and returns what it wrote. Stops it, and everything it started,
    /// on a time limit (<see cref="TimeoutException"/>) or when the owner presses Stop.
    /// </summary>
    /// <param name="environment">Settings to add, or to remove when the value is null.</param>
    /// <param name="input">Text to send to the program.</param>
    /// <param name="keepChildren">True when it may open the owner's browser, which must stay open afterwards.</param>
    public static async Task<(int Exit, string Output)> RunAsync(
        string program, IEnumerable<string> arguments, string folder, TimeSpan limit,
        IReadOnlyDictionary<string, string?>? environment, CancellationToken cancel, string? input = null, bool keepChildren = false)
    {
        var start = new ProcessStartInfo(program)
        {
            WorkingDirectory = folder,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = input is not null,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Utf8,
            StandardErrorEncoding = Utf8,
        };
        if (input is not null) start.StandardInputEncoding = Utf8;
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        foreach (var (key, value) in environment ?? new Dictionary<string, string?>())
        {
            if (value is null) start.Environment.Remove(key);
            else start.Environment[key] = value;
        }

        using var process = Process.Start(start)!;
        using var group = keepChildren ? null : new ProcessGroup(process);
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timer.CancelAfter(limit);
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timer.Token);
            var errors = process.StandardError.ReadToEndAsync(timer.Token);
            if (input is not null)
            {
                try
                {
                    await process.StandardInput.WriteAsync(input.AsMemory(), timer.Token);
                    process.StandardInput.Close();
                }
                catch (IOException)
                {
                    // It ended without reading everything. Its exit code and output say why.
                }
            }
            await process.WaitForExitAsync(timer.Token);
            return (process.ExitCode, await output + await errors);
        }
        catch (OperationCanceledException)
        {
            if (group is not null) group.End();
            else if (!process.HasExited) process.Kill();
            process.WaitForExit(2000);
            cancel.ThrowIfCancellationRequested();
            throw new TimeoutException();
        }
    }
}
