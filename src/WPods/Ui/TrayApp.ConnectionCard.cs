using WPods.Core;
using WPods.Nearby;

namespace WPods.Ui;

internal sealed partial class TrayApp
{
    // UI thread. A nearby connect owns its existing card. A direct connection
    // needs a card even if no lid advert or proximity keys were available.
    private readonly HashSet<ulong> _announcedLinks = [];
    private NearbyOffer? _directCard;
    private readonly HashSet<ulong> _volumeCards = [];
    private int _masterVolume = -1;
    private int _volumeRevision;
    private int? _requestedVolume;
    private bool _writingVolume;
    private int _volumeGeneration;
    private bool _trayPanel;
    private readonly System.Windows.Forms.Timer _outsideClick = new() { Interval = 16 };
    private bool _buttonDown;
    private bool _outsidePress;

    // This flyout does not take focus. Track press edges only while open,
    // so dragging a slider beyond the window edge never counts as a click.
    private static bool PointerDown() => NativeUi.GetAsyncKeyState(1) < 0 ||
        NativeUi.GetAsyncKeyState(2) < 0 || NativeUi.GetAsyncKeyState(4) < 0;

    private void CheckOutsideClick(object? sender, EventArgs e)
    {
        bool down = PointerDown();
        if (down && !_buttonDown && _popupShown && _popup is { } window)
        {
            _outsidePress = !window.Bounds.Contains(Cursor.Position);
        }
        _buttonDown = down;
        if (!down && _outsidePress)
        {
            _outsidePress = false;
            SetTrayPanel(false);
        }
    }

    private void SetTrayPanel(bool open)
    {
        if (_trayPanel == open)
        {
            return;
        }
        _trayPanel = open;
        _buttonDown = open && PointerDown();
        _outsidePress = false;
        _outsideClick.Enabled = open;
        if (!open)
        {
            // Do not bring back a timed card that was replaced by the tray.
            _directCard = null;
            foreach (NearbyOffer offer in _nearby.Offers)
            {
                if (offer.State is OfferState.Connected or OfferState.Battery)
                {
                    _nearby.Dismiss(offer.Address);
                }
            }
        }
        MarkDirty(Dirty.Offers);
    }

    private NearbyOffer TrayCard(AapSession? session)
    {
        if (session is not null && session.State.Status == SessionStatus.Ready)
        {
            DeviceState s = session.State;
            DeviceState b = s.BatterySource;
            KnownDevice? d = _devices.Find(pair => pair.Address == session.Address);
            AirPodsModel model = Models.FromModelNumber(s.ModelNumber ?? d?.ModelNumber) ?? Models.Unknown;
            return new NearbyOffer(session.Address, s.Name ?? d?.Name ?? model.Name, model,
                new PodBatteries(b.LeftBattery, b.RightBattery, b.CaseBattery, b.HeadphoneBattery), OfferState.TrayConnected);
        }
        KnownDevice? last = _devices.Find(d => d.Address == _connections.LastUsed) ?? _devices.FirstOrDefault();
        return new NearbyOffer(last?.Address ?? 0, last?.Name ?? "AirPods",
            Models.FromModelNumber(last?.ModelNumber) ?? Models.Unknown, default, OfferState.TrayDisconnected);
    }

    private static bool CanSetPopupMode(DeviceState state, ListeningMode mode) =>
        state.Status == SessionStatus.Ready && (state.Capabilities & DeviceCapabilities.ListeningMode) != 0 &&
        NoiseAllowed(state, mode) && NoiseBlocked(state, mode) is null;

    private void RefreshPopupControls()
    {
        if (_popup is { Pane.Ready: true } window && !_popupParked && _volumeCards.Count != 0)
        {
            window.Pane.Post(OffersMessage());
        }
    }

    private async void SetPopupMode(ulong address, ListeningMode mode)
    {
        if (_connections.Session is { } session && session.Address == address &&
            _volumeCards.Contains(address) && CanSetPopupMode(session.State, mode))
        {
            await RunCommandAsync((s, ct) => s == session ? s.SetListeningModeAsync(mode, ct)
                : ValueTask.FromResult(false), Dirty.ListeningMode, toast: false);
        }
        RefreshPopupControls();
    }

