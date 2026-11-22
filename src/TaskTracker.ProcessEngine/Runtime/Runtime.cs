namespace TaskTracker.ProcessEngine.Runtime;

/// <summary>
/// Экземпляр запущенного процесса (связывает объект с шаблоном и хранит текущее состояние)
/// </summary>
public class ProcessInstance
{
    /// <summary>
    /// ID объекта, над которым запущен процесс
    /// </summary>
    public string ObjectId { get; set; } = "";

    /// <summary>
    /// Класс объекта (определяет действующий шаблон)
    /// </summary>
    public string TemplateClass { get; set; } = "";

    /// <summary>
    /// Текущее состояние процесса
    /// </summary>
    public string CurrentState { get; set; } = "";

    /// <summary>
    /// Последнее успешное действие пользователя (null до первого действия; не обновляется событиями)
    /// </summary>
    public string? LastAction { get; set; }
}

/// <summary>
/// Результат выполнения команды движком процессов
/// </summary>
public class OperationResult
{
    /// <summary>
    /// Успех операции
    /// </summary>
    public bool Success { get; init; }

    /// <summary>
    /// Сообщение о результате
    /// </summary>
    public string Message { get; init; } = "";

    /// <summary>
    /// Состояние до операции
    /// </summary>
    public string? StateBefore { get; init; }

    /// <summary>
    /// Состояние после операции
    /// </summary>
    public string? StateAfter { get; init; }

    public static OperationResult Ok(string message, string? stateBefore = null, string? stateAfter = null) =>
        new() { Success = true, Message = message, StateBefore = stateBefore, StateAfter = stateAfter };

    public static OperationResult Fail(string message, string? stateBefore = null) =>
        new() { Success = false, Message = message, StateBefore = stateBefore, StateAfter = stateBefore };
}
