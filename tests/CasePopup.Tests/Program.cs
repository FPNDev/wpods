using WPods.Ui;
using WPods.Core;
using WPods.Nearby;
using System.Text.Json;

int count = 0;
void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
    count++;
}

var state = new CasePopupState();
state.Observe(1, false, true, 0);
Check(state.Address is null, "Closed case must stay hidden");
state.Observe(1, true, true, 100);
Check(state.Address == 1, "Opening with a bud in case must show");
state.Observe(1, true, true, 200);
Check(!state.Expire(12_099), "Updates must retain the original deadline");
Check(state.Expire(12_100) && state.Address is null, "Popup must expire after 12 seconds");
state.Observe(1, true, true, 12_200);
Check(state.Address is null, "Repeated adverts must not reopen an expired popup");
state.Observe(1, false, true, 12_300);
state.Observe(1, true, true, 12_400);
Check(state.Address == 1, "A genuine close/open must reopen");
state.Dismiss(1);
state.Observe(1, true, true, 12_500);
Check(state.Address is null, "Dismissal must last until next opening");
state.Observe(2, true, true, 12_600);
Check(state.Address == 2, "A different pair may show");
state.Observe(1, false, true, 12_700);
Check(state.Address == 2, "Closing another pair must not hide the active pair");
state.Observe(2, false, false, 12_800);
Check(state.Address == 2, "Ignore ambiguous lid flags with both buds outside");
state.Observe(2, false, true, 12_900);
Check(state.Address is null, "A reliable close must hide");
state.Observe(3, true, false, 13_000);
Check(state.Address is null, "Do not open on buds-only adverts");
state.Observe(3, true, true, 13_100);
Check(state.Address == 3, "First reliable opening may show");
state.Dismiss(99);
Check(state.Address == 3, "Dismissal of another pair must not hide this one");
state.Dismiss(3);
state.Observe(3, true, true, 13_200);
Check(state.Address is null, "Fresh adverts must preserve dismissal");
state.Observe(3, true, true, 60_000);
Check(state.Address == 3, "After 45 seconds unseen, an open case is a new arrival");
state.Dismiss(3);
state.Observe(3, true, false, 90_000);
state.Observe(3, true, true, 100_000);
Check(state.Address is null, "Buds-out adverts still count as presence");

// Reproduce the actual BLE event order: a normal offer and a value-equal informational snapshot coexist.
NearbyOffer ordinary = PopupPreview.Demo with { Address = 123 };
NearbyOffer equalInformation = ordinary with { };
Check(ordinary == equalInformation && !ReferenceEquals(ordinary, equalInformation), "Regression fixture must be value-equal records");
var writer = new MessageWriter();
PopupContent.Select(null, [ordinary], equalInformation).WriteTo(writer.Begin("offers"));
using (JsonDocument doc = JsonDocument.Parse(writer.End()))
{
    JsonElement offer = doc.RootElement.GetProperty("offers")[0];
    Check(!offer.GetProperty("information").GetBoolean(), "Nearby connection offers must never inherit informational mode by value equality");
    Check(!offer.GetProperty("preview").GetBoolean(), "Ordinary nearby offers must not be previews");
}
PopupContent.Select(null, [], equalInformation).WriteTo(writer.Begin("offers"));
using (JsonDocument doc = JsonDocument.Parse(writer.End()))
{
    JsonElement offer = doc.RootElement.GetProperty("offers")[0];
    Check(offer.GetProperty("information").GetBoolean(), "Connected case snapshots must be informational");
}
PopupContent.Select(ordinary, [ordinary], equalInformation).WriteTo(writer.Begin("offers"));
using (JsonDocument doc = JsonDocument.Parse(writer.End()))
{
    JsonElement offer = doc.RootElement.GetProperty("offers")[0];
    Check(offer.GetProperty("preview").GetBoolean(), "Explicit demo must be labelled simulated");
}
Check(PopupContent.Select(null, [], null).Offers.Count == 0, "No eligible sources must hide popup");

