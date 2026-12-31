# SlopCam

Phone as a camera for Roblox freecam. PC program (C#, WPF), Android app (Kotlin, Compose), iPhone app (Swift, never compiled yet: needs a Mac). The user reads Indonesian; code comments are English.

- Build, test and release: `tools/slopcam.ps1` (see `docs/PENGEMBANGAN.md`). Wire format: `docs/PROTOCOL.md`; a change to it needs a new protocol version in all three apps and new reference vectors in all three test suites.
- `MotionEngine.kt` / `.swift` and `Tilt.kt` / `.swift` / `Tilt.cs` hold the same maths. Change them together.
- Tilt and shake are done to the picture (phone, recordings, photos), never sent to the game: its freecam has no roll key and smooths shakes away.
- Pitch is absolute; the way the phone is held when the freecam starts counts as level. People hold it leaned back 30 to 68 degrees, so test there and not only upright.
- No Unity, no browser or HTTPS, no code copied from other projects, no keyboard or mouse hooks.
- `TestBench --check` opens a test game and moves the real mouse: tell the user first. Never send input to the user's own Roblox without asking.
- The signing key lives outside the project (`slopcam.key` in `android/local.properties`). Never print or upload it.
