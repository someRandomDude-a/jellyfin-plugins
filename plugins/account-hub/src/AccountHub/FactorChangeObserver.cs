using AccountHub.Core;
using AccountHub.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace AccountHub;

// Security owns factor changes. Its alert webhook has no complete enabled/disabled
// event, so compare native status around signed-in factor mutations only.
public sealed class FactorChangeObserver(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var request = context.Request;
        if (request.Method is not ("POST" or "PUT" or "DELETE" or "PATCH") ||
            !MayChangeFactor(request.Path.Value) ||
            !request.Headers.ContainsKey("Authorization"))
        {
            await next(context);
            return;
        }
        var ct = context.RequestAborted;
        var services = context.RequestServices;
        CallerSession? caller = null;
        bool? before = null;
        try
        {
            var mail = services.GetRequiredService<SecurityMail>();
            if (await mail.Available(ct))
            {
                caller = await services.GetRequiredService<HubHost>().RequireCallerAsync(context, false, ct);
                if ((await services.GetRequiredService<HubStore>().MailAsync(caller.UserId, ct)).Verified != null)
                    before = await mail.Status(caller, services.GetRequiredService<SecurityClient>(), ct);
            }
        }
        catch { /* Optional mail must never prevent native verification. */ }
        await next(context);
        if (caller == null || before == null || context.Response.StatusCode is < 200 or >= 300) return;
        try
        {
            var mail = services.GetRequiredService<SecurityMail>();
            var after = await mail.Status(caller, services.GetRequiredService<SecurityClient>(), ct);
            if (after.HasValue && after != before)
                await mail.Observe(caller.UserId, after.Value, ct, before);
        }
        catch { /* The native change is already committed. Do not replay it. */ }
    }

    private static bool MayChangeFactor(string? path)
    {
        const string prefix = "/TwoFactorAuth/";
        var index = path?.IndexOf(prefix, StringComparison.OrdinalIgnoreCase) ?? -1;
        if (index < 0) return false;
        var section = path![(index + prefix.Length)..].Split('/', 2)[0];
        return section.ToLowerInvariant() is "setup" or "totp" or "passkey" or "passkeys"
            or "emailotp" or "email" or "recoverycodes" or "disable";
    }
}
