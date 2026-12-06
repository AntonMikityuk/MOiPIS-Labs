using System.Globalization;
using TaskTracker.ProcessEngine;
using TaskTracker.ProcessEngine.Engine;
using TaskTracker.ProcessEngine.Models;
using TaskTracker.ProcessEngine.Runtime;

namespace TaskTracker.Web.Services;

public class ProcessEngineService
{
    private readonly TaskTracker.ProcessEngine.Engine.ProcessEngine _engine;
    private readonly MemoryLog _log;
    private readonly ClassRegistry _classRegistry;
    private readonly UserRegistry _userRegistry;
    private readonly ObjectRegistry _objectRegistry;
    private readonly string _dataPath;

    public UsersFile UsersData { get; }
    public ObjectsFile ObjectsData { get; }
    public ClassesFile ClassesData { get; }
    public List<ProcessTemplateDefinition> Templates { get; }
    public TemplateRegistry TemplateRegistry { get; }

    public ProcessEngineService(string dataPath)
    {
        _dataPath = dataPath;
        var classesYaml = File.ReadAllText(Path.Combine(dataPath, "classes.yaml"));
        var usersYaml = File.ReadAllText(Path.Combine(dataPath, "users.yaml"));
        var objectsYaml = File.ReadAllText(Path.Combine(dataPath, "objects.yaml"));

        ClassesData = YamlLoader.LoadClasses(classesYaml);
        UsersData = YamlLoader.LoadUsers(usersYaml);
        ObjectsData = YamlLoader.LoadObjects(objectsYaml);

        _classRegistry = new ClassRegistry();
        _classRegistry.Load(ClassesData);

        _userRegistry = new UserRegistry();
        _userRegistry.Load(UsersData);

        TemplateRegistry = new TemplateRegistry(_classRegistry);
        Templates = new List<ProcessTemplateDefinition>();

        foreach (var file in Directory.GetFiles(dataPath, "*_lifecycle.yaml"))
        {
            var yaml = File.ReadAllText(file);
            var template = YamlLoader.LoadTemplate(yaml);
            Templates.Add(template);
            TemplateRegistry.Load(template);
        }

        _objectRegistry = new ObjectRegistry();
        _objectRegistry.Load(ObjectsData, _classRegistry);

        _log = new MemoryLog();
        _engine = new TaskTracker.ProcessEngine.Engine.ProcessEngine(_classRegistry, _userRegistry, TemplateRegistry, _objectRegistry, _log);
    }

    public OperationResult Start(string userId, string objectId, Dictionary<string, object?>? metadata = null)
        => _engine.Start(userId, objectId, metadata);
    public OperationResult Act(string userId, string objectId, string actionId, Dictionary<string, object?>? metadata = null)
        => _engine.Act(userId, objectId, actionId, metadata);
    public ProcessInstance? GetProcess(string objectId) => _engine.GetProcess(objectId);
    public List<AuditLogEntry> GetAuditLog() => _log.Entries;

    public List<ActionDefinition> GetAvailableActions(string objectId)
    {
        var process = _engine.GetProcess(objectId);
        if (process == null) return [];

        var template = TemplateRegistry.GetActingTemplate(process.TemplateClass);
        if (template == null) return [];

        var state = template.States.FirstOrDefault(s => s.Id == process.CurrentState);
        if (state == null || state.Final) return [];

        var actionIds = template.Transitions
            .Where(t => t.From == process.CurrentState && t.OnEvent == null)
            .Select(t => t.Action)
            .Distinct()
            .ToList();

        return template.Actions.Where(a => actionIds.Contains(a.Id)).ToList();
    }

    public List<ActionDefinition> GetAvailableActionsForUser(string objectId, string userId)
    {
        var process = _engine.GetProcess(objectId);
        if (process == null) return [];

        var template = TemplateRegistry.GetActingTemplate(process.TemplateClass);
        if (template == null) return [];

        var state = template.States.FirstOrDefault(s => s.Id == process.CurrentState);
        if (state == null || state.Final) return [];

        var userRoles = UsersData.Users.FirstOrDefault(u => u.Id == userId)?.Roles ?? [];

        var actionIds = template.Transitions
            .Where(t => t.From == process.CurrentState && t.OnEvent == null)
            .Where(t =>
            {
                var roles = t.Roles != null && t.Roles.Count > 0 ? t.Roles : state.Roles;
                return roles.Any(r => userRoles.Contains(r));
            })
            .Select(t => t.Action)
            .Distinct()
            .ToList();

        return template.Actions.Where(a => actionIds.Contains(a.Id)).ToList();
    }

