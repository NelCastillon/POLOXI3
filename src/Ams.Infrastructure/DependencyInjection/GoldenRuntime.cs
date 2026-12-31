using Ams.Infrastructure.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Ams.Infrastructure.DependencyInjection;

public static class GoldenRuntime
{
    public const string EnvironmentName = "GoldenWork";
    public const string Connection = @"Server=localhost\SQLEXPRESS;Database=AmsPoloxi_Golden_Work;Integrated Security=True;TrustServerCertificate=True;Application Name=GoldenWork";
    private const string Api = "https://localhost:17451";

    public static async Task<bool> ConfigureAsync(WebApplicationBuilder builder, bool api)
    {
        var config = builder.Configuration;
        var database = new SqlConnectionStringBuilder(config.GetConnectionString("DefaultConnection") ?? "").InitialCatalog;
        if (builder.Environment.EnvironmentName != EnvironmentName)
        {
            RejectProtected(database);
            return false;
        }
        if (config.GetConnectionString("DefaultConnection") != Connection || !DatabaseMigrator.GoldenCompatible)
            throw new InvalidOperationException("GoldenWork requires the pinned working connection and reviewed migration version.");
        config.Sources.Clear();
        config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = Connection,
            ["Api:BaseUrl"] = Api + "/",
            ["DocumentIntake:Telemetry:OtlpEndpoint"] = "",
            ["Logging:LogLevel:Default"] = "Warning"
        });
        builder.WebHost.UseUrls(api ? Api : "https://localhost:17452");
        if (!api) builder.WebHost.UseStaticWebAssets();
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("GoldenWork requires Windows user-scoped key protection.");
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(root))
            throw new InvalidOperationException("GoldenWork requires a persistent Windows user profile.");
        var host = api ? "Api" : "Web";
        builder.Services.AddDataProtection()
            .SetApplicationName($"Ams.GoldenWork.{host}")
            .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(root, "AgencyBinder", "GoldenWork", host, "Keys")))
            .ProtectKeysWithDpapi();
        await using var cn = new SqlConnection(Connection);
        await cn.OpenAsync();
        await using var check = new SqlCommand("""
            IF DB_NAME() <> 'AmsPoloxi_Golden_Work' OR EXISTS(SELECT 1 FROM dbo._Migrations)
              OR OBJECT_ID('Finance.JournalControl','V') IS NULL OR OBJECT_ID('Accounting.PostEndorsement','P') IS NULL
              OR (SELECT COUNT(*) FROM sys.triggers WHERE name IN ('TR_LedgerProjection_GL','TR_PeriodOwner_GL','TR_BankReconciliation_GL') AND is_disabled=0)<>3
              OR (SELECT COUNT(*) FROM Submissions.BoundPolicy WHERE PolicyNumber IN ('GOLDEN-001','GOLDEN-002'))<>2
              OR EXISTS(SELECT 1 FROM IAM.[User] WHERE Email LIKE '%@example.invalid'
                        AND (IsActive=1 OR IsLocked=0 OR IsLockedOut=0 OR PasswordHash IS NOT NULL OR PasswordSalt IS NOT NULL))
              THROW 53101,'Golden working schema or fixture mismatch.',1;
            """, cn);
        await check.ExecuteNonQueryAsync();
        return true;
    }

    public static void RejectProtected(string database)
    {
        if (database.Trim().StartsWith("AmsPoloxi_Golden", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Golden databases cannot run normal hosts or migrations.");
    }

    public static void RestrictApi(WebApplication app) => app.Use(async (context, next) =>
    {
        var request = context.Request;
        var path = request.Path.Value?.ToLowerInvariant();
        if (HttpMethods.IsPost(request.Method) && path is "/api/auth/organization" or "/api/auth/validate" ||
            HttpMethods.IsGet(request.Method) && path is "/api/finance/journalentries" or "/api/finance/journal-entry-lines")
            await next();
        else context.Response.StatusCode = StatusCodes.Status403Forbidden;
    });
}
