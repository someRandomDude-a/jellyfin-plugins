using System.Text.Json;

namespace DeletionQueue.Infrastructure;

/// <summary>Read-only verification of Seerr 3.5.1's effective file-removal route.</summary>
public static class SeerrRouting
{
    public static bool Matches(JsonElement settings, int savedServiceId, bool is4K)
    {
        if (savedServiceId < 0 || settings.ValueKind != JsonValueKind.Array || settings.GetArrayLength() > 1000) return false;
        var rows = settings.EnumerateArray().ToArray();
        bool Flag(JsonElement row,string name,out bool value) {
            value=false;
            if(row.ValueKind!=JsonValueKind.Object||!row.TryGetProperty(name,out var property)||property.ValueKind is not (JsonValueKind.True or JsonValueKind.False))return false;
            value=property.GetBoolean();return true;
        }
        int Id(JsonElement row)=>row.ValueKind==JsonValueKind.Object&&row.TryGetProperty("id",out var id)&&id.TryGetInt32(out var value)?value:-1;
        if(rows.Any(r=>Id(r)<0||!Flag(r,"isDefault",out _)||!Flag(r,"is4k",out _))||rows.Select(Id).Distinct().Count()!=rows.Length)return false;
        var defaults=rows.Where(r=>Flag(r,"isDefault",out var selected)&&selected&&Flag(r,"is4k",out var quality)&&quality==is4K).ToArray();
        if(defaults.Length>1)return false;
        // Upstream treats service 0 as falsy and uses the current default.
        var effective=savedServiceId==0?defaults:rows.Where(r=>Id(r)==savedServiceId).ToArray();
        return effective.Length==1&&Id(effective[0])==savedServiceId&&Flag(effective[0],"is4k",out var edition)&&edition==is4K;
    }
}
