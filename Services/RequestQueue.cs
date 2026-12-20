using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace DeskDrawer.Services;

/// 一次命令行请求。第二个实例把请求写进队列，主实例合并处理后删除。
public sealed class AppRequest
{
    public string Type { get; set; } = "";
    public string? FolderId { get; set; }
    public string? Path { get; set; }
    public string[]? Paths { get; set; }
    public string? Value { get; set; }
}

/// 请求队列：落在数据目录的 queue\ 下，每个请求一个 .json 文件（先写 .tmp 再改名，避免读到半截）。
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

    /// 读取队列里全部请求；返回 (文件完整路径, 请求)，读不了半截文件就跳过。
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
