using TaskTracker.ProcessEngine;
using TaskTracker.ProcessEngine.Engine;
using PEngine = TaskTracker.ProcessEngine.Engine.ProcessEngine;

namespace TaskTracker.ProcessEngine.Tests;

public class InteractionTests
{
    private static (PEngine engine, MemoryLog log) SetupInteraction()
    {
        var basePath = Path.Combine(AppContext.BaseDirectory, "TestData");
        var classRegistry = new ClassRegistry();
        classRegistry.Load(YamlLoader.LoadClasses(File.ReadAllText(Path.Combine(basePath, "interaction_classes.yaml"))));
        var userRegistry = new UserRegistry();
        userRegistry.Load(YamlLoader.LoadUsers(File.ReadAllText(Path.Combine(basePath, "interaction_users.yaml"))));
        var objectRegistry = new ObjectRegistry();
        objectRegistry.Load(YamlLoader.LoadObjects(File.ReadAllText(Path.Combine(basePath, "interaction_objects.yaml"))), classRegistry);
        var templateRegistry = new TemplateRegistry(classRegistry);
        templateRegistry.Load(YamlLoader.LoadTemplate(File.ReadAllText(Path.Combine(basePath, "order_lifecycle.yaml"))));
        templateRegistry.Load(YamlLoader.LoadTemplate(File.ReadAllText(Path.Combine(basePath, "company_lifecycle.yaml"))));
        templateRegistry.Load(YamlLoader.LoadTemplate(File.ReadAllText(Path.Combine(basePath, "notification_lifecycle.yaml"))));
        var log = new MemoryLog();
        var engine = new PEngine(classRegistry, userRegistry, templateRegistry, objectRegistry, log);
        return (engine, log);
    }

    [Fact]
    public void DependentTransition_RejectedThenSucceeds()
    {
        var (e, log) = SetupInteraction();

        Assert.True(e.Start("manager-1", "order-1").Success);
        Assert.True(e.Start("inspector-1", "company-1").Success);

        var r = e.Act("manager-1", "order-1", "submit");
        Assert.False(r.Success);
        Assert.Equal("preparing", e.GetProcess("order-1")!.CurrentState);

        Assert.True(e.Act("inspector-1", "company-1", "approve").Success);
        Assert.Equal("verified", e.GetProcess("company-1")!.CurrentState);

        var r2 = e.Act("manager-1", "order-1", "submit");
        Assert.True(r2.Success, $"submit after approve: {r2.Message}");
        Assert.Equal("ready", e.GetProcess("order-1")!.CurrentState);
    }

    [Fact]
    public void EventTriggered_ReceiverChangesState()
    {
        var (e, log) = SetupInteraction();

        Assert.True(e.Start("manager-1", "order-1").Success);
        Assert.True(e.Start("inspector-1", "company-1").Success);

        Assert.True(e.Act("inspector-1", "company-1", "approve").Success);
        Assert.True(e.Act("manager-1", "order-1", "submit").Success);
        Assert.Equal("ready", e.GetProcess("order-1")!.CurrentState);

        Assert.True(e.Act("inspector-1", "company-1", "revise").Success);
        Assert.Equal("checking", e.GetProcess("company-1")!.CurrentState);
        Assert.Equal("preparing", e.GetProcess("order-1")!.CurrentState);

        var eventEntries = log.Entries.Where(x => x.EventName != null).ToList();
        Assert.NotEmpty(eventEntries);
        var eventEntry = eventEntries.First(x => x.Result == "accepted");
        Assert.Equal("customer_changed", eventEntry.EventName);
        Assert.Equal("company-1", eventEntry.SourceObject);
        Assert.Equal("order-1", eventEntry.Object);
    }

    [Fact]
    public void NoEvents_WhenActionFails()
    {
        var (e, log) = SetupInteraction();

        Assert.True(e.Start("manager-1", "order-1").Success);
        Assert.True(e.Start("inspector-1", "company-1").Success);

        var r = e.Act("manager-1", "order-1", "submit");
        Assert.False(r.Success);

        var eventEntries = log.Entries.Where(x => x.EventName != null).ToList();
        Assert.Empty(eventEntries);
    }

