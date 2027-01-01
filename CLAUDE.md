# SlopCam

Phone as a camera for Roblox freecam. PC program (C#, WPF), Android app (Kotlin, Compose), iPhone app (Swift, never compiled yet: needs a Mac). The user reads Indonesian; code comments are English.

- Build, test and release: `tools/slopcam.ps1` (see `docs/PENGEMBANGAN.md`). Wire format: `docs/PROTOCOL.md`; a change to it needs a new protocol version in all three apps and new reference vectors in all three test suites.
- `MotionEngine.kt` / `.swift` and `Tilt.kt` / `.swift` / `Tilt.cs` hold the same maths. Change them together.
- Tilt and shake are done to the picture (phone, recordings, photos), never sent to the game: its freecam has no roll key and smooths shakes away.
- Pitch is absolute: an upright phone looks at the horizon, wherever it was when the freecam started (it often lies on the table then). Only "center" changes that. Test leaned back 30 to 68 degrees too, not only upright.
- Up and down follow the phone at most 1.3x, however quick the gyro is set, or the camera reaches its end half way.
- The game's own pitch is unknown and stops at 90 degrees: `PitchKeeper` pushes to the ground first and models the rest. Never send pitch as plain differences.
- No Unity, no browser or HTTPS, no code copied from other projects, no keyboard or mouse hooks.
- Following an object runs on the PC (`ObjectTracker`, `FollowControl`, `ObjectFollower`); meanwhile the phone's yaw and pitch stand still.
- `TestBench --check` and `--track` open a test game and move the real mouse (`--track-dry` does not): tell the user first. Never send input to the user's own Roblox without asking.
- The signing key lives outside the project (`slopcam.key` in `android/local.properties`). Never print or upload it.
