using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;

namespace AccountHub;

// Fail closed if native routing resolves the reviewed action through an
// unrecognized path. The filter does not grant authorization or replace the action.
internal sealed class NativeUserCreationFilter : IActionFilter
{
    public void OnActionExecuting(ActionExecutingContext context)
    {
        if (context.ActionDescriptor is ControllerActionDescriptor action
            && action.ControllerTypeInfo.FullName == "Jellyfin.Api.Controllers.UserController"
            && action.MethodInfo.Name == "CreateUserByName")
        {
            context.HttpContext.RequestAborted.ThrowIfCancellationRequested();
            if (!context.HttpContext.Items.ContainsKey(NativeUserCreationMiddleware.Admission))
                context.Result = new ObjectResult(new { error = new { code = "user_creation_unavailable", message = "User creation is unavailable on this route." } })
                    { StatusCode = StatusCodes.Status503ServiceUnavailable };
        }
    }

    public void OnActionExecuted(ActionExecutedContext context) { }
}