var replay = new CasePopupState();
replay.Observe(1, true, true, 0);
long firstPresentation = replay.Presentation;
replay.Observe(1, true, true, 10);
Check(replay.Presentation == firstPresentation, "Battery updates must retain the opening identity");
replay.Observe(1, false, true, 20);
replay.Observe(1, true, true, 30);
Check(replay.Presentation > firstPresentation, "Real reopen must have a new opening identity");
Check(JsonSerializer.Deserialize("{}", SettingsJson.Default.UiPrefs)!.ShowCasePopup != false, "Existing settings without popup preference must enable the feature");
string savedPrefs = JsonSerializer.Serialize(new UiPrefs { ShowCasePopup = false }, SettingsJson.Default.UiPrefs);
Check(JsonSerializer.Deserialize(savedPrefs, SettingsJson.Default.UiPrefs)!.ShowCasePopup == false, "Disabled popup preference must survive settings serialization");

NearbyOffer available = ordinary with { State = OfferState.Offer };
NearbyOffer automaticallyConnected = available.OnWindowsConnected();
Check(automaticallyConnected.State == OfferState.Connected, "Automatic Windows connection must retain the popup as connected");
Check(automaticallyConnected.Batteries == available.Batteries, "Connection handoff must preserve visible batteries");
NearbyOffer connecting = available with { State = OfferState.Connecting };
Check(connecting.OnWindowsConnected().State == OfferState.Connecting, "Explicit connection must keep its pending state until attach completes");
Check((available with { State = OfferState.Failed }).OnWindowsConnected().State == OfferState.Connected, "A late Windows connection must recover a failed offer");
Check(PopupContent.Select(null, [automaticallyConnected], null).Offers.Count == 1, "Connected offer must remain eligible for the same popup window");
Check(!automaticallyConnected.ShouldHideForLid(false, false), "Buds-out lid flags must not hide a connected popup");
Check(automaticallyConnected.ShouldHideForLid(false, true), "Reliable case closure must still hide a connected popup");
Check(connecting.CompleteConnection(OfferState.Connected, true, false, true) is null, "Case closed during connect must be rechecked when attach finishes");
Check(connecting.CompleteConnection(OfferState.Connected, true, false, false)?.State == OfferState.Connected, "Ambiguous buds-out lid signal must preserve completed connection card");
Check(connecting.CompleteConnection(OfferState.Connected, false, true, true)?.State == OfferState.Failed, "Link lost before attach result must not show a false connected card");
using (var cipher = Proximity.CreateCipher(new byte[16]))
{
    byte[] Advert(byte left, byte right, byte caseLevel, byte clearLeft = 8)
    {
        byte[] data = new byte[27];
        data[5] = 0x20; // left first
        data[6] = (byte)((9 << 4) | clearLeft);
        data[7] = 6;
        byte[] plain = new byte[16];
        plain[1] = left; plain[2] = right; plain[3] = caseLevel;
        cipher.EncryptEcb(plain, data.AsSpan(11), System.Security.Cryptography.PaddingMode.None);
        return data;
    }
    PodBatteries previous = default;
    Check(NearbyService.ReadCaseBatteries(Advert(85, 90, 65), cipher, false, ref previous)?.Left.Percent == 85,
        "Validated advert must seed battery history even without a nearby offer");
    Check(NearbyService.ReadCaseBatteries(Advert(0x7e, 90, 65), cipher, false, ref previous)?.Left.Percent == 85,
        "A partial advert must preserve the last valid left battery");
    Check(NearbyService.ReadCaseBatteries(Advert(10, 90, 65), cipher, false, ref previous) is null && previous.Left.Percent == 85,
        "Rejected encrypted levels must not poison battery history");
    Check(NearbyService.ReadCaseBatteries(Advert(0xff, 90, 65, 0xf), cipher, false, ref previous)?.Left.Percent is null,
        "An explicit absent battery must still clear the previous reading");
}
Console.WriteLine($"PASS: {count} case-popup lifecycle assertions");