    public string? GetParentObjectId(string objectId)
    {
        var obj = GetObjectById(objectId);
        if (obj?.Links == null) return null;
        if (obj.Links.TryGetValue("owner", out var owners) && owners.Count > 0)
            return owners[0];
        return null;
    }

    public string GetStateName(string stateId, string classId)
    {
        var template = TemplateRegistry.GetActingTemplate(classId);
        return template?.States.FirstOrDefault(s => s.Id == stateId)?.Title ?? stateId;
    }

    public string GetActionName(string actionId, string classId)
    {
        var template = TemplateRegistry.GetActingTemplate(classId);
        return template?.Actions.FirstOrDefault(a => a.Id == actionId)?.Title ?? actionId;
    }

    public List<ParameterDefinition> GetClassParameters(string classId) =>
        _classRegistry.GetEffectiveParameters(classId);

    public string? AddUser(string id, string name, List<string> roles)
    {
        if (string.IsNullOrWhiteSpace(id)) return "ID не указан";
        if (string.IsNullOrWhiteSpace(name)) return "Имя не указано";
        if (roles.Count == 0) return "Не выбрана ни одна роль";
        if (UsersData.Users.Any(u => u.Id == id)) return $"Пользователь '{id}' уже существует";

        UsersData.Users.Add(new UserDefinition { Id = id, Name = name, Roles = new List<string>(roles) });
        _userRegistry.Load(UsersData);
        SaveUsers();
        return null;
    }

    public string? AddObject(string id, string classId, Dictionary<string, string> rawValues, Dictionary<string, List<string>>? links = null)
    {
        if (string.IsNullOrWhiteSpace(id)) return "ID не указан";
        if (string.IsNullOrWhiteSpace(classId)) return "Класс не выбран";
        if (ObjectsData.Objects.Any(o => o.Id == id)) return $"Объект '{id}' уже существует";
        if (!_classRegistry.Exists(classId)) return $"Класс '{classId}' не найден";

        var values = new Dictionary<string, object?>();
        var parameters = _classRegistry.GetEffectiveParameters(classId);
        foreach (var p in parameters)
        {
            if (rawValues.TryGetValue(p.Id, out var rawVal) && !string.IsNullOrEmpty(rawVal))
            {
                try
                {
                    object? val = p.Type switch
                    {
                        ParameterType.Integer => int.Parse(rawVal, CultureInfo.InvariantCulture),
                        ParameterType.Decimal => decimal.Parse(rawVal, CultureInfo.InvariantCulture),
                        _ => rawVal
                    };
                    values[p.Id] = val;
                }
                catch
                {
                    return $"Неверный формат '{p.Title}': ожидается {p.Type}";
                }
            }
        }

        var obj = new ObjectDefinition
        {
            Id = id,
            Class = classId,
            Values = values.Count > 0 ? values : null,
            Links = links != null && links.Count > 0 ? links : null
        };
        ObjectsData.Objects.Add(obj);
        _objectRegistry.Load(ObjectsData, _classRegistry);
        SaveObjects();
        return null;
    }

    public OperationResult EditParameter(string userId, string objectId, string parameterId, object? newValue, Dictionary<string, object?>? metadata = null)
    {
        var result = _engine.EditParameter(userId, objectId, parameterId, newValue, metadata);
        if (result.Success)
        {
            var registryObj = _objectRegistry.GetObject(objectId);
            var dataObj = ObjectsData.Objects.FirstOrDefault(o => o.Id == objectId);
            if (registryObj != null && dataObj != null)
                dataObj.Values = registryObj.Values != null
                    ? new Dictionary<string, object?>(registryObj.Values)
                    : null;
            SaveObjects();
        }
        return result;
    }

    public ObjectDefinition? GetObjectById(string objectId) =>
        ObjectsData.Objects.FirstOrDefault(o => o.Id == objectId);

    private void SaveUsers() =>
        File.WriteAllText(Path.Combine(_dataPath, "users.yaml"), YamlLoader.SaveUsers(UsersData));

    private void SaveObjects() =>
        File.WriteAllText(Path.Combine(_dataPath, "objects.yaml"), YamlLoader.SaveObjects(ObjectsData));
}
