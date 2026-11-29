# Connected AirPods case popup

The existing nearby connection popup is extended with an optional informational card for a paired device already connected to Windows. A validated proximity advertisement must indicate an open lid and at least one earbud inside. The new informational trigger does not apply to AirPods Max, which have no charging-case lid signal; their existing nearby flow remains available.

The card uses the existing WPods SVG artwork and battery rings. No videos, extracted Apple assets, external downloads or new runtime graphics dependencies are introduced. The home page remains unchanged.

## Behavior

- An informational card lasts up to 12 seconds from the opening. Battery updates retain the deadline.
- Reliable closure, dismissal and disconnect hide the card. Buds-out advertisements have ambiguous lid bits and do not close it.
- Dismissal lasts until another reliable close/open cycle, or a new arrival after 45 seconds without advertisements.
- Existing nearby offers take priority over the informational card. Connect, Cancel, Retry and multiple-pair selection remain available.
- Automatic Windows link-up retains an existing nearby card as connected, with a 12-second inspection interval. Connection never requests the main window.
- Open WPods and Ctrl+O (when the popup has keyboard focus) explicitly open the main app. Win+Shift+A retains its existing popup focus behavior.
- The AirPods case popup setting controls the new connected informational trigger; missing/null legacy preferences mean enabled. Nearby connection offers and explicit previews remain available when disabled.
- New labels follow all 54 locale files. Meaningful connection-state changes update the live status announcement; battery-only updates do not repeat it.
- Validated battery history is retained independently of a connection offer, so partial proximity readings do not erase previously available levels. Explicit absent readings still clear them.

## Verification

From the repository root on Windows with the normal .NET/Node prerequisites:

```powershell
npm --prefix ui ci
npm --prefix ui run build
dotnet run --project tests/CasePopup.Tests
npm install --prefix .build/popup-tests --no-package-lock --no-audit --no-fund playwright
node tools/check-popup-locales.mjs
node tools/test-case-popup.mjs
node tools/test-popup-locales.mjs
```

Browser checks use an installed Microsoft Edge. Type-aware lint can be run from ui with `npx --no-install oxlint --type-aware --deny-warnings src`.

For a hardware-free check using the real production WebView2 popup window:

```powershell
dotnet publish src/WPods/WPods.csproj -c Release -p:PopupPreviewOnly=true --self-contained false -o dist/popup-preview/app
node tools/test-native-popup.mjs --default-startup
node tools/test-native-popup.mjs --escape
node tools/test-native-popup.mjs --timeout
node tools/test-native-popup.mjs --broken-page
```

The preview-only build forces simulated popup startup and excludes native audio assets. It does not initialize Bluetooth, the background service or the main app. A normal full build also accepts `--popup-preview`; that explicit mode exits before normal hardware initialization and the app-instance mutex. Test profiles and outputs remain under ignored .build/dist directories.

For physical acceptance, use a normal full build with its normal native dependencies and running service. With a previously paired/keyed device already connected, close/open the case with one earbud inside and verify real batteries, closure, dismissal, timeout and no focus stealing. Separately test the original nearby Connect/Cancel/Retry flow and the Open WPods command. Automated tests do not validate every AirPods/adapter combination.
