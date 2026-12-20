using System;
using System.IO;
using System.Text;

namespace DeskDrawer.Services;

/// Simple file log located at log.txt under the data directory.
public static class Log
{
    private const long MaxBytes = 1024 * 1024;
    private static readonly object Gate = new();
    private static string? _path;

    public static void Init(string dataDir)
    {
        try
        {
            Directory.CreateDirectory(dataDir);
            _path = Path.Combine(dataDir, "log.txt");
            if (File.Exists(_path) && new FileInfo(_path).Length > MaxBytes)
            {
                File.Delete(_path);
            }
            File.AppendAllText(_path, $"==== {DateTime.Now:yyyy-MM-dd HH:mm:ss} 启动（pid {Environment.ProcessId}） ===={Environment.NewLine}", Encoding.UTF8);
        }
        catch
        {
            _path = null;
        }
    }

    public static void Info(string message) => Write("INFO", message, null);

    public static void Error(string message, Exception? ex = null) => Write("ERROR", message, ex);

    private static void Write(string level, string message, Exception? ex)
    {
        if (_path == null)
        {
            return;
        }
        lock (Gate)
        {
            try
            {
                var text = $"{DateTime.Now:HH:mm:ss.fff} [{level}] {message}";
                if (ex != null)
                {
                    text += Environment.NewLine + ex;
                }
                File.AppendAllText(_path, text + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {
                // 日志写失败不应影响主流程
            }
        }
    }
}
