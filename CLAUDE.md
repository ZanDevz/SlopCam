# SlopCam

Phone as a camera for Roblox freecam. PC program (C#, WPF), Android app (Kotlin, Compose), iPhone app (Swift; only GitHub compiles and tests it, in `.github/workflows/ios.yml`; never tried on a real iPhone). The user reads Indonesian; code comments are English.

- Build, test and release: `tools/slopcam.ps1` (see `docs/PENGEMBANGAN.md`). Wire format: `docs/PROTOCOL.md`; a change to it needs a new protocol version in all three apps and new reference vectors in all three test suites.
- `MotionEngine.kt` / `.swift`, `Tilt.kt` / `.swift` / `Tilt.cs` and the photo filters in `PhotoLook.kt` / `.swift` / `Look.cs` hold the same maths. Change them together.
- Tilt goes to the game's own camera with its C and Z keys (`RollKeeper`) where the scan found that it can; only elsewhere the picture is turned. Shakes are always done to the picture: freecams smooth them away.
- 2.7.0 is the code of 2.3.0 again, in all three apps, as the user decided: its gyro and Slow felt smooth, what came after did not. What 2.4 to 2.6 had is in tag `v2.6.1` and in the local branch `simpanan-slow-2.6`; do not bring it back unless the user asks.
- ARCore and ARKit are taken out (see `docs/ARSIP-AR-WALK.md`). In 2.3.0 AR Walk was on by default and made turning 1:1 (`exact`), which is the feel that the user wants: so `exact` is on whenever the gyro is, and Gyro Speed comes as 1. The protocol still has the walk fields; the phones send 0. `WalkKeeper` on the PC sleeps.
- With the gyro on there is one joystick (Move), without it also Look.
- Known from later versions: Roblox's newest freecam has no end straight up or down, so the push to the ground can turn it upside down there.
- Tilting is by gyro only, without buttons, and works past 90 degrees. Feature names are English in every language.
- `GameScan` must leave the game as it found it (level, at its own speed), also when it could not tell. Try changes with `--scan-dry`, seeds 5 to 8.
- Pitch is absolute: an upright phone looks at the horizon, wherever it was when the freecam started (it often lies on the table then). Only "center" changes that. Test leaned back 30 to 68 degrees too, not only upright.
- Up and down follow the phone at most 1.3x, however quick the gyro is set, or the camera reaches its end half way.
- The game's own pitch is unknown and stops at 90 degrees: `PitchKeeper` pushes to the ground first and models the rest. Never send pitch as plain differences.
- No Unity, no browser or HTTPS, no code copied from other projects, no keyboard or mouse hooks.
- Following an object runs on the PC (`ObjectTracker`, `FollowControl`, `ObjectFollower`); meanwhile the phone's yaw and pitch stand still. In doubt it loses the object; it must never move on to another one. Try changes with `--track-dry` and look at "on something else".
- Following is put away since 2.2.1: its button is hidden (`CamViewModel.TRACKING`, `CamModel.trackingOffered`). See `docs/ARSIP-TRACK.md` before going on with it.
- A game that draws more pictures than the screen shows cannot be counted and turns less than asked: `InputMapper.Turned` learns how much from the pictures (`ViewTurn`). "Center" raises `epoch`, and the PC then finds the horizon again by way of the ground.
- How late a game shows its pictures differs from PC to PC and must be measured (`Lateness`), never assumed: wrong by 0.1 s, the camera swings round and round a thing that stands still. The test game shows them at once, so also try hidden delays (`--track-dry` does).
- `TestBench --check`, `--track`, `--gate` and `--serve` open a test game and move the real mouse (`--track-dry` and `--scan-dry` do not): tell the user first. Never send input to the user's own Roblox without asking.
- The signing key lives outside the project (`slopcam.key` in `android/local.properties`). Never print or upload it.
