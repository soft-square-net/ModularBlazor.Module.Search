using System.Text.Json;
using soft.square.net.ModularBlazor.Abstractions.Shell;
using soft.square.net.WebApi.Modules.Search.Client;

namespace soft.square.net.Module.Search.Placement;

/// <summary>
/// The placement patch of the "Related" panel: related posts as a <c>related-links</c> block inserted into the design of
/// the open post, through the studio's handle (<see cref="IStudioHandle.ApplyLayoutAsync"/>). The studio applies it as one
/// Undo step, and refuses it (with a reason the panel shows) when the user may not arrange the post or the studio does
/// not know the operation. The block says which posts to link to; the studio's template renders them in each view.
/// </summary>
public static class RelatedPlacement
{
    /// <summary>The block template of the part (the studio's template catalog names it).</summary>
    public const string Template = "related-links";

    /// <summary>The most posts one block links to.</summary>
    public const int MaxLinks = 8;

    /// <summary>The new part: <c>{ "template": "related-links", "data": { "items": [ { publicId, postId, title, permalink, culture } ] } }</c>.</summary>
    public static JsonElement Part(IEnumerable<SearchHit> posts) => JsonSerializer.SerializeToElement(new
    {
        template = Template,
        data = new
        {
            items = posts.Take(MaxLinks).Select(p => new
            {
                publicId = p.PublicId,
                postId = p.PostId,
                culture = p.Culture,
                title = string.Concat(p.Title.Select(r => r.Text)),
                permalink = p.Permalink
            })
        }
    });

    /// <summary>The operation: the block into the container, at the end of it.</summary>
    public static StudioLayoutOp Operation(string container, IEnumerable<SearchHit> posts) =>
        StudioLayoutOp.Insert(container, null, Part(posts));

    /// <summary>Places the block in the studio's current view, as one Undo step; never throws for a refusal.</summary>
    public static Task<StudioLayoutResult> PlaceAsync(IStudioHandle studio, string container, IEnumerable<SearchHit> posts, string label,
        CancellationToken ct = default) =>
        studio.ApplyLayoutAsync(studio.View, [Operation(container, posts)],
            new StudioLayoutOptions { Label = label, Source = "Module.Search" }, ct);
}
