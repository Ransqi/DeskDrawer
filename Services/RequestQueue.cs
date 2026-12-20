using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace DeskDrawer.Services;

/// One command-line request. A second instance writes the request into the queue; the main instance merges and processes it, then deletes it.
public sealed class AppRequest
{
    public string Type { get; set; } = "";
    public string? FolderId { get; set; }
    public string? Path { get; set; }
    public string[]? Paths { get; set; }
    public string? Value { get; set; }
}

/// Request queue: lives under queue\ in the data directory, one .json file per request (written as .tmp first, then renamed, to avoid reading a half-written file).
public static class RequestQueue
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string QueueDir(string dataDir) => Path.Combine(dataDir, "queue");

    public static void Enqueue(string dataDir, AppRequest request)
    {
        try
        {
            var dir = QueueDir(dataDir);
            Directory.CreateDirectory(dir);
            var final = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".json");
            var tmp = final + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(request, JsonOpts));
            File.Move(tmp, final);
        }
        catch (Exception ex)
        {
            Log.Error("写入请求队列失败", ex);
        }
    }

    /// Reads every request in the queue; returns (full file path, request) pairs and skips half-written files that cannot be read.
    public static List<(string File, AppRequest Request)> ReadAll(string dataDir)
    {
        var result = new List<(string, AppRequest)>();
        var dir = QueueDir(dataDir);
        if (!Directory.Exists(dir))
        {
            return result;
        }
        foreach (var file in Directory.GetFiles(dir, "*.json"))
        {
            try
            {
                var request = JsonSerializer.Deserialize<AppRequest>(File.ReadAllText(file), JsonOpts);
                if (request != null)
                {
                    result.Add((file, request));
                }
            }
            catch (Exception ex)
            {
                Log.Error("读取请求失败: " + file, ex);
            }
        }
        return result;
    }

    public static void Delete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex)
        {
            Log.Error("删除请求文件失败: " + file, ex);
        }
    }
}
