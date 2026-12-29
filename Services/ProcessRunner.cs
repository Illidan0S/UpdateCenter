using System.Diagnostics;
using System.Text;

namespace UpdateCenter.Services;

public sealed record ProcessResult(
    int ExitCode,
    string StandardOutput,
    string StandardError,
    string CommandLine = "",
    int? ProcessId = null,
    TimeSpan? Duration = null)
{
    public bool Success => ExitCode == 0;
    public bool PreflightRejected { get; init; }
}

public static class ProcessRunner
{
    public static Task<ProcessResult> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        CancellationToken cancellationToken = default,
        TimeSpan? timeout = null,
        bool createWindow = false) =>
        RunCoreAsync(fileName, arguments, cancellationToken, timeout, createWindow, null);

    internal static async Task<ProcessResult> RunCoreAsync(string fileName, IEnumerable<string> arguments,
        CancellationToken cancellationToken, TimeSpan? timeout, bool createWindow, string? privateTemp)
    {
        var stopwatch = Stopwatch.StartNew();
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = !createWindow,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            },
            EnableRaisingEvents = true
        };

        if (privateTemp is not null)
            process.StartInfo.Environment["TMP"] = process.StartInfo.Environment["TEMP"] = privateTemp;
        foreach (var argument in arguments)
            process.StartInfo.ArgumentList.Add(argument);

        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) stdout.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) stderr.AppendLine(e.Data); };

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var timeoutCts = timeout.HasValue ? new CancellationTokenSource(timeout.Value) : null;
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken, timeoutCts?.Token ?? CancellationToken.None);
            linkedCts.Token.ThrowIfCancellationRequested();
            if (!process.Start())
                throw new InvalidOperationException($"Impossibile avviare {fileName}.");

            var processId = process.Id;

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            try
            {
                await process.WaitForExitAsync(linkedCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(true); } catch { }
                if (timeoutCts?.IsCancellationRequested == true && !cancellationToken.IsCancellationRequested)
                    throw new TimeoutException(
                        $"{fileName} (PID {processId}) non ha risposto entro {timeout}; durata {stopwatch.Elapsed}.");
                throw;
            }

            stopwatch.Stop();
            return new ProcessResult(
                process.ExitCode,
                stdout.ToString(),
                stderr.ToString(),
                BuildDisplayCommand(fileName, arguments),
                processId,
                stopwatch.Elapsed);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new InvalidOperationException($"{fileName} non è disponibile sul computer.", ex);
        }
    }

    private static string BuildDisplayCommand(string fileName, IEnumerable<string> arguments) =>
        string.Join(" ", new[] { fileName }.Concat(arguments.Select(QuoteForDisplay)));

    private static string QuoteForDisplay(string value) =>
        value.Any(char.IsWhiteSpace) || value.Contains('"', StringComparison.Ordinal)
            ? $"\"{value.Replace("\"", "\\\"", StringComparison.Ordinal)}\""
            : value;
}
