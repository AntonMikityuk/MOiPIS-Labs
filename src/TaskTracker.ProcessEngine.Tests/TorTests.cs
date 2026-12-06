using TaskTracker.ProcessEngine;
using TaskTracker.ProcessEngine.Engine;
using TaskTracker.ProcessEngine.Models;
using PEngine = TaskTracker.ProcessEngine.Engine.ProcessEngine;

namespace TaskTracker.ProcessEngine.Tests;

public class TorTests
{
    private static (PEngine engine, MemoryLog log, ObjectRegistry objects) SetupTor()
    {
        var basePath = Path.Combine(AppContext.BaseDirectory, "TestData");
        var classRegistry = new ClassRegistry();
        classRegistry.Load(YamlLoader.LoadClasses(File.ReadAllText(Path.Combine(basePath, "tor_classes.yaml"))));
        var userRegistry = new UserRegistry();
        userRegistry.Load(YamlLoader.LoadUsers(File.ReadAllText(Path.Combine(basePath, "tor_users.yaml"))));
        var objectRegistry = new ObjectRegistry();
        objectRegistry.Load(YamlLoader.LoadObjects(File.ReadAllText(Path.Combine(basePath, "tor_objects.yaml"))), classRegistry);
        var templateRegistry = new TemplateRegistry(classRegistry);
        templateRegistry.Load(YamlLoader.LoadTemplate(File.ReadAllText(Path.Combine(basePath, "ventilator_lifecycle.yaml"))));
        templateRegistry.Load(YamlLoader.LoadTemplate(File.ReadAllText(Path.Combine(basePath, "sensor_lifecycle.yaml"))));
        templateRegistry.Load(YamlLoader.LoadTemplate(File.ReadAllText(Path.Combine(basePath, "battery_lifecycle.yaml"))));
        var log = new MemoryLog();
        var engine = new PEngine(classRegistry, userRegistry, templateRegistry, objectRegistry, log);
        return (engine, log, objectRegistry);
    }

    private static void StartAll(PEngine e)
    {
        foreach (var id in new[] { "ivl-4012", "ivl-4087", "ivl-5108" })
            Assert.True(e.Start("gromov", id).Success, $"Start {id}");
        foreach (var id in new[] { "dk-11", "dk-18", "dk-25" })
            Assert.True(e.Start("gromov", id).Success, $"Start {id}");
        foreach (var id in new[] { "bp-04", "bp-08", "bp-19" })
            Assert.True(e.Start("gromov", id).Success, $"Start {id}");
    }

    private static void Ok(PEngine e, string user, string objectId, string action,
        Dictionary<string, object?>? metadata = null)
    {
        var r = e.Act(user, objectId, action, metadata);
        Assert.True(r.Success, $"{action} by {user} on {objectId}: {r.Message}");
    }

    private static void Edit(PEngine e, string user, string objectId, string param, object? value,
        Dictionary<string, object?>? metadata = null)
    {
        var r = e.EditParameter(user, objectId, param, value, metadata);
        Assert.True(r.Success, $"EditParam {param}={value} on {objectId}: {r.Message}");
    }

    // ==================== Core Mechanism Tests ====================

    [Fact]
    public void Metadata_PresentInLog()
    {
        var (e, log, _) = SetupTor();
        var meta = new Dictionary<string, object?> { ["work_type"] = "ТО-1", ["date"] = "2026-02-12" };
        e.Start("gromov", "ivl-4012", meta);

        var entry = log.Entries.Last();
        Assert.NotNull(entry.Metadata);
        Assert.Equal("ТО-1", entry.Metadata!["work_type"]);
        Assert.Equal("2026-02-12", entry.Metadata!["date"]);
    }

    [Fact]
    public void Metadata_AbsentWhenNotProvided()
    {
        var (e, log, _) = SetupTor();
        e.Start("gromov", "ivl-4012");

        var entry = log.Entries.Last();
        Assert.Null(entry.Metadata);
    }

    [Fact]
    public void PerTransitionRoles_EngineerAllowed()
    {
        var (e, log, _) = SetupTor();
        StartAll(e);
        var r = e.Act("gromov", "ivl-4012", "start_maintenance");
        Assert.True(r.Success, $"Engineer start_maintenance: {r.Message}");
        Assert.Equal("maintenance", e.GetProcess("ivl-4012")!.CurrentState);
    }

