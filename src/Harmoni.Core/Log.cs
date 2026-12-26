using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Harmoni.Core;

/// <summary>Small rolling file logger (7 days) plus an in-memory tail for the Diagnostics page.</summary>
public static class Log
{
    private static readonly object Gate = new();
    private static readonly LinkedList<string> Tail = new();
    private static string? _dir;
    public static string Directory => _dir ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Harmoni", "logs");

    public static void Init(string? dir = null)
    {
        lock (Gate)
        {
            _dir = dir ?? Directory;
            try
            {
                System.IO.Directory.CreateDirectory(_dir);
                foreach (var f in new DirectoryInfo(_dir).GetFiles("harmoni-*.log").Where(f => f.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-7))) f.Delete();
            }
            catch { /* logging must never break the app */ }
        }
    }
    public static void Info(string m) => Write("INFO ", m);
    public static void Warn(string m) => Write("WARN ", m);
    public static void Error(string m, Exception? e = null) => Write("ERROR", e == null ? m : $"{m}: {e}");

    private static void Write(string level, string msg)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} {msg}";
        lock (Gate)
        {
            Tail.AddLast(line); while (Tail.Count > 400) Tail.RemoveFirst();
            try
            {
                System.IO.Directory.CreateDirectory(Directory);
                File.AppendAllText(Path.Combine(Directory, $"harmoni-{DateTime.Now:yyyyMMdd}.log"), line + Environment.NewLine);
            }
            catch { }
        }
    }
    public static string[] Recent(int n = 200) { lock (Gate) return Tail.TakeLast(n).ToArray(); }
}
