using DeletionQueue.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.DeletionQueue.Api;

public sealed record SubmissionReviewDecision(Guid CommandId, long Revision, string Snapshot, bool? Submit);

[ApiController, Authorize, Route("DeletionQueue/admin/rule-reviews"), TypeFilter(typeof(QueueApiFilter)), RequestSizeLimit(4096)]
public sealed class SubmissionReviewsController(QueueRuntime runtime, LiveIdentity identity, TargetResolver targets, AutomaticRequests requests) : ControllerBase
{
    [HttpGet]
    public IActionResult List([FromQuery] int skip = 0, [FromQuery] int take = 50)
    {
        var caller = identity.Caller(User, administrator: true);
        if (skip < 0 || take is < 1 or > 100) throw new QueueException("InvalidPagination");
        return Ok(runtime.Read().AutomaticSubmissionReviews.Where(r => r.Status == "pending" && targets.Accessible(caller.Id, r.Target))
            .OrderByDescending(r => r.CreatedAt).ThenBy(r => r.Id).Skip(skip).Take(take)
            .Select(r => new { r.Id, r.Revision, r.RuleId, r.HandlerId, r.CreatedAt, title = r.Target.Title, snapshot = AutomaticSubmissionReviewRules.Snapshot(r) }));
    }

    [HttpPost("{id:guid}")]
    public async Task<IActionResult> Decide(Guid id, SubmissionReviewDecision body, CancellationToken ct)
    {
        var caller = identity.Caller(User, administrator: true); LiveIdentity.RequireSameOrigin(Request);
        if (body.Submit is null) throw new QueueException("SubmissionReviewDecisionRequired");
        return Content(await requests.ReviewAsync(id, caller.Id, body.CommandId, body.Revision, body.Snapshot, body.Submit.Value, ct), "application/json");
    }
}
