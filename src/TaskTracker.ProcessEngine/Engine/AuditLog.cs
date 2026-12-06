using System.Text.Json;
using System.Text.Json.Serialization;

namespace TaskTracker.ProcessEngine.Engine;

/// <summary>
/// Запись журнала обработки команд (формат JSON/JSONL)
/// </summary>
public class AuditLogEntry
{
    [JsonPropertyName("id")]
    public int Id { get; set; }

    [JsonPropertyName("command")]
    public object Command { get; set; } = new();

    [JsonPropertyName("user")]
    public string User { get; set; } = "";

    [JsonPropertyName("object")]
    public string Object { get; set; } = "";

    [JsonPropertyName("state_before")]
    public string? StateBefore { get; set; }

    [JsonPropertyName("state_after")]
    public string? StateAfter { get; set; }

    [JsonPropertyName("result")]
    public string Result { get; set; } = "";

    [JsonPropertyName("reason")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Reason { get; set; }

    [JsonPropertyName("triggered_by")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? TriggeredBy { get; set; }

    [JsonPropertyName("event_name")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? EventName { get; set; }

    [JsonPropertyName("source_object")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceObject { get; set; }

    [JsonPropertyName("metadata")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, object?>? Metadata { get; set; }
}

/// <summary>
/// Интерфейс журнала — каждая команда (успех, отказ, ошибка) записывается
/// </summary>
public interface IAuditLog
{
    int Write(AuditLogEntry entry);
}

/// <summary>
/// Запись в JSONL-файл (один JSON-объект на строку)
/// </summary>
public class JsonLinesLog : IAuditLog, IDisposable
{
    private readonly StreamWriter _writer;
    private int _nextId = 1;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public JsonLinesLog(StreamWriter writer) => _writer = writer;

    public int Write(AuditLogEntry entry)
    {
        entry.Id = _nextId++;
        _writer.WriteLine(JsonSerializer.Serialize(entry, JsonOpts));
        _writer.Flush();
        return entry.Id;
    }

    public void Dispose() => _writer.Dispose();
}

/// <summary>
/// In-memory журнал для тестов (позволяет проверять записи без файлового ввода-вывода)
/// </summary>
public class MemoryLog : IAuditLog
{
    private int _nextId = 1;
    public List<AuditLogEntry> Entries { get; } = new();

    public int Write(AuditLogEntry entry)
    {
        entry.Id = _nextId++;
        Entries.Add(entry);
        return entry.Id;
    }
}
