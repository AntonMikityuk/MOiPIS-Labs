using System.Globalization;
using TaskTracker.ProcessEngine.Models;
using TaskTracker.ProcessEngine.Runtime;

namespace TaskTracker.ProcessEngine.Engine;

/// <summary>
/// Движок процессов: start запускает процесс над объектом, act выполняет действие
/// </summary>
public class ProcessEngine
{
    private readonly ClassRegistry _classes;
    private readonly UserRegistry _users;
    private readonly TemplateRegistry _templates;
    private readonly ObjectRegistry _objects;
    private readonly ConditionEvaluator _evaluator;
    private readonly IAuditLog _log;
    private readonly Dictionary<string, ProcessInstance> _processes = new();
    private readonly Queue<EventMessage> _eventQueue = new();
    private int _lastLogEntryId;

    public ProcessEngine(ClassRegistry classes, UserRegistry users,
        TemplateRegistry templates, ObjectRegistry objects, IAuditLog log)
    {
        _classes = classes;
        _users = users;
        _templates = templates;
        _objects = objects;
        _evaluator = new ConditionEvaluator(classes);
        _log = log;
    }

    /// <summary>
    /// Запустить процесс над существующим объектом
    /// </summary>
    public OperationResult Start(string userId, string objectId, Dictionary<string, object?>? metadata = null)
    {
        if (!_users.Exists(userId))
            return Log("start", userId, objectId, null, "rejected", "Пользователь не найден", metadata: metadata);

        var obj = _objects.GetObject(objectId);
        if (obj == null)
            return Log("start", userId, objectId, null, "rejected", "Объект не найден", metadata: metadata);

        if (_processes.ContainsKey(objectId))
        {
            var cur = _processes[objectId].CurrentState;
            return Log("start", userId, objectId, cur, "rejected", "Процесс над объектом уже запущен", cur, metadata: metadata);
        }

        var template = _templates.GetActingTemplate(obj.Class);
        if (template == null)
            return Log("start", userId, objectId, null, "rejected",
                $"Для класса '{obj.Class}' нет шаблона процесса", metadata: metadata);

        if (!_users.HasAnyRole(userId, template.CreateRoles))
            return Log("start", userId, objectId, null, "rejected",
                $"Требуется роль для запуска: {string.Join(" или ", template.CreateRoles)}", metadata: metadata);

        var initial = template.States.FirstOrDefault(s => s.Initial);
        if (initial == null)
            return Log("start", userId, objectId, null, "error",
                "В шаблоне нет начального состояния", metadata: metadata);

        _processes[objectId] = new ProcessInstance
        {
            ObjectId = objectId,
            TemplateClass = obj.Class,
            CurrentState = initial.Id
        };

        return Log("start", userId, objectId, null, "accepted", "Процесс запущен", initial.Id, metadata: metadata);
    }

