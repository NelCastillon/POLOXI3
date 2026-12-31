using Ams.Application.Abstractions.Persistence;
using Ams.Application.Features.Communications;
using Dapper;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Ams.Api.Security;

[AttributeUsage(AttributeTargets.Class)]
public sealed class CommunicationScopeAttribute : ActionFilterAttribute
{
    public override async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var http = context.HttpContext;
        var args = context.ActionArguments;
        if (AuthenticatedRequestContext.GetTenantId(http.User) is not Guid tenant || tenant == Guid.Empty ||
            AuthenticatedRequestContext.GetUserId(http.User) is not Guid actor || actor == Guid.Empty ||
            args.TryGetValue("tenantId", out var requested) && !tenant.Equals(requested) ||
            args.TryGetValue("recipientUserId", out var recipient) && !actor.Equals(recipient))
        {
            context.Result = new ForbidResult();
            return;
        }
        args.TryGetValue("request", out var request);
        if (request is CreateCommTemplateRequest template && template.TenantId != tenant ||
            request is CreateNotificationRequest notification && notification.TenantId != tenant ||
            request is SendMessageRequest message && message.TenantId != tenant)
        {
            context.Result = new ForbidResult();
            return;
        }
        var ct = http.RequestAborted;
        using var db = await http.RequestServices.GetRequiredService<ISqlConnectionFactory>().CreateOpenConnectionAsync(ct);
        var name = await db.QuerySingleOrDefaultAsync<string>(new CommandDefinition("SELECT COALESCE(NULLIF(TRIM(DisplayName),''),NULLIF(TRIM(FullName),''),UserName) FROM IAM.[User] WHERE TenantId=@tenant AND UserId=@actor AND IsActive=1 AND IsDeleted=0", new { tenant, actor }, cancellationToken: ct));
        if (string.IsNullOrWhiteSpace(name)) { context.Result = new ForbidResult(); return; }
        if (args.TryGetValue("id", out var key) && key is Guid id)
        {
            var sql = context.RouteData.Values["controller"]?.ToString() switch
            {
                "Messages" => "SELECT CAST(OptedOut AS int) FROM Comms.MessageThread WHERE ThreadId=@id AND TenantId=@tenant AND IsDeleted=0",
                "CommTemplates" => "SELECT 0 FROM Comms.Template WHERE TemplateId=@id AND TenantId=@tenant AND IsDeleted=0",
                "Notifications" => "SELECT 0 FROM Core.Notification WHERE NotificationId=@id AND TenantId=@tenant AND IsDeleted=0",
                _ => throw new InvalidOperationException("Unknown communication resource.")
            };
            var state = await db.QuerySingleOrDefaultAsync<int?>(new CommandDefinition(sql, new { id, tenant }, cancellationToken: ct));
            if (state is null) { context.Result = new NotFoundResult(); return; }
            if (request is ReplyMessageRequest reply)
            {
                if (state != 0 && reply.Channel != "Internal Note") { context.Result = new ForbidResult(); return; }
                args["request"] = reply with { SenderName = name };
            }
        }
        if (request is SendMessageRequest send)
        {
            if (!Guid.TryParse(send.AccountId, out var accountId)) { context.Result = new BadRequestObjectResult("Select an account."); return; }
            var account = await db.QuerySingleOrDefaultAsync<string>(new CommandDefinition("SELECT AccountName FROM Client.Account WHERE TenantId=@tenant AND AccountId=@accountId AND IsDeleted=0", new { tenant, accountId }, cancellationToken: ct));
            if (account is null) { context.Result = new NotFoundResult(); return; }
            args["request"] = send with { AccountName = account, AssignedTo = name };
        }
        if (request is CreateNotificationRequest create)
        {
            if (await db.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM IAM.[User] WHERE TenantId=@tenant AND UserId=@RecipientUserId AND IsActive=1 AND IsDeleted=0", new { tenant, create.RecipientUserId }, cancellationToken: ct)) == 0)
            { context.Result = new BadRequestObjectResult("Select an active recipient."); return; }
            create.CreatedByUserId = actor;
        }
        await next();
    }
}