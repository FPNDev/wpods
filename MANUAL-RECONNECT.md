# Experimental manual reconnect

Build and run the matching client and service. With a previously paired device that has cached keys and is disconnected from Windows, pause phone playback and hold Shift while clicking Connect in the main window. Release Shift once the request starts. Ordinary Connect is unchanged.

The client requests up to three attempts. Each retry reason can trigger one retry per click. A page timeout occurs before authentication and may persist. A successful control session does not guarantee stereo playback. Check the Windows output device and play a short clip. Switching may interrupt phone audio, so avoid testing during calls.

Run `dotnet run --project tools/ReconnectCheck` for synthetic controller event checks without a radio. For hardware validation compare ordinary and assisted Connect, test cancellation, and switch back to the phone between runs without removing the pairing. Check audio on both hosts separately.
