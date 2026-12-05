using System.Text.Json;
using WPods.Core;

namespace WPods.Ui;

// The heart-rate overlay: a topmost readout of the AirPods Pro 3 pulse, configured from the main page.
internal sealed partial class TrayApp
{
    private const int OverlayMarginDip = 24;

    private HeartOverlay? _heartOverlay;
    // The pair whose heart rate the overlay already started once; the user's own switch decides after that.
    private ulong _heartAutoStarted;

    private void StartHeartOverlay()
    {
        _heartOverlay = new HeartOverlay(OnOverlayMoved, OnOverlayScaleStep);
        _heartOverlay.Configure(_settings.HeartOverlay);
    }

    // Called with the shown session's state whenever the session or its heart rate changed.
    private void UpdateHeartOverlay(DeviceState? state)
    {
        _heartOverlay?.Update(state?.HeartRate ?? HeartRateStatus.Off, state?.HeartRateBpm);
        if (_session is not { } session)
        {
            _heartAutoStarted = 0;
            return;
        }
        if (state is { HeartRateSupported: true, HeartRate: HeartRateStatus.Off, Status: SessionStatus.Ready }
            && _settings.HeartOverlay is { Enabled: true, AutoStart: true }
            && _heartAutoStarted != session.Address)
        {
            _heartAutoStarted = session.Address;
            RunCommand((s, _) => new ValueTask<bool>(s.SetHeartRateAsync(true)), Dirty.HeartRate);
        }
    }

    private void SaveHeartOverlay(HeartOverlayConfig config)
    {
        try
        {
            _settings.SetHeartOverlay(config);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Kept for this session; the next successful save writes it.
            Log.Warn("overlay", $"settings not saved: {e.Message}");
        }
        _heartOverlay?.Configure(_settings.HeartOverlay);
        SendHeartOverlay();
        UpdateHeartOverlay(_session?.State);
    }

    private void SendHeartOverlay()
    {
        Utf8JsonWriter w = _writer.Begin("heartOverlay");
        MessageWriter.WriteHeartOverlay(w, _settings.HeartOverlay);
        PostMain(_writer.End());
    }

    // The page sends only the fields that changed; unknown names and wrong types are ignored.
    private void SetHeartOverlay(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            return;
        }
        HeartOverlayConfig c = _settings.HeartOverlay;
        foreach (JsonProperty p in value.EnumerateObject())
        {
            JsonElement v = p.Value;
            bool isBool = v.ValueKind is JsonValueKind.True or JsonValueKind.False;
            bool isString = v.ValueKind == JsonValueKind.String;
            c = p.Name switch
            {
                "enabled" when isBool => c with { Enabled = v.GetBoolean() },
                "locked" when isBool => c with { Locked = v.GetBoolean() },
                "showUnit" when isBool => c with { ShowUnit = v.GetBoolean() },
                "pulse" when isBool => c with { Pulse = v.GetBoolean() },
                "background" when isBool => c with { Background = v.GetBoolean() },
                "hideWhenNoReading" when isBool => c with { HideWhenNoReading = v.GetBoolean() },
                "autoStart" when isBool => c with { AutoStart = v.GetBoolean() },
                "scale" when v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int scale) => c with { Scale = scale },
                "opacity" when v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int opacity) => c with { Opacity = opacity },
                "style" when isString => c with { Style = v.GetString() ?? c.Style },
                "colorMode" when isString => c with { ColorMode = v.GetString() ?? c.ColorMode },
                "color" when isString => c with { Color = v.GetString() ?? c.Color },
                _ => c,
            };
        }
        SaveHeartOverlay(c.Normalize());
    }

    // A corner or edge of the work area of the monitor the overlay is on.
    private void PlaceHeartOverlay(string preset)
    {
        if (_heartOverlay is not { } overlay || overlay.SurfaceSize.IsEmpty)
        {
            return;
        }
        (Rectangle area, uint dpi) = NativeUi.MonitorAt(overlay.Position);
        int margin = (int)MathF.Round(OverlayMarginDip * dpi / 96f);
        Size size = overlay.SurfaceSize;
        int left = area.Left + margin;
        int centre = area.Left + ((area.Width - size.Width) / 2);
        int right = area.Right - size.Width - margin;
        int top = area.Top + margin;
        int bottom = area.Bottom - size.Height - margin;
        (int x, int y)? spot = preset switch
        {
            "topLeft" => (left, top),
            "topCenter" => (centre, top),
            "topRight" => (right, top),
            "bottomLeft" => (left, bottom),
            "bottomCenter" => (centre, bottom),
            "bottomRight" => (right, bottom),
            _ => null,
        };
        if (spot is { } s)
        {
            SaveHeartOverlay(_settings.HeartOverlay with { X = s.x, Y = s.y });
        }
    }

    // The user dragged the unlocked overlay.
    private void OnOverlayMoved(Point position) =>
        SaveHeartOverlay(_settings.HeartOverlay with { X = position.X, Y = position.Y });

    // Scrolling over the unlocked overlay resizes it.
    private void OnOverlayScaleStep(int delta) =>
        SaveHeartOverlay((_settings.HeartOverlay with { Scale = _settings.HeartOverlay.Scale + delta }).Normalize());
}
