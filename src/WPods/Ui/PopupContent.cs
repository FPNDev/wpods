using System.Text.Json;
using WPods.Nearby;

namespace WPods.Ui;

/// <summary>The source owns the presentation mode. Record equality must never change connection actions.</summary>
internal sealed record PopupContent(IReadOnlyList<NearbyOffer> Offers, bool Information, bool Preview)
{
    public static PopupContent Select(NearbyOffer? preview, IReadOnlyList<NearbyOffer> nearby,
        NearbyOffer? information) => preview is not null ? new([preview], true, true)
        : nearby.Count > 0 ? new(nearby, false, false)
        : information is not null ? new([information], true, false)
        : new([], false, false);

    public void WriteTo(Utf8JsonWriter writer)
    {
        writer.WriteStartArray("offers");
        foreach (NearbyOffer offer in Offers)
        {
            MessageWriter.WriteOffer(writer, offer, Information, Preview);
        }
        writer.WriteEndArray();
    }
}
