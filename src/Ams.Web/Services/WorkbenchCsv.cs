using System.Globalization;
using System.Text;
using Microsoft.JSInterop;

namespace Ams.Web.Services;

internal static class WorkbenchCsv
{
    public static async Task DownloadAsync(IJSRuntime js, string fileName, string header, IEnumerable<string?[]> rows, Action<string> onError)
    {
        try
        {
            var csv = new StringBuilder(header).Append("\r\n");
            foreach (var row in rows)
            {
                csv.AppendJoin(',', row.Select(EncodeCell)).Append("\r\n");
            }

            await js.InvokeVoidAsync("amsDownloadFile", Convert.ToBase64String(Encoding.UTF8.GetBytes(csv.ToString())), fileName, "text/csv;charset=utf-8");
        }
        catch (Exception ex)
        {
            onError($"Export failed: {ex.Message}");
        }
    }

    internal static string EncodeCell(string? value)
    {
        value ??= string.Empty;
        var text = value.TrimStart();
        if (value.StartsWith('\t') || value.StartsWith('\r') || value.StartsWith('\n') ||
            (text.Length > 0 && text[0] is '=' or '+' or '-' or '@'))
        {
            value = "'" + value;
        }

        return $"\"{value.Replace("\"", "\"\"")}\"";
    }

    public static string? Amount(decimal? amount) => amount?.ToString(CultureInfo.InvariantCulture);
}