    [Fact]
    public void PerTransitionRoles_ClinicRepRejected()
    {
        var (e, log, _) = SetupTor();
        StartAll(e);
        var r = e.Act("lebedeva", "ivl-4012", "start_maintenance");
        Assert.False(r.Success);
        Assert.Contains("роль", r.Message);
        Assert.Equal("operating", e.GetProcess("ivl-4012")!.CurrentState);
    }

    [Fact]
    public void PerTransitionRoles_FallbackToStateRoles()
    {
        var (e, log, _) = SetupTor();
        StartAll(e);
        Ok(e, "gromov", "ivl-4012", "start_maintenance");
        var r = e.Act("gromov", "ivl-4012", "complete_work");
        Assert.True(r.Success, $"complete_work fallback: {r.Message}");
        Assert.Equal("acceptance", e.GetProcess("ivl-4012")!.CurrentState);
    }

    [Fact]
    public void LinkedParameterPredicate_InRange_AcceptWorkSucceeds()
    {
        var (e, log, _) = SetupTor();
        StartAll(e);
        Ok(e, "gromov", "ivl-4012", "start_maintenance");
        Edit(e, "gromov", "dk-11", "measurement_error", 1.2m);
        Edit(e, "gromov", "bp-04", "residual_capacity", 92m);
        Ok(e, "gromov", "dk-11", "calibrate");
        Ok(e, "gromov", "bp-04", "confirm_test");
        Edit(e, "gromov", "ivl-4012", "volume_deviation", 4.2m);
        Ok(e, "gromov", "ivl-4012", "complete_work");

        var r = e.Act("lebedeva", "ivl-4012", "accept_work");
        Assert.True(r.Success, $"accept_work with all OK: {r.Message}");
        Assert.Equal("operating", e.GetProcess("ivl-4012")!.CurrentState);
    }

    [Fact]
    public void LinkedParameterPredicate_OutOfRange_AcceptWorkRejected()
    {
        var (e, log, _) = SetupTor();
        StartAll(e);
        Ok(e, "gromov", "ivl-4012", "start_maintenance");
        Edit(e, "gromov", "dk-11", "measurement_error", 5.0m);
        Edit(e, "gromov", "bp-04", "residual_capacity", 92m);
        Ok(e, "gromov", "bp-04", "confirm_test");
        Edit(e, "gromov", "ivl-4012", "volume_deviation", 4.2m);
        Ok(e, "gromov", "ivl-4012", "complete_work");

        var r = e.Act("lebedeva", "ivl-4012", "accept_work");
        Assert.False(r.Success);
        Assert.Equal("acceptance", e.GetProcess("ivl-4012")!.CurrentState);
    }

    [Fact]
    public void LinkedParameterPredicate_AnyAggregate()
    {
        var classesYaml = @"
classes:
  - id: parent
    title: Parent
    parameters: []
  - id: child
    title: Child
    parameters:
      - id: score
        title: Score
        type: decimal
        min: 0
        max: 100
";
        var objectsYaml = @"
objects:
  - id: p1
    class: parent
    links:
      children: [c1, c2]
  - id: c1
    class: child
    values:
      score: 50
  - id: c2
    class: child
    values:
      score: 150
";
        var classRegistry = new ClassRegistry();
        classRegistry.Load(YamlLoader.LoadClasses(classesYaml));
        var objectRegistry = new ObjectRegistry();
        objectRegistry.Load(YamlLoader.LoadObjects(objectsYaml), classRegistry);
        var evaluator = new ConditionEvaluator(classRegistry);

        var allPred = new PredicateDefinition
        {
            Id = "all_ok", Process = "children", Parameter = "score",
            Operator = "in_range", Aggregate = "all"
        };
        var anyPred = new PredicateDefinition
        {
            Id = "any_ok", Process = "children", Parameter = "score",
            Operator = "in_range", Aggregate = "any"
        };

        var obj = objectRegistry.GetObject("p1")!;

        Assert.False(evaluator.EvaluateCondition(
            new List<List<string>> { new() { "all_ok" } },
            new Dictionary<string, PredicateDefinition> { ["all_ok"] = allPred },
            obj.Class, obj.Values ?? new(), obj.Links, null, objectRegistry.GetObject));

        Assert.True(evaluator.EvaluateCondition(
            new List<List<string>> { new() { "any_ok" } },
            new Dictionary<string, PredicateDefinition> { ["any_ok"] = anyPred },
            obj.Class, obj.Values ?? new(), obj.Links, null, objectRegistry.GetObject));
    }

    [Fact]
    public void LinkedParameterPredicate_OperatorAndValue()
    {
        var basePath = Path.Combine(AppContext.BaseDirectory, "TestData");
        var classRegistry = new ClassRegistry();
        classRegistry.Load(YamlLoader.LoadClasses(File.ReadAllText(Path.Combine(basePath, "tor_classes.yaml"))));
        var objectRegistry = new ObjectRegistry();
        objectRegistry.Load(YamlLoader.LoadObjects(File.ReadAllText(Path.Combine(basePath, "tor_objects.yaml"))), classRegistry);
        var evaluator = new ConditionEvaluator(classRegistry);

        var pred = new PredicateDefinition
        {
            Id = "test_pred", Process = "sensors", Parameter = "measurement_error",
            Operator = "<=", Value = 2.0m, Aggregate = "all"
        };
        var predicateMap = new Dictionary<string, PredicateDefinition> { ["test_pred"] = pred };
        var obj = objectRegistry.GetObject("ivl-4012")!;

        Assert.True(evaluator.EvaluateCondition(
            new List<List<string>> { new() { "test_pred" } },
            predicateMap, obj.Class, obj.Values!, obj.Links, null, objectRegistry.GetObject));

        var sensor = objectRegistry.GetObject("dk-11")!;
        sensor.Values!["measurement_error"] = 5.0m;

        Assert.False(evaluator.EvaluateCondition(
            new List<List<string>> { new() { "test_pred" } },
            predicateMap, obj.Class, obj.Values!, obj.Links, null, objectRegistry.GetObject));
    }

    [Fact]
    public void CompositionValidation_SharedOwnership_Throws()
    {
        var classesYaml = @"
classes:
  - id: parent_class
    title: Parent
    parameters: []
    composition_links: [children]
  - id: child_class
    title: Child
    parameters: []
";
        var classRegistry = new ClassRegistry();
        classRegistry.Load(YamlLoader.LoadClasses(classesYaml));

        var objectsYaml = @"
objects:
  - id: parent-1
    class: parent_class
    links:
      children: [child-1]
  - id: parent-2
    class: parent_class
    links:
      children: [child-1]
  - id: child-1
    class: child_class
";
        var objectRegistry = new ObjectRegistry();
        var ex = Assert.Throws<InvalidOperationException>(() =>
            objectRegistry.Load(YamlLoader.LoadObjects(objectsYaml), classRegistry));
        Assert.Contains("child-1", ex.Message);
    }

    [Fact]
    public void CompositionValidation_UniqueOwnership_NoThrow()
    {
        var (e, log, _) = SetupTor();
        Assert.NotNull(e);
    }

    [Fact]
    public void ReturnToService_AcceptanceToMaintenance()
    {
        var (e, log, _) = SetupTor();
        StartAll(e);
        Ok(e, "gromov", "ivl-4012", "start_maintenance");
        Edit(e, "gromov", "dk-11", "measurement_error", 1.2m);
        Edit(e, "gromov", "bp-04", "residual_capacity", 92m);
        Ok(e, "gromov", "dk-11", "calibrate");
        Ok(e, "gromov", "bp-04", "confirm_test");
        Edit(e, "gromov", "ivl-4012", "volume_deviation", 4.2m);
        Ok(e, "gromov", "ivl-4012", "complete_work");
        Assert.Equal("acceptance", e.GetProcess("ivl-4012")!.CurrentState);

        Ok(e, "lebedeva", "ivl-4012", "return_to_service");
        Assert.Equal("maintenance", e.GetProcess("ivl-4012")!.CurrentState);

        Ok(e, "gromov", "ivl-4012", "complete_work");
        Ok(e, "lebedeva", "ivl-4012", "accept_work");
        Assert.Equal("operating", e.GetProcess("ivl-4012")!.CurrentState);
    }

    [Fact]
    public void BatteryFaultCascade_ToVentilatorMaintenance()
    {
        var (e, log, _) = SetupTor();
        StartAll(e);

        Ok(e, "gromov", "bp-08", "detect_fault");

        Assert.Equal("maintenance", e.GetProcess("ivl-4087")!.CurrentState);
        Assert.Equal("calibration", e.GetProcess("dk-18")!.CurrentState);
        Assert.Equal("testing", e.GetProcess("bp-08")!.CurrentState);

        var faultEvents = log.Entries
            .Where(x => x.EventName == "component_fault" && x.SourceObject == "bp-08" && x.Result == "accepted")
            .ToList();
        Assert.Single(faultEvents);
    }

