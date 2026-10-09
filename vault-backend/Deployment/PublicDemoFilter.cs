using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Controllers;

namespace VaultBackend.Deployment;

// Fail closed for new write endpoints too. Match integrity is owned by another PR.
public sealed class PublicDemoFilter(IConfiguration configuration) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (configuration.GetValue<bool>("Demo:Public") &&
            context.HttpContext.Request.Method is not ("GET" or "HEAD" or "OPTIONS"))
        {
            var action = (ControllerActionDescriptor)context.ActionDescriptor;
            var allowed = (action.ControllerName, action.ActionName) is
                ("Auth", "Login") or ("Auth", "Register") or ("Tournaments", "Join");
            if (!allowed)
            {
                context.Result = new ObjectResult(new
                {
                    code = "public_demo_read_only",
                    message = "Public portfolio demo: payments and competition administration are disabled."
                }) { StatusCode = 403 };
                return;
            }
        }
        await next();
    }
}
