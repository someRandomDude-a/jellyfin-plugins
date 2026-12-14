using System.Security.Cryptography;
using System.Text;

namespace DeletionQueue.Core;

// Submission review is not deletion approval, recipient consent or an effect claim.
// Original decisions survive configuration changes and retries in authenticated storage.
public sealed class AutomaticSubmissionReview
{
    public int Version { get; set; } = 1;
    public Guid Id { get; set; } = Guid.NewGuid();
    public long Revision { get; set; } = 1;
    public string RuleId { get; set; } = "";
    public long RuleRevision { get; set; }
    public string HandlerId { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? WorkflowExecutionFingerprint { get; set; }
    public Guid ActorId { get; set; }
    public Guid OwnerId { get; set; }
    public Guid? RequesterId { get; set; }
    public VerifiedTarget Target { get; set; } = null!;
    public DateTimeOffset CreatedAt { get; set; }
    public string Status { get; set; } = "pending";
    public Guid? DecidedBy { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public Guid? ProposalId { get; set; }
}

public static class AutomaticSubmissionReviewRules
{
    public static string Snapshot(AutomaticSubmissionReview review)
    {
        var scope = $"{review.Id:D}|{review.Revision}|{review.RuleId}|{review.RuleRevision}|{review.HandlerId}|{review.ActorId:D}|{review.OwnerId:D}|{review.RequesterId:D}|{review.Target.Fingerprint}";
        var document = review.Version == 1 ? $"automatic-review-v1|{scope}" :
            $"automatic-review-v2|{scope}|{review.WorkflowExecutionFingerprint}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(document)));
    }

    public static AutomaticSubmissionReview Require(QueueState state, Guid id, long revision, string snapshot)
    {
        var review = state.AutomaticSubmissionReviews.SingleOrDefault(r => r.Id == id) ?? throw new QueueException("NotFound");
        if (review.Revision != revision || Snapshot(review) != snapshot) throw new QueueException("SnapshotChanged");
        if (review.Status != "pending") throw new QueueException("SubmissionReviewClosed");
        return review;
    }

    public static void Validate(QueueState state)
    {
        if (state.AutomaticSubmissionReviews is null || state.AutomaticSubmissionReviews.Any(r => r is null) || state.AutomaticSubmissionReviews.Select(r => r.Id).Distinct().Count() != state.AutomaticSubmissionReviews.Count ||
            state.AutomaticSubmissionReviews.Any(r => r.Version is not (1 or 2) ||
                (r.Version == 1 ? r.WorkflowExecutionFingerprint is not null :
                    state.Schema < 4 || r.WorkflowExecutionFingerprint is not { Length: 64 } sha || !sha.All(Uri.IsHexDigit)) ||
                r.Id == Guid.Empty || r.Revision < 1 || r.RuleRevision < 0 ||
                !Workflows.WorkflowGraphRules.Identifier(r.RuleId) || !Workflows.WorkflowGraphRules.Identifier(r.HandlerId) ||
                r.ActorId == Guid.Empty || r.OwnerId == Guid.Empty || r.RequesterId == Guid.Empty || r.Target is null || !r.Target.MappingVerified ||
                r.Target.JellyfinItemId == Guid.Empty || string.IsNullOrWhiteSpace(r.Target.Fingerprint) ||
                r.Status is not ("pending" or "submitted" or "declined" or "superseded")))
            throw new QueueException("InvalidSubmissionReview");
        foreach (var r in state.AutomaticSubmissionReviews)
            if ((r.Status is "submitted" or "declined") && (r.DecidedBy is null || r.DecidedBy == Guid.Empty || r.DecidedAt is null) ||
                (r.Status == "submitted" ? r.ProposalId is null || !state.Proposals.Any(p => p.Id == r.ProposalId) : r.ProposalId is not null) ||
                (r.Status is "pending" or "superseded") && (r.DecidedAt is not null || r.DecidedBy is not null)) throw new QueueException("InvalidSubmissionReview");
    }
}
