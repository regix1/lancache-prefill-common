#nullable enable

namespace LancachePrefill.Common
{
    /// <summary>
    /// A simple file logger, written with the intention of avoiding the complexity of adding Microsoft.Logging to this project,
    /// as well as avoiding the complexity of setting up Dependency Injection when it isn't needed in this project.
    /// </summary>
    public static class FileLogger
    {
        /// <summary>
        /// Full path of the log file, set once at startup. While it is null, lines are not written to a file,
        /// so code run outside the daemon's startup (tests) leaves no stray log behind.
        /// </summary>
        public static string? LogFilePath { get; set; }

        private static readonly object LockObject = new object();

        internal static void Log(string message)
        {
            string messageNoAnsi = message.RemoveMarkup();
            Append($"[{DateTime.Now.ToString("h:mm:ss tt", CultureInfo.CurrentCulture)}] {messageNoAnsi}\n");
        }

        internal static void Log(string message, Stopwatch stopwatch)
        {
            string messageWithTimestamp = $"[{DateTime.Now.ToString("h:mm:ss tt", CultureInfo.CurrentCulture)}] {message.RemoveMarkup()}";
            Append($"{messageWithTimestamp.PadRight(70) + stopwatch.FormatElapsedString()}\n");
        }

        private static void Append(string line)
        {
            // Avoids writing to the same file concurrently.
            lock (LockObject)
            {
                string? path = LogFilePath;
                if (path == null)
                {
                    return;
                }

                try
                {
                    // Clearing the cache deletes the log's folder while the daemon keeps running.
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.AppendAllText(path, line);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // On a full or read-only disk the line is lost, and the work that logged it goes on.
                }
            }
        }

        public static void LogException(Exception e)
        {
            ArgumentNullException.ThrowIfNull(e);
            Log(e.ToString().EscapeMarkup());
        }

        public static void LogException(string message, Exception e)
        {
            ArgumentNullException.ThrowIfNull(e);
            Log(message);
            Log(e.ToString().EscapeMarkup());
        }

        public static void LogExceptionNoStackTrace(string message, Exception e)
        {
            ArgumentNullException.ThrowIfNull(e);
            Log($"{message} : {e.GetType()} - {e.Message.EscapeMarkup()}");
        }
    }
}
