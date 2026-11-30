using System.Collections.Generic;

/// <summary>구조가 필요한 직원을 펼침 목록으로 표시한다.</summary>
public class DownedEmployeeAlertEvaluator : IAlertEvaluator
{
    public bool Enabled => true;

    public AlertReport Evaluate()
    {
        var employees = Collect();
        if (employees.Count == 0) return AlertReport.Inactive;

        return new AlertReport
        {
            active = true,
            severity = AlertSeverity.Critical,
            label = $"쓰러진 직원 — {employees.Count}명",
            culprits = employees,
            key = "downed_employees",
            details = BuildRows
        };
    }

    private static List<Employee> Collect()
    {
        var result = new List<Employee>();
        var manager = EmployeeManager.instance;
        if (manager != null)
            foreach (var employee in manager.AllEmployees)
                if (employee != null && employee.State == EmployeeState.Downed) result.Add(employee);
        return result;
    }

    private static List<AlertDetailRow> BuildRows()
    {
        var rows = new List<AlertDetailRow>();
        foreach (var employee in Collect())
            rows.Add(new AlertDetailRow { label = employee.DisplayName, onClick = () => FocusEmployee(employee) });
        return rows;
    }

    internal static void FocusEmployee(Employee employee)
    {
        if (employee == null || employee.State != EmployeeState.Downed) return;
        CameraController.Instance?.FocusOn(employee.transform.position);
        InteractionManager.instance?.SelectEmployee(employee);
    }
}