    /// <summary>
    /// Выполнить действие над объектом с запущенным процессом
    /// </summary>
    public OperationResult Act(string userId, string objectId, string actionId, Dictionary<string, object?>? metadata = null)
    {
        if (!_users.Exists(userId))
            return Log("action", userId, objectId, null, "rejected", "Пользователь не найден", action: actionId, metadata: metadata);

        var obj = _objects.GetObject(objectId);
        if (obj == null)
            return Log("action", userId, objectId, null, "rejected", "Объект не найден", action: actionId, metadata: metadata);

        if (!_processes.TryGetValue(objectId, out var instance))
            return Log("action", userId, objectId, null, "rejected", "Процесс не запущен", action: actionId, metadata: metadata);

        var template = _templates.GetActingTemplate(instance.TemplateClass)!;
        var state = template.States.FirstOrDefault(s => s.Id == instance.CurrentState);
        if (state == null)
            return Log("action", userId, objectId, instance.CurrentState, "error",
                "Текущее состояние не найдено в шаблоне", action: actionId, metadata: metadata);

        if (state.Final)
            return Log("action", userId, objectId, instance.CurrentState, "rejected",
                "Процесс завершён", action: actionId, metadata: metadata);

        var candidates = template.Transitions
            .Where(t => t.From == state.Id && t.Action == actionId && t.OnEvent == null).ToList();
        if (candidates.Count == 0)
            return Log("action", userId, objectId, instance.CurrentState, "rejected",
                "Действие не предусмотрено в текущем состоянии", action: actionId, metadata: metadata);

        var roleFiltered = candidates
            .Where(t => t.Roles != null && t.Roles.Count > 0
                ? _users.HasAnyRole(userId, t.Roles)
                : _users.HasAnyRole(userId, state.Roles))
            .ToList();
        if (roleFiltered.Count == 0)
        {
            var allRoles = candidates
                .SelectMany(t => t.Roles != null && t.Roles.Count > 0 ? t.Roles : state.Roles)
                .Distinct().ToList();
            return Log("action", userId, objectId, instance.CurrentState, "rejected",
                $"Требуется роль: {string.Join(" или ", allRoles)}", action: actionId, metadata: metadata);
        }

        var map = template.Predicates.ToDictionary(p => p.Id);
        var values = obj.Values ?? new Dictionary<string, object?>();
        var matched = roleFiltered
            .Where(t => _evaluator.EvaluateCondition(t.Condition, map, obj.Class, values, obj.Links, GetProcess, _objects.GetObject))
            .ToList();

        if (matched.Count == 0)
            return Log("action", userId, objectId, instance.CurrentState, "rejected",
                "Условие перехода не выполнено", action: actionId, metadata: metadata);

        if (matched.Count > 1)
            return Log("action", userId, objectId, instance.CurrentState, "error",
                "Ошибка шаблона: выполнены условия нескольких переходов", action: actionId, metadata: metadata);

        var transition = matched[0];

        if (transition.Emit != null && transition.Emit.Count > 0)
        {
            foreach (var emit in transition.Emit)
            {
                if (obj.Links == null || !obj.Links.TryGetValue(emit.To, out var targets) || targets.Count == 0)
                    return Log("action", userId, objectId, instance.CurrentState, "rejected",
                        $"Связь '{emit.To}' для события '{emit.Event}' отсутствует или пуста", action: actionId, metadata: metadata);
            }
        }

        var oldState = instance.CurrentState;
        instance.CurrentState = transition.To;
        instance.LastAction = actionId;

        var result = Log("action", userId, objectId, oldState, "accepted",
            $"Переход в состояние '{transition.To}'", transition.To, actionId, metadata);
        var triggerLogId = _lastLogEntryId;

        if (transition.Emit != null)
        {
            foreach (var emit in transition.Emit)
            {
                foreach (var targetId in obj.Links![emit.To]!)
                {
                    _eventQueue.Enqueue(new EventMessage
                    {
                        EventName = emit.Event,
                        SourceObjectId = objectId,
                        TargetObjectId = targetId,
                        TriggeredByLogId = triggerLogId
                    });
                }
            }
        }

        ProcessEventQueue();
        return result;
    }

    /// <summary>
    /// Получить экземпляр процесса по id объекта (null если не запущен)
    /// </summary>
    public ProcessInstance? GetProcess(string objectId) =>
        _processes.TryGetValue(objectId, out var p) ? p : null;

