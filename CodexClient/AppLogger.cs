using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace CodexClient;

internal static class AppLogger
{
    private const int MaxLines = 50;
    private const int MaxCrashLines = 100;
    private static readonly object LockObj = new();
    private static readonly object CrashLockObj = new();
    private static readonly Stopwatch BootTimer = Stopwatch.StartNew();
    private static readonly Queue<string> Lines = new(MaxLines);
    private static readonly Queue<string> CrashLines = new(MaxCrashLines);
    private static volatile string _currentPhase = "Startup";
    private static bool _loaded;
    private static bool _crashLoaded;

    public static string LogFilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "CodexClient",
        "codex.log");

    public static string CrashLogFilePath { get; } = Path.Combine(
        AppContext.BaseDirectory,
        "crash.log");

    public static string CurrentPhase => _currentPhase;

    public static void SetPhase(string phase)
    {
        _currentPhase = phase;
        Write("PHASE", phase);
    }

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message, Exception ex = null) =>
        Write("ERROR", ex == null ? message : $"{message} | {ex}");

    public static void Crash(string message, Exception ex = null)
    {
        try
        {
            string body = ex == null ? message : $"{message} | {ex.GetType().Name}: {ex.Message} | {ex.StackTrace}";
            body = body.Replace("\r", " ").Replace("\n", " | ");
            lock (CrashLockObj)
            {
                string dir = Path.GetDirectoryName(CrashLogFilePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                if (!_crashLoaded)
                {
                    _crashLoaded = true;
                    if (File.Exists(CrashLogFilePath))
                    {
                        var existing = File.ReadAllLines(CrashLogFilePath);
                        int start = Math.Max(0, existing.Length - (MaxCrashLines - 1));
                        for (int i = start; i < existing.Length; i++)
                            CrashLines.Enqueue(existing[i]);
                    }
                }

                string entry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [+{BootTimer.ElapsedMilliseconds}ms] [CRASH] [{_currentPhase}] {body}";
                CrashLines.Enqueue(entry);
                while (CrashLines.Count > MaxCrashLines)
                    CrashLines.Dequeue();

                File.WriteAllLines(CrashLogFilePath, CrashLines);
            }
        }
        catch
        {
            // Never crash while writing crash.log
        }
    }

    private static void Write(string level, string message)
    {
        try
        {
            lock (LockObj)
            {
                string dir = Path.GetDirectoryName(LogFilePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                if (!_loaded)
                {
                    _loaded = true;
                    if (File.Exists(LogFilePath))
                    {
                        var existing = File.ReadAllLines(LogFilePath);
                        int start = Math.Max(0, existing.Length - (MaxLines - 1));
                        for (int i = start; i < existing.Length; i++)
                            Lines.Enqueue(existing[i]);
                    }
                }

                string entry = $"[{DateTime.UtcNow:O}] [+{BootTimer.ElapsedMilliseconds}ms] [{level}] [{_currentPhase}] {message}";
                Lines.Enqueue(entry);
                while (Lines.Count > MaxLines)
                    Lines.Dequeue();

                File.WriteAllLines(LogFilePath, Lines);
            }
        }
        catch
        {
            // Never crash while logging
        }
    }
}