    private bool RefreshConnectionCards(AapSession? session)
    {
        _announcedLinks.RemoveWhere(address => !_devices.Exists(d => d.Address == address && d.LinkUp));
        IReadOnlyList<NearbyOffer> next = _adapterUnsupported ? [] : _nearby.Offers;
        foreach (NearbyOffer card in next)
        {
            if (card.State == OfferState.Connected)
            {
                _announcedLinks.Add(card.Address);
            }
        }
        if (_adapterUnsupported || session is null || session.Address != _directCard?.Address)
        {
            _directCard = null;
        }
        if (!_adapterUnsupported && session?.State.Status == SessionStatus.Ready &&
            _devices.Find(d => d.Address == session.Address && d.LinkUp && d.Attached) is { } device)
        {
            ulong address = device.Address;
            if (next.Any(o => o.Address == address && o.State is OfferState.Connecting or OfferState.Connected))
            {
                _directCard = null;
            }
            else if (_directCard is not null || _announcedLinks.Add(address))
            {
                DeviceState state = session.State;
                DeviceState b = state.BatterySource;
                var model = Models.FromModelNumber(state.ModelNumber ?? device.ModelNumber) ?? Models.Unknown;
                _directCard = new NearbyOffer(address, state.Name ?? device.Name, model,
                    new PodBatteries(b.LeftBattery, b.RightBattery, b.CaseBattery, b.HeadphoneBattery), OfferState.Connected);
            }
        }
        else
        {
            _directCard = null;
        }
        if (_directCard is { } direct)
        {
            next = [direct, .. next.Where(o => o.Address != direct.Address)];
        }
        // Keep the actual nearby actions available to Home while the tray
        // temporarily replaces the visible popup with a status card.
        _offerByAddress.Clear();
        foreach (NearbyOffer offer in next)
        {
            _offerByAddress[offer.Address] = offer;
        }
        if (_trayPanel)
        {
            next = [TrayCard(session)];
        }
        if (_offers.SequenceEqual(next))
        {
            return false;
        }
        _offers = next;
        ulong[] connected = next
            .Where(o => o.State is OfferState.Connected or OfferState.TrayConnected or OfferState.Battery)
            .Select(o => o.Address).ToArray();
        if (!_volumeCards.SetEquals(connected))
        {
            _volumeCards.Clear();
            _volumeCards.UnionWith(connected);
            ++_volumeGeneration;
            if (_volumeCards.Count != 0)
            {
                _ = WatchVolumeAsync(_volumeGeneration);
            }
        }
        return true;
    }

    // Discard a read that raced a drag. Changes from system media keys
    // also update the card without recreating it or resetting its timeout.
    private async Task WatchVolumeAsync(int generation)
    {
        while (!_exiting && _volumeGeneration == generation)
        {
            if (!_writingVolume)
            {
                int revision = _volumeRevision;
                int level = await Task.Run(() => NearbyNative.wpn_system_volume(-1));
                if (_exiting || _volumeGeneration != generation)
                {
                    return;
                }
                if (revision == _volumeRevision && _masterVolume != level)
                {
                    _masterVolume = level;
                    RefreshPopupControls();
                }
            }
            await Task.Delay(250);
        }
    }

    // Serialize endpoint writes and coalesce rapid input to the latest value.
    private async void SetSystemVolume(int percent)
    {
        _requestedVolume = percent;
        _volumeRevision++;
        if (_writingVolume)
        {
            return;
        }
        _writingVolume = true;
        try
        {
            while (!_exiting && _requestedVolume is int target)
            {
                _requestedVolume = null;
                _masterVolume = await Task.Run(() => NearbyNative.wpn_system_volume(target));
            }
            if (!_exiting)
            {
                RefreshPopupControls();
            }
        }
        finally
        {
            _writingVolume = false;
        }
    }
}
