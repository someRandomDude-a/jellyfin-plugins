using DeletionQueue.Core;
using DeletionQueue.Core.Workflows;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.DeletionQueue.Api;

public sealed record SavePresentation(MediaPresentationSettings Settings, bool ConfirmChanges);
public sealed record SaveHandlerArtwork(long Revision, HandlerArtworkSettings? Artwork, bool ConfirmChanges);
public sealed record SaveArtworkPreset(ArtworkPreset? Previous, ArtworkPreset? Preset, bool ConfirmChanges);
public sealed record PreviewOverlay(OverlayTemplate Template, bool Portrait, string SampleDate);
public sealed record PresetDocument(int Version, string Format, ArtworkPreset[]? ArtworkPresets, CollectionPreset[]? CollectionPresets);
[ApiController, Authorize, Route("DeletionQueue/admin/presentation"), TypeFilter(typeof(QueueApiFilter), Arguments = new object[] { 262144 }), RequestSizeLimit(262144)]
public sealed class MediaPresentationController(QueueRuntime runtime, LiveIdentity identity,
    MediaPresentationService service, ArtworkRenderer renderer) : ControllerBase
{
    [HttpGet] public IActionResult Get([FromQuery] bool includeCatalog = true) {
        _ = identity.Caller(User, administrator: true);
        var state = runtime.Read();
        var presentation = state.Presentation;
        if (!includeCatalog) return Ok(new { presentation.Settings, service.Status });
        var collections = service.CollectionChoices();
        return Ok(new { presentation.Settings, service.Status,
            Collections = collections.Items, CollectionsTruncated = collections.Truncated,
            Handlers = (state.RequestWorkflows ?? WorkflowPresets.FromPolicy(state.Policy)).Handlers.Select(h => new { h.Id, h.Name }),
            Artwork = presentation.Artwork.Values.GroupBy(r => r.Status).ToDictionary(g => g.Key, g => g.Count()),
            ManagedCollectionId = presentation.CreatedCollectionId });
    }
    [HttpPut] public async Task<IActionResult> Save(SavePresentation body, CancellationToken ct) {
        _ = identity.Caller(User, administrator: true);
        LiveIdentity.RequireSameOrigin(Request);
        if ((body.Settings.CollectionEnabled || body.Settings.OverlaysEnabled || body.Settings.ArtworkPresets is not null ||
            body.Settings.CollectionPresets is not null) && !body.ConfirmChanges) throw new QueueException("ConfirmationRequired");
        return Ok(await service.SaveAsync(body.Settings, () => { _ = identity.Caller(User, administrator: true); }, ct));
    }
    [HttpPost("import")]
    public IActionResult Import(ImportWorkflow body)
    {
        _ = identity.Caller(User, administrator: true);
        LiveIdentity.RequireSameOrigin(Request);
        var document = WorkflowDocuments.Decode<PresetDocument>(WorkflowDocuments.Read(body.Document));
        if (document is not { Version: 1, Format: "deletion-requests-presets" } ||
            document.ArtworkPresets is not { Length: > 0 } && document.CollectionPresets is not { Length: > 0 })
            throw new QueueException("InvalidWorkflowDocument");
        new MediaPresentationSettings { ArtworkPresets = document.ArtworkPresets, CollectionPresets = document.CollectionPresets }.Validate();
        return Ok(document);
    }
    [HttpPut("artwork-presets/{id}")]
    public async Task<IActionResult> SavePreset(string id, SaveArtworkPreset body, CancellationToken ct)
    {
        _ = identity.Caller(User, administrator: true);
        LiveIdentity.RequireSameOrigin(Request);
        if (!body.ConfirmChanges) throw new QueueException("ConfirmationRequired");
        return Ok(await service.SavePresetAsync(id, body.Previous, body.Preset, () =>
        {
            _ = identity.Caller(User, administrator: true);
        }, ct));
    }
    [HttpPut("handlers/{handlerId}")]
    public IActionResult SaveArtwork(string handlerId, SaveHandlerArtwork body) {
        _ = identity.Caller(User, administrator: true);
        LiveIdentity.RequireSameOrigin(Request);
        if (!body.ConfirmChanges) throw new QueueException("ConfirmationRequired");
        return Ok(service.SaveHandlerArtwork(handlerId, body.Revision, body.Artwork, () => { _ = identity.Caller(User, administrator: true); }));
    }
    [HttpPost("preview")] public IActionResult Preview(PreviewOverlay body) {
        _ = identity.Caller(User, administrator: true); body.Template.Validate();
        if (!DateTimeOffset.TryParseExact(body.SampleDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var date)) throw new QueueException("InvalidDate");
        Response.Headers.CacheControl = "no-store";
        return File(renderer.Preview(body.Template, body.Portrait, body.Template.Format(date, false), date), "image/png");
    }
    [HttpPost("sync")] public async Task<IActionResult> Sync(CancellationToken ct) {
        _ = identity.Caller(User, administrator: true); LiveIdentity.RequireSameOrigin(Request);
        await service.SyncAsync(ct, authorize: () => { _ = identity.Caller(User, administrator: true); });
        return NoContent();
    }
}