    /// <summary>
    /// Изменить значение параметра объекта с проверкой типа, диапазона, роли и состояния
    /// </summary>
    public OperationResult EditParameter(string userId, string objectId, string parameterId, object? newValue, Dictionary<string, object?>? metadata = null)
    {
        if (!_users.Exists(userId))
            return Log("edit", userId, objectId, null, "rejected", "Пользователь не найден", action: parameterId, metadata: metadata);

        var obj = _objects.GetObject(objectId);
        if (obj == null)
            return Log("edit", userId, objectId, null, "rejected", "Объект не найден", action: parameterId, metadata: metadata);

        if (_processes.TryGetValue(objectId, out var instance))
        {
            var template = _templates.GetActingTemplate(instance.TemplateClass)!;
            var state = template.States.FirstOrDefault(s => s.Id == instance.CurrentState);
            if (state != null && state.Final)
                return Log("edit", userId, objectId, instance.CurrentState, "rejected",
                    "Изменение параметров запрещено в конечном состоянии", action: parameterId, metadata: metadata);
            if (state != null && !_users.HasAnyRole(userId, state.Roles))
                return Log("edit", userId, objectId, instance.CurrentState, "rejected",
                    $"Требуется роль: {string.Join(" или ", state.Roles)}", action: parameterId, metadata: metadata);
        }

        var effectiveParams = _classes.GetEffectiveParameters(obj.Class);
        var paramDef = effectiveParams.FirstOrDefault(p => p.Id == parameterId);
        if (paramDef == null)
            return Log("edit", userId, objectId,
                _processes.TryGetValue(objectId, out var p) ? p.CurrentState : null,
                "rejected", $"Параметр '{parameterId}' не определён для класса '{obj.Class}'", action: parameterId, metadata: metadata);

        if (newValue != null)
        {
            try
            {
                newValue = paramDef.Type switch
                {
                    ParameterType.Integer => Convert.ToInt32(newValue, CultureInfo.InvariantCulture),
                    ParameterType.Decimal => Convert.ToDecimal(newValue, CultureInfo.InvariantCulture),
                    ParameterType.String => Convert.ToString(newValue, CultureInfo.InvariantCulture),
                    _ => newValue
                };
            }
            catch
            {
                return Log("edit", userId, objectId,
                    _processes.TryGetValue(objectId, out var p2) ? p2.CurrentState : null,
                    "rejected", $"Значение не соответствует типу {paramDef.Type}", action: parameterId, metadata: metadata);
            }

        }

        obj.Values ??= new Dictionary<string, object?>();
        obj.Values[parameterId] = newValue;

        var currentState = _processes.TryGetValue(objectId, out var proc) ? proc.CurrentState : null;
        return Log("edit", userId, objectId, currentState, "accepted",
            $"Параметр '{parameterId}' изменён", currentState, parameterId, metadata);
    }

    /// <summary>
    /// Обработать все события из очереди последовательно (каскадные добавляются в конец)
    /// </summary>
    private void ProcessEventQueue()
    {
        while (_eventQueue.Count > 0)
        {
            var evt = _eventQueue.Dequeue();
            ProcessEvent(evt);
        }
    }

