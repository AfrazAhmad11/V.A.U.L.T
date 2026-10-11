using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Controllers;

namespace VaultBackend.Deployment;

// Fail closed for new write endpoints. Authorization stays on the controllers;
// SaveChanges guards and restricted-role database constraints enforce zero money.
public sealed class PublicDemoFilter(IConfiguration configuration) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (configuration.GetValue<bool>("Demo:Public") &&
            context.HttpContext.Request.Method is not ("GET" or "HEAD" or "OPTIONS"))
        {
            var action = (ControllerActionDescriptor)context.ActionDescriptor;
            var allowed = (action.ControllerName, action.ActionName) is
                ("Auth", "Login") or ("Auth", "Register") or
                ("Tournaments", "Create" or "Join" or "Update" or "Delete") or
                ("Bracket", "GenerateBracket") or
                ("Match", "ReportScore" or "Confirm" or "Reject") or
                ("Dispute", "FileDispute" or "ResolveDispute");
            if (!allowed)
            {
                context.Result = new ObjectResult(new
                {
                    code = "public_demo_read_only",
                    message = "Public portfolio demo: only authorized free tournament operations are enabled."
                }) { StatusCode = 403 };
                return;
            }
        }
        await next();
    }
}