    [Fact]
    public void EventDelivery_UnstartedReceiver_SourceNotRolledBack()
    {
        var (e, log) = SetupInteraction();

        Assert.True(e.Start("inspector-1", "company-1").Success);
        Assert.True(e.Act("inspector-1", "company-1", "approve").Success);
        Assert.Equal("verified", e.GetProcess("company-1")!.CurrentState);

        Assert.True(e.Act("inspector-1", "company-1", "revise").Success);

        Assert.Equal("checking", e.GetProcess("company-1")!.CurrentState);
        Assert.Null(e.GetProcess("order-1"));

        var eventEntries = log.Entries.Where(x => x.EventName != null).ToList();
        Assert.Single(eventEntries);
        Assert.Equal("rejected", eventEntries[0].Result);
        Assert.Contains("не запущен", eventEntries[0].Reason!);
    }

    [Fact]
    public void LogTraceability_CommandAndEvent()
    {
        var (e, log) = SetupInteraction();

        Assert.True(e.Start("manager-1", "order-1").Success);
        Assert.True(e.Start("inspector-1", "company-1").Success);
        Assert.True(e.Act("inspector-1", "company-1", "approve").Success);
        Assert.True(e.Act("manager-1", "order-1", "submit").Success);

        Assert.True(e.Act("inspector-1", "company-1", "revise").Success);

        var reviseEntry = log.Entries.First(x =>
            x.Result == "accepted" && x.Object == "company-1"
            && x.StateBefore == "verified" && x.StateAfter == "checking");

        var eventEntry = log.Entries.First(x => x.EventName == "customer_changed" && x.Result == "accepted");

        Assert.Equal(reviseEntry.Id, eventEntry.TriggeredBy);
    }

    [Fact]
    public void AnyAggregator_WithMultipleLinkedObjects()
    {
        var (e, log) = SetupInteraction();

        Assert.True(e.Start("manager-1", "order-2").Success);
        Assert.True(e.Start("inspector-1", "company-1").Success);
        Assert.True(e.Start("inspector-1", "company-2").Success);

        // Approve only company-1
        Assert.True(e.Act("inspector-1", "company-1", "approve").Success);
        Assert.Equal("verified", e.GetProcess("company-1")!.CurrentState);
        Assert.Equal("checking", e.GetProcess("company-2")!.CurrentState);

        // submit (all aggregate) should fail — company-2 not verified
        var r1 = e.Act("manager-1", "order-2", "submit");
        Assert.False(r1.Success);

        // quick_submit (any aggregate) should succeed — company-1 is verified
        var r2 = e.Act("manager-1", "order-2", "quick_submit");
        Assert.True(r2.Success, $"quick_submit with any: {r2.Message}");
        Assert.Equal("ready", e.GetProcess("order-2")!.CurrentState);
    }

    [Fact]
    public void NotEqualsOperator_ProcessPredicate()
    {
        var (e, log) = SetupInteraction();

        Assert.True(e.Start("manager-1", "order-1").Success);
        Assert.True(e.Start("inspector-1", "company-1").Success);

        // Approve → verified
        Assert.True(e.Act("inspector-1", "company-1", "approve").Success);

        // Submit → ready
        Assert.True(e.Act("manager-1", "order-1", "submit").Success);
        Assert.Equal("ready", e.GetProcess("order-1")!.CurrentState);

        // finalize uses customer_not_checking (state != checking, all)
        // company-1 is in verified (not checking) → predicate true → succeeds
        var r = e.Act("manager-1", "order-1", "finalize");
        Assert.True(r.Success, $"finalize with !=: {r.Message}");
        Assert.Equal("confirmed", e.GetProcess("order-1")!.CurrentState);
    }

    [Fact]
    public void CascadeEvent_EventTriggersAnotherEvent()
    {
        var (e, log) = SetupInteraction();

        // Start all three processes
        Assert.True(e.Start("manager-1", "order-1").Success);
        Assert.True(e.Start("inspector-1", "company-1").Success);
        Assert.True(e.Start("manager-1", "notification-1").Success);

        // Get order to ready state
        Assert.True(e.Act("inspector-1", "company-1", "approve").Success);
        Assert.True(e.Act("manager-1", "order-1", "submit").Success);
        Assert.Equal("ready", e.GetProcess("order-1")!.CurrentState);
        Assert.Equal("pending", e.GetProcess("notification-1")!.CurrentState);

        // Revise → customer_changed → order returns → order_returned → notification triggered
        Assert.True(e.Act("inspector-1", "company-1", "revise").Success);

        // Verify cascade results
        Assert.Equal("checking", e.GetProcess("company-1")!.CurrentState);
        Assert.Equal("preparing", e.GetProcess("order-1")!.CurrentState);
        Assert.Equal("triggered", e.GetProcess("notification-1")!.CurrentState);

        // Verify cascade chain in log
        var acceptedEvents = log.Entries.Where(x => x.EventName != null && x.Result == "accepted").ToList();
        Assert.Equal(2, acceptedEvents.Count);
        Assert.Equal("customer_changed", acceptedEvents[0].EventName);
        Assert.Equal("order_returned", acceptedEvents[1].EventName);

        // Second event's TriggeredBy points to first event's Id (cascade traceability)
        Assert.Equal(acceptedEvents[0].Id, acceptedEvents[1].TriggeredBy);
    }

