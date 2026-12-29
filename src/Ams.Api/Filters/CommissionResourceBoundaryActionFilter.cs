using Ams.Api.Security;
using Ams.Application.Abstractions.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Ams.Api.Filters;

public sealed class CommissionResourceBoundaryActionFilter(ICommissionFinanceRepository repository) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var controller = (context.ActionDescriptor as ControllerActionDescriptor)?.ControllerName;
        if (controller is null || !controller.StartsWith("Commission", StringComparison.Ordinal) || controller == "CommissionAccounting")
        {
            await next();
            return;
        }
        var tenantId = AuthenticatedRequestContext.GetTenantId(context.HttpContext.User);
        if (context.HttpContext.User.Identity?.IsAuthenticated != true || tenantId is null || tenantId == Guid.Empty)
        {
            context.Result = new UnauthorizedResult();
            return;
        }
        var kind = RootKind(controller, context.HttpContext.Request.Path.Value ?? string.Empty);
        if (context.ActionArguments.TryGetValue("id", out var root) && root is Guid id && kind is not null
            && !await CheckAsync(kind, id, tenantId.Value, context)) return;

        foreach (var pair in context.ActionArguments)
        {
            if (pair.Value is Guid argumentId && References.TryGetValue(pair.Key, out var argumentKind)
                && !await CheckAsync(argumentKind, argumentId, tenantId.Value, context)) return;
            if (pair.Value is null) continue;
            foreach (var actorName in new[] { "CreatedByUserId", "ModifiedByUserId", "ApprovedByUserId", "ResolvedByUserId", "ProcessedByUserId" })
            {
                var actor = pair.Value.GetType().GetProperty(actorName);
                if (actor?.CanWrite == true && actor.PropertyType == typeof(Guid?))
                    actor.SetValue(pair.Value, AuthenticatedRequestContext.GetUserId(context.HttpContext.User));
            }
            foreach (var property in pair.Value.GetType().GetProperties().Where(p => p.CanRead && p.GetIndexParameters().Length == 0))
            {
                if (property.GetValue(pair.Value) is not Guid referenceId || referenceId == Guid.Empty) continue;
                if (References.TryGetValue(property.Name, out var referenceKind)
                    && !await CheckAsync(referenceKind, referenceId, tenantId.Value, context)) return;
            }
            var sourceType = pair.Value.GetType().GetProperty("SourceEntityName")?.GetValue(pair.Value) as string;
            if (pair.Value.GetType().GetProperty("SourceEntityId")?.GetValue(pair.Value) is Guid sourceId)
            {
                var sourceKind = sourceType?.Split('.').Last() switch
                {
                    "Policy" or "BoundPolicy" => "Policy", "Invoice" => "Invoice", "Payment" => "Payment",
                    "PolicyEndorsement" => "PolicyEndorsement", "PolicyTransaction" => "PolicyTransaction",
                    "Agreement" => "Agreement", "CommissionLedger" => "Ledger", "CommissionPayable" => "Payable",
                    _ => null
                };
                if (sourceKind is null || sourceId == Guid.Empty)
                {
                    context.Result = new BadRequestObjectResult("Select a supported persisted commission source and its ID.");
                    return;
                }
                if (!await CheckAsync(sourceKind, sourceId, tenantId.Value, context)) return;
            }
        }
        await next();
    }

    private async Task<bool> CheckAsync(string kind, Guid id, Guid tenantId, ActionExecutingContext context)
    {
        if (id == Guid.Empty || await repository.GetResourceTenantAsync(kind, id, context.HttpContext.RequestAborted) != tenantId)
        {
            context.Result = new NotFoundResult();
            return false;
        }
        return true;
    }

    private static string? RootKind(string controller, string path) => controller switch
    {
        "Commissions" => path.Contains("/payees/", StringComparison.OrdinalIgnoreCase) ? "Payee"
            : path.Contains("/transactions/", StringComparison.OrdinalIgnoreCase) ? "Transaction"
            : path.Contains("/ledger/", StringComparison.OrdinalIgnoreCase) ? "Ledger" : "Payout",
        "CommissionPlans" => "Plan", "CommissionPlanVersions" => "PlanVersion",
        "CommissionSplitRules" => "SplitRule", "CommissionCalculations" => "Calculation",
        "CommissionAccruals" => "Accrual", "CommissionClawbacks" => "Clawback",
        "CommissionPayoutBatches" => "PayoutBatch", "CommissionPayoutStatements" => "Statement",
        "CommissionDisputes" => "Dispute", "CommissionExceptions" => "Exception",
        "CommissionForecasts" => "Forecast", "CommissionPlannerScenarios" => "Scenario", _ => null
    };

    private static readonly Dictionary<string, string> References = new(StringComparer.OrdinalIgnoreCase)
    {
        ["PayeeId"] = "Payee", ["CommissionPlanId"] = "Plan", ["TransactionId"] = "Transaction",
        ["OriginalTransactionId"] = "Transaction", ["PayoutId"] = "Payout", ["PayoutBatchId"] = "PayoutBatch",
        ["StatementId"] = "Statement", ["AccrualEntryId"] = "Accrual", ["ClawbackId"] = "Clawback",
        ["LedgerId"] = "Ledger", ["CommissionId"] = "Ledger",
        ["DisputeId"] = "Dispute", ["ExceptionId"] = "Exception", ["SplitRuleId"] = "SplitRule",
        ["PolicyId"] = "Policy", ["InvoiceId"] = "Invoice", ["PaymentId"] = "Payment",
        ["EndorsementId"] = "PolicyEndorsement", ["PolicyTransactionId"] = "PolicyTransaction", ["AccountId"] = "Account",
        ["JournalEntryId"] = "Journal", ["GLAccountId"] = "GLAccount"
    };
}
