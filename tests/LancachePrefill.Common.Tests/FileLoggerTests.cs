using LancachePrefill.Common.Extensions;
using Spectre.Console;

namespace LancachePrefill.Common.Tests;

public sealed class FileLoggerTests
{
    [Fact]
    public void LogMarkupLine_AppendsToSetPathAndCreatesItsFolder()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        string logPath = Path.Combine(root, "cache", "app.log");
        IAnsiConsole console = AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(TextWriter.Null) });
        string? previousPath = FileLogger.LogFilePath;
        try
        {
            FileLogger.LogFilePath = logPath;

            console.LogMarkupLine("first line");
            console.LogMarkupLine("second line");

            string[] lines = File.ReadAllLines(logPath);
            Assert.Equal(2, lines.Length);
            Assert.EndsWith("first line", lines[0]);
            Assert.EndsWith("second line", lines[1]);
        }
        finally
        {
            FileLogger.LogFilePath = previousPath;
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