    /// <summary>
    /// Обработать одно событие: найти on_event-переход, проверить источник и условие, выполнить
    /// </summary>
    private void ProcessEvent(EventMessage evt)
    {
        var targetObj = _objects.GetObject(evt.TargetObjectId);
        if (targetObj == null)
        {
            LogEvent(evt.EventName, evt.SourceObjectId, evt.TargetObjectId,
                null, "rejected", "Объект-получатель не найден", triggeredBy: evt.TriggeredByLogId);
            return;
        }

        if (!_processes.TryGetValue(evt.TargetObjectId, out var targetInstance))
        {
            LogEvent(evt.EventName, evt.SourceObjectId, evt.TargetObjectId,
                null, "rejected", "Процесс получателя не запущен", triggeredBy: evt.TriggeredByLogId);
            return;
        }

        var template = _templates.GetActingTemplate(targetInstance.TemplateClass)!;
        var state = template.States.FirstOrDefault(s => s.Id == targetInstance.CurrentState);
        if (state == null)
        {
            LogEvent(evt.EventName, evt.SourceObjectId, evt.TargetObjectId,
                targetInstance.CurrentState, "error", "Состояние получателя не найдено в шаблоне",
                triggeredBy: evt.TriggeredByLogId);
            return;
        }

        if (state.Final)
        {
            LogEvent(evt.EventName, evt.SourceObjectId, evt.TargetObjectId,
                targetInstance.CurrentState, "rejected", "Процесс получателя завершён",
                triggeredBy: evt.TriggeredByLogId);
            return;
        }

        var candidates = template.Transitions
            .Where(t => t.From == targetInstance.CurrentState && t.OnEvent == evt.EventName)
            .ToList();

        if (candidates.Count == 0)
        {
            LogEvent(evt.EventName, evt.SourceObjectId, evt.TargetObjectId,
                targetInstance.CurrentState, "rejected", "Нет обработчика для события",
                triggeredBy: evt.TriggeredByLogId);
            return;
        }

        var sourceValid = candidates.Where(t =>
        {
            if (t.Source == null) return true;
            return targetObj.Links != null
                && targetObj.Links.TryGetValue(t.Source, out var allowed)
                && allowed.Contains(evt.SourceObjectId);
        }).ToList();

        if (sourceValid.Count == 0)
        {
            LogEvent(evt.EventName, evt.SourceObjectId, evt.TargetObjectId,
                targetInstance.CurrentState, "rejected", "Источник не разрешён для этого события",
                triggeredBy: evt.TriggeredByLogId);
            return;
        }

        var map = template.Predicates.ToDictionary(p => p.Id);
        var values = targetObj.Values ?? new Dictionary<string, object?>();
        var matched = sourceValid
            .Where(t => _evaluator.EvaluateCondition(t.Condition, map, targetObj.Class, values, targetObj.Links, GetProcess, _objects.GetObject))
            .ToList();

        if (matched.Count == 0)
        {
            LogEvent(evt.EventName, evt.SourceObjectId, evt.TargetObjectId,
                targetInstance.CurrentState, "rejected", "Условие обработчика не выполнено",
                triggeredBy: evt.TriggeredByLogId);
            return;
        }

        if (matched.Count > 1)
        {
            LogEvent(evt.EventName, evt.SourceObjectId, evt.TargetObjectId,
                targetInstance.CurrentState, "error", "Несколько подходящих обработчиков",
                triggeredBy: evt.TriggeredByLogId);
            return;
        }

        var transition = matched[0];

        if (transition.Emit != null && transition.Emit.Count > 0)
        {
            foreach (var emit in transition.Emit)
            {
                if (targetObj.Links == null || !targetObj.Links.TryGetValue(emit.To, out var emitTargets) || emitTargets.Count == 0)
                {
                    LogEvent(evt.EventName, evt.SourceObjectId, evt.TargetObjectId,
                        targetInstance.CurrentState, "rejected",
                        $"Связь '{emit.To}' для каскадного события отсутствует или пуста",
                        triggeredBy: evt.TriggeredByLogId);
                    return;
                }
            }
        }

        var oldState = targetInstance.CurrentState;
        targetInstance.CurrentState = transition.To;

        var logId = LogEvent(evt.EventName, evt.SourceObjectId, evt.TargetObjectId,
            oldState, "accepted", $"Переход по событию в '{transition.To}'",
            transition.To, evt.TriggeredByLogId);

        if (transition.Emit != null)
        {
            foreach (var emit in transition.Emit)
            {
                foreach (var cascadeTargetId in targetObj.Links![emit.To]!)
                {
                    _eventQueue.Enqueue(new EventMessage
                    {
                        EventName = emit.Event,
                        SourceObjectId = evt.TargetObjectId,
                        TargetObjectId = cascadeTargetId,
                        TriggeredByLogId = logId
                    });
                }
            }
        }
    }

    private OperationResult Log(string type, string userId, string objectId,
        string? stateBefore, string result, string message,
        string? stateAfter = null, string? action = null,
        Dictionary<string, object?>? metadata = null)
    {
        stateAfter ??= stateBefore;

        object command = action != null
            ? new { type, user = userId, @object = objectId, action }
            : (object)new { type, user = userId, @object = objectId };

        _lastLogEntryId = _log.Write(new AuditLogEntry
        {
            Command = command,
            User = userId,
            Object = objectId,
            StateBefore = stateBefore,
            StateAfter = stateAfter,
            Result = result,
            Reason = result != "accepted" ? message : null,
            Metadata = metadata
        });

        return result == "accepted"
            ? OperationResult.Ok(message, stateBefore, stateAfter)
            : OperationResult.Fail(message, stateBefore);
    }

    private int LogEvent(string eventName, string sourceObjectId, string targetObjectId,
        string? stateBefore, string result, string message,
        string? stateAfter = null, int? triggeredBy = null)
    {
        stateAfter ??= stateBefore;

        return _log.Write(new AuditLogEntry
        {
            Command = new { type = "event", @event = eventName, source = sourceObjectId, target = targetObjectId },
            User = "system",
            Object = targetObjectId,
            StateBefore = stateBefore,
            StateAfter = stateAfter,
            Result = result,
            Reason = result != "accepted" ? message : null,
            TriggeredBy = triggeredBy,
            EventName = eventName,
            SourceObject = sourceObjectId
        });
    }

    private class EventMessage
    {
        public string EventName { get; init; } = "";
        public string SourceObjectId { get; init; } = "";
        public string TargetObjectId { get; init; } = "";
        public int TriggeredByLogId { get; init; }
    }
}
