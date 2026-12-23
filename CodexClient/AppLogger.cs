using System;
using System.IO;

namespace CodexClient;

internal static class AppLogger
{
    private const long MaxLogBytes = 512 * 1024;
    private static readonly object LockObj = new();

    public static string LogFilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "CodexClient",
        "codex.log");

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message, Exception ex = null) =>
        Write("ERROR", ex == null ? message : $"{message} | {ex}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (LockObj)
            {
                string dir = Path.GetDirectoryName(LogFilePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                if (File.Exists(LogFilePath) && new FileInfo(LogFilePath).Length > MaxLogBytes)
                {
                    File.WriteAllText(LogFilePath, $"[{DateTime.UtcNow:O}] [INFO] Log rotated.{Environment.NewLine}");
                }

                File.AppendAllText(LogFilePath, $"[{DateTime.UtcNow:O}] [{level}] {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // Never crash while logging
        }
    }
}
