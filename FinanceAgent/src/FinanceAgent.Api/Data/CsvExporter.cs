using System.Collections;
using System.Globalization;
using System.Text;

namespace FinanceAgent.Api.Data;

/// <summary>Writes each sample table to a CSV file, to open in Excel or load somewhere else.</summary>
public static class CsvExporter
{
    public static void Export(AppDbContext db, string folder)
    {
        Directory.CreateDirectory(folder);
        Write(folder, "company", db.Company.ToList());
        Write(folder, "users", db.Users.ToList());
        Write(folder, "customers", db.Customers.ToList());
        Write(folder, "vendors", db.Vendors.ToList());
        Write(folder, "projects", db.Projects.ToList());
        Write(folder, "invoices", db.Invoices.ToList());
        Write(folder, "bills", db.Bills.ToList());
        Write(folder, "job_costs", db.JobCosts.ToList());
        Write(folder, "overhead_expenses", db.OverheadExpenses.ToList());
        Write(folder, "cash_transfers", db.CashTransfers.ToList());
        Write(folder, "opportunities", db.Opportunities.ToList());
    }

    private static void Write<T>(string folder, string name, List<T> rows)
    {
        // Simple columns only; navigation properties are skipped.
        var props = typeof(T).GetProperties().Where(p =>
            p.PropertyType.IsValueType || p.PropertyType == typeof(string)).ToArray();
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(',', props.Select(p => p.Name)));
        foreach (var row in rows)
            sb.AppendLine(string.Join(',', props.Select(p => Cell(p.GetValue(row)))));
        File.WriteAllText(Path.Combine(folder, name + ".csv"), sb.ToString(), new UTF8Encoding(true));
    }

    private static string Cell(object? value)
    {
        var s = value switch
        {
            null => "",
            DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? "",
        };
        // Quote, and stop spreadsheet apps treating text as a formula.
        if (s.Length > 0 && "=+-@".Contains(s[0]) && value is string) s = "'" + s;
        return s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }
}