    [Fact]
    public void Decommission_ClinicRepCanDecommission()
    {
        var (e, log, _) = SetupTor();
        StartAll(e);
        var r = e.Act("lebedeva", "ivl-4012", "decommission");
        Assert.True(r.Success, $"decommission: {r.Message}");
        Assert.Equal("decommissioned", e.GetProcess("ivl-4012")!.CurrentState);

        var r2 = e.Act("gromov", "ivl-4012", "start_maintenance");
        Assert.False(r2.Success);
    }

    // ==================== Journal Scenario ====================

    [Fact]
    public void JournalScenario_FiveEntries()
    {
        var (e, log, objects) = SetupTor();
        StartAll(e);

        // ===== Entry 1: Feb — ИВЛ-4012 ТО-1 without defects =====
        Ok(e, "gromov", "ivl-4012", "start_maintenance",
            new() { ["work_type"] = "ТО-1", ["date"] = "2026-02-12" });
        Assert.Equal("maintenance", e.GetProcess("ivl-4012")!.CurrentState);
        Assert.Equal("calibration", e.GetProcess("dk-11")!.CurrentState);
        Assert.Equal("testing", e.GetProcess("bp-04")!.CurrentState);

        Edit(e, "gromov", "dk-11", "measurement_error", 1.2m);
        Edit(e, "gromov", "bp-04", "residual_capacity", 92m);
        Ok(e, "gromov", "dk-11", "calibrate");
        Ok(e, "gromov", "bp-04", "confirm_test");
        Assert.Equal("serviceable", e.GetProcess("dk-11")!.CurrentState);
        Assert.Equal("serviceable", e.GetProcess("bp-04")!.CurrentState);

        Edit(e, "gromov", "ivl-4012", "volume_deviation", 4.2m);
        Ok(e, "gromov", "ivl-4012", "complete_work");
        Ok(e, "lebedeva", "ivl-4012", "accept_work",
            new() { ["decision"] = "Изделие исправно, допущено к эксплуатации" });
        Assert.Equal("operating", e.GetProcess("ivl-4012")!.CurrentState);

        // ===== Entry 2: May — ИВЛ-5108 control + battery replacement =====
        Ok(e, "gromov", "ivl-5108", "start_maintenance",
            new() { ["work_type"] = "Контроль технического состояния", ["date"] = "2026-05-04" });
        Assert.Equal("maintenance", e.GetProcess("ivl-5108")!.CurrentState);
        Assert.Equal("calibration", e.GetProcess("dk-25")!.CurrentState);
        Assert.Equal("testing", e.GetProcess("bp-19")!.CurrentState);

        Edit(e, "gromov", "dk-25", "measurement_error", 1.8m);
        Edit(e, "gromov", "bp-19", "residual_capacity", 58m);
        Ok(e, "gromov", "dk-25", "calibrate");
        var failBattery = e.Act("gromov", "bp-19", "confirm_test");
        Assert.False(failBattery.Success);

        Edit(e, "gromov", "bp-19", "residual_capacity", 96m,
            new() { ["note"] = "Замена и зарядка АКБ БП-19" });
        Ok(e, "gromov", "bp-19", "confirm_test");
        Assert.Equal("serviceable", e.GetProcess("bp-19")!.CurrentState);

        Edit(e, "gromov", "ivl-5108", "volume_deviation", 8.5m);
        Ok(e, "gromov", "ivl-5108", "complete_work");
        Ok(e, "karpov", "ivl-5108", "accept_work",
            new() { ["decision"] = "Дефект АКБ устранён, допущен к эксплуатации" });
        Assert.Equal("operating", e.GetProcess("ivl-5108")!.CurrentState);

        // ===== Entry 3: Jul — ИВЛ-4087 ТО-2 + sensor calibration =====
        Ok(e, "titov", "ivl-4087", "start_maintenance",
            new() { ["work_type"] = "ТО-2", ["date"] = "2026-07-19" });
        Assert.Equal("calibration", e.GetProcess("dk-18")!.CurrentState);
        Assert.Equal("testing", e.GetProcess("bp-08")!.CurrentState);

        Edit(e, "titov", "dk-18", "measurement_error", 6.4m);
        Edit(e, "titov", "bp-08", "residual_capacity", 89m);
        var failSensor = e.Act("titov", "dk-18", "calibrate");
        Assert.False(failSensor.Success);

        Edit(e, "titov", "dk-18", "measurement_error", 1.1m,
            new() { ["note"] = "Замена ячейки и калибровка ДК-18" });
        Ok(e, "titov", "dk-18", "calibrate");
        Ok(e, "titov", "bp-08", "confirm_test");
        Edit(e, "titov", "ivl-4087", "volume_deviation", 5.1m);
        Ok(e, "titov", "ivl-4087", "complete_work");
        Ok(e, "sokolova", "ivl-4087", "accept_work",
            new() { ["decision"] = "После калибровки аппарат работоспособен, допущен к эксплуатации" });
        Assert.Equal("operating", e.GetProcess("ivl-4087")!.CurrentState);

        // ===== Entry 4: Sep — ИВЛ-4012 unplanned (sensor fault cascade) =====
        Edit(e, "gromov", "ivl-4012", "volume_deviation", 12.4m);
        Edit(e, "gromov", "dk-11", "measurement_error", 4.8m);

        Ok(e, "gromov", "dk-11", "detect_fault",
            new() { ["reason"] = "Уход точности дозирования объёма", ["date"] = "2026-09-14" });

        // Cascade: detect_fault emits component_fault→ivl-4012→maintenance→emits start_maintenance→dk-11 fault→calibration, bp-04→testing
        Assert.Equal("maintenance", e.GetProcess("ivl-4012")!.CurrentState);
        Assert.Equal("calibration", e.GetProcess("dk-11")!.CurrentState);
        Assert.Equal("testing", e.GetProcess("bp-04")!.CurrentState);

        var faultEvents = log.Entries.Where(x => x.EventName == "component_fault" && x.Result == "accepted").ToList();
        Assert.NotEmpty(faultEvents);

        Edit(e, "gromov", "bp-04", "residual_capacity", 88m);
        Ok(e, "gromov", "bp-04", "confirm_test");
        Edit(e, "gromov", "ivl-4012", "volume_deviation", 3.8m,
            new() { ["note"] = "Чистка клапана выдоха" });
        Edit(e, "gromov", "dk-11", "measurement_error", 1.4m,
            new() { ["note"] = "Стендовая калибровка ДК-11" });
        Ok(e, "gromov", "dk-11", "calibrate");
        Ok(e, "gromov", "ivl-4012", "complete_work");
        Ok(e, "lebedeva", "ivl-4012", "accept_work",
            new() { ["decision"] = "Дефекты устранены, допущен к эксплуатации" });
        Assert.Equal("operating", e.GetProcess("ivl-4012")!.CurrentState);

        // ===== Entry 5: Nov — ИВЛ-5108 ТО-1 without defects =====
        Ok(e, "titov", "ivl-5108", "start_maintenance",
            new() { ["work_type"] = "ТО-1", ["date"] = "2026-11-03" });
        Assert.Equal("calibration", e.GetProcess("dk-25")!.CurrentState);
        Assert.Equal("testing", e.GetProcess("bp-19")!.CurrentState);

        Edit(e, "titov", "dk-25", "measurement_error", 1.5m);
        Edit(e, "titov", "bp-19", "residual_capacity", 91m);
        Ok(e, "titov", "dk-25", "calibrate");
        Ok(e, "titov", "bp-19", "confirm_test");
        Edit(e, "titov", "ivl-5108", "volume_deviation", 7.0m);
        Ok(e, "titov", "ivl-5108", "complete_work");
        Ok(e, "karpov", "ivl-5108", "accept_work",
            new() { ["decision"] = "Изделие исправно, допущено к эксплуатации" });
        Assert.Equal("operating", e.GetProcess("ivl-5108")!.CurrentState);

        // ===== Final assertions =====
        Assert.Equal("operating", e.GetProcess("ivl-4012")!.CurrentState);
        Assert.Equal("operating", e.GetProcess("ivl-4087")!.CurrentState);
        Assert.Equal("operating", e.GetProcess("ivl-5108")!.CurrentState);

        var metaEntries = log.Entries.Where(x => x.Metadata != null).ToList();
        Assert.True(metaEntries.Count >= 10);

        var eventEntries = log.Entries.Where(x => x.EventName != null && x.Result == "accepted").ToList();
        Assert.True(eventEntries.Count >= 8);

        foreach (var ev in eventEntries)
            Assert.NotNull(ev.TriggeredBy);
    }
}
