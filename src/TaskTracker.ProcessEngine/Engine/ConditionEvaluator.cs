using System.Globalization;
using TaskTracker.ProcessEngine.Models;
using TaskTracker.ProcessEngine.Runtime;

namespace TaskTracker.ProcessEngine.Engine;

/// <summary>
/// Вычисление предикатов и условий переходов в ДНФ
/// </summary>
public class ConditionEvaluator
{
    private readonly ClassRegistry _classes;

    /// <summary>
    /// Стратегии агрегации предикатов по связанным процессам (расширяемый словарь)
    /// </summary>
    private static readonly Dictionary<string, Func<IEnumerable<string>, Func<string, bool>, bool>> AggregateStrategies = new()
    {
        ["all"] = (ids, check) => ids.All(check),
        ["any"] = (ids, check) => ids.Any(check),
    };

    public ConditionEvaluator(ClassRegistry classes) => _classes = classes;

    /// <summary>
    /// Вычислить значение одного предиката для объекта заданного класса
    /// </summary>
    public bool EvaluatePredicate(PredicateDefinition pred, string classId, Dictionary<string, object?> values)
    {
        if (pred.Class != null) return _classes.IsOfClass(classId, pred.Class);

        object? v = null;
        if (pred.Parameter != null) values.TryGetValue(pred.Parameter, out v);

        if (pred.Operator == "filled") return v != null;
        if (v == null) return false;

        if (pred.Operator == "in_range")
        {
            var def = _classes.GetEffectiveParameters(classId).FirstOrDefault(p => p.Id == pred.Parameter);
            if (def == null || !TryDecimal(v, out var d)) return false;
            if (def.Min.HasValue && d < def.Min.Value) return false;
            if (def.Max.HasValue && d > def.Max.Value) return false;
            return true;
        }

        if (v is string s && pred.Operator is "=" or "!=")
        {
            var rhs = Convert.ToString(pred.Value, CultureInfo.InvariantCulture);
            return pred.Operator == "=" ? s == rhs : s != rhs;
        }

        if (!TryDecimal(v, out var l) || !TryDecimal(pred.Value, out var r)) return false;
        return pred.Operator switch
        {
            "=" => l == r,
            "!=" => l != r,
            "<" => l < r,
            "<=" => l <= r,
            ">" => l > r,
            ">=" => l >= r,
            _ => false
        };
    }

    /// <summary>
    /// Вычислить предикат по состоянию/последнему действию связанного процесса (all/any)
    /// </summary>
    public bool EvaluateProcessPredicate(PredicateDefinition pred,
        Dictionary<string, List<string>>? links, Func<string, ProcessInstance?> getProcess)
    {
        if (pred.Process == null) return false;
        if (links == null || !links.TryGetValue(pred.Process, out var linkedIds) || linkedIds.Count == 0)
            return false;

        bool Check(string objId)
        {
            var proc = getProcess(objId);
            if (proc == null) return false;

            string? fieldValue = pred.Field switch
            {
                "state" => proc.CurrentState,
                "last_action" => proc.LastAction,
                _ => null
            };

            if (fieldValue == null) return false;

            var expected = Convert.ToString(pred.Value, CultureInfo.InvariantCulture);
            return pred.Operator switch
            {
                "=" => fieldValue == expected,
                "!=" => fieldValue != expected,
                _ => false
            };
        }

        var strategyKey = pred.Aggregate ?? "all";
        if (!AggregateStrategies.TryGetValue(strategyKey, out var strategy))
            throw new InvalidOperationException($"Неизвестный агрегатор '{strategyKey}'");
        return strategy(linkedIds, Check);
    }

    public bool EvaluateLinkedParameterPredicate(PredicateDefinition pred,
        Dictionary<string, List<string>>? links,
        Func<string, ObjectDefinition?> getObject)
    {
        if (pred.Process == null || pred.Parameter == null) return false;
        if (links == null || !links.TryGetValue(pred.Process, out var linkedIds) || linkedIds.Count == 0)
            return false;

        bool Check(string objId)
        {
            var linkedObj = getObject(objId);
            if (linkedObj == null) return false;
            var values = linkedObj.Values ?? new Dictionary<string, object?>();
            values.TryGetValue(pred.Parameter, out var v);

            if (pred.Operator == "filled") return v != null;
            if (v == null) return false;

            if (pred.Operator == "in_range")
            {
                var paramDef = _classes.GetEffectiveParameters(linkedObj.Class)
                    .FirstOrDefault(p => p.Id == pred.Parameter);
                if (paramDef == null || !TryDecimal(v, out var d)) return false;
                if (paramDef.Min.HasValue && d < paramDef.Min.Value) return false;
                if (paramDef.Max.HasValue && d > paramDef.Max.Value) return false;
                return true;
            }

            if (v is string s && pred.Operator is "=" or "!=")
            {
                var rhs = Convert.ToString(pred.Value, CultureInfo.InvariantCulture);
                return pred.Operator == "=" ? s == rhs : s != rhs;
            }

            if (!TryDecimal(v, out var left) || !TryDecimal(pred.Value, out var right)) return false;
            return pred.Operator switch
            {
                "=" => left == right,
                "!=" => left != right,
                "<" => left < right,
                "<=" => left <= right,
                ">" => left > right,
                ">=" => left >= right,
                _ => false
            };
        }

        var strategyKey = pred.Aggregate ?? "all";
        if (!AggregateStrategies.TryGetValue(strategyKey, out var strategy))
            throw new InvalidOperationException($"Неизвестный агрегатор '{strategyKey}'");
        return strategy(linkedIds, Check);
    }

    /// <summary>
    /// Вычислить условие в ДНФ (внешний список = ИЛИ, внутренний = И, "not" отрицает предикат)
    /// </summary>
    public bool EvaluateCondition(List<List<string>>? condition,
        Dictionary<string, PredicateDefinition> predicateMap, string classId, Dictionary<string, object?> values)
    {
        return EvaluateCondition(condition, predicateMap, classId, values, null, null);
    }

    /// <summary>
    /// Вычислить условие в ДНФ с поддержкой предикатов по связанным процессам
    /// </summary>
    public bool EvaluateCondition(List<List<string>>? condition,
        Dictionary<string, PredicateDefinition> predicateMap, string classId, Dictionary<string, object?> values,
        Dictionary<string, List<string>>? links, Func<string, ProcessInstance?>? getProcess,
        Func<string, ObjectDefinition?>? getObject = null)
    {
        if (condition == null || condition.Count == 0) return true;
        foreach (var conj in condition)
        {
            bool all = true;
            foreach (var raw in conj)
            {
                var term = raw.Trim();
                bool negate = term.StartsWith("not ");
                var id = negate ? term[4..].Trim() : term;
                if (!predicateMap.TryGetValue(id, out var pred))
                    throw new InvalidOperationException($"Предикат '{id}' не определён в шаблоне");

                bool result;
                if (pred.Process != null && pred.Parameter != null && getObject != null)
                    result = EvaluateLinkedParameterPredicate(pred, links, getObject);
                else if (pred.Process != null && getProcess != null)
                    result = EvaluateProcessPredicate(pred, links, getProcess);
                else
                    result = EvaluatePredicate(pred, classId, values);

                if (result == negate) { all = false; break; }
            }
            if (all) return true;
        }
        return false;
    }

    internal static bool TryDecimal(object? v, out decimal d)
    {
        switch (v)
        {
            case int or long or short or byte or float or double or decimal:
                d = Convert.ToDecimal(v, CultureInfo.InvariantCulture); return true;
            case string s:
                return decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out d);
            default: d = 0; return false;
        }
    }
}