    [Fact]
    public void SourceRejection_UnauthorizedSourceBlocked()
    {
        var (e, log) = SetupInteraction();

        // order-1 has customer: [company-1] — only company-1 is authorized source
        // company-2 has orders: [order-1] — it CAN send events to order-1
        Assert.True(e.Start("manager-1", "order-1").Success);
        Assert.True(e.Start("inspector-1", "company-1").Success);
        Assert.True(e.Start("inspector-1", "company-2").Success);

        // Get order to ready state via company-1
        Assert.True(e.Act("inspector-1", "company-1", "approve").Success);
        Assert.True(e.Act("manager-1", "order-1", "submit").Success);
        Assert.Equal("ready", e.GetProcess("order-1")!.CurrentState);

        // Approve then revise company-2 → emits customer_changed to order-1
        Assert.True(e.Act("inspector-1", "company-2", "approve").Success);
        Assert.True(e.Act("inspector-1", "company-2", "revise").Success);

        // order-1 should NOT have changed — source company-2 not in customer link
        Assert.Equal("ready", e.GetProcess("order-1")!.CurrentState);

        // Log should have rejected event with source-related reason
        var rejectedEvents = log.Entries
            .Where(x => x.EventName == "customer_changed" && x.Result == "rejected")
            .ToList();
        Assert.Single(rejectedEvents);
        Assert.Contains("не разрешён", rejectedEvents[0].Reason!);
    }

    [Fact]
    public void FullE2E_OrderCompanyScenario()
    {
        var (e, log) = SetupInteraction();

        // Start both processes
        Assert.True(e.Start("manager-1", "order-1").Success);
        Assert.True(e.Start("inspector-1", "company-1").Success);

        // Step 1: submit rejected — customer not verified
        Assert.False(e.Act("manager-1", "order-1", "submit").Success);
        Assert.Equal("preparing", e.GetProcess("order-1")!.CurrentState);

        // Step 2: approve customer → verified
        Assert.True(e.Act("inspector-1", "company-1", "approve").Success);
        Assert.Equal("verified", e.GetProcess("company-1")!.CurrentState);

        // Step 3: submit succeeds → order in ready
        Assert.True(e.Act("manager-1", "order-1", "submit").Success);
        Assert.Equal("ready", e.GetProcess("order-1")!.CurrentState);

        // Step 4: revise customer → event → order returns to preparing
        Assert.True(e.Act("inspector-1", "company-1", "revise").Success);
        Assert.Equal("checking", e.GetProcess("company-1")!.CurrentState);
        Assert.Equal("preparing", e.GetProcess("order-1")!.CurrentState);

        // Step 5: re-approve customer
        Assert.True(e.Act("inspector-1", "company-1", "approve").Success);
        Assert.Equal("verified", e.GetProcess("company-1")!.CurrentState);

        // Step 6: submit again → ready
        Assert.True(e.Act("manager-1", "order-1", "submit").Success);
        Assert.Equal("ready", e.GetProcess("order-1")!.CurrentState);

        // Step 7: confirm order → confirmed (final)
        Assert.True(e.Act("manager-1", "order-1", "confirm").Success);
        Assert.Equal("confirmed", e.GetProcess("order-1")!.CurrentState);

        // Verify log completeness
        var accepted = log.Entries.Where(x => x.Result == "accepted").ToList();
        Assert.True(accepted.Count >= 8);

        // Verify event traceability
        var eventEntries = log.Entries
            .Where(x => x.EventName == "customer_changed" && x.Result == "accepted")
            .ToList();
        Assert.Single(eventEntries);
        Assert.NotNull(eventEntries[0].TriggeredBy);
    }
}
