namespace TaskTracker.ProcessEngine.Service;

/// <summary>
/// Сообщение конечного автомата (содержит имя события и опциональные данные)
/// </summary>
public class Message
{
    /// <summary>
    /// Имя события
    /// </summary>
    public string Event { get; }

    /// <summary>
    /// Данные события (произвольный объект)
    /// </summary>
    public object? Data { get; }

    public Message(string @event, object? data = null)
    {
        Event = @event;
        Data = data;
    }
}
