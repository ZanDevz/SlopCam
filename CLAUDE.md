# SlopCam

Phone as a camera for Roblox freecam. PC program (C#, WPF), Android app (Kotlin, Compose), iPhone app (Swift, never compiled yet: needs a Mac). The user reads Indonesian; code comments are English.

- Build, test and release: `tools/slopcam.ps1` (see `docs/PENGEMBANGAN.md`). Wire format: `docs/PROTOCOL.md`; a change to it needs a new protocol version in all three apps and new reference vectors in all three test suites.
- `MotionEngine.kt` / `.swift`, `Tilt.kt` / `.swift` / `Tilt.cs` and the photo filters in `PhotoLook.kt` / `.swift` / `Look.cs` hold the same maths. Change them together.
- Tilt goes to the game's own camera with its C and Z keys (`RollKeeper`) where the scan found that it can; only elsewhere the picture is turned. Shakes are always done to the picture: freecams smooth them away.
- AR Walk (`WalkTracker`, `Steps`, `WalkKeeper`): the phone sends metres walked as running totals in its own directions; the PC presses keys by a model of the freecam's spring. While it is on, turning is 1:1 (`exact`). The camera's pictures never leave the phone. With the gyro on there is one joystick (Move), without it also Look.
- Tilting is by gyro only, without buttons, and works past 90 degrees. Feature names are English in every language.
- `GameScan` must leave the game as it found it (level, at its own speed), also when it could not tell. Try changes with `--scan-dry`, seeds 5 to 8.
- Pitch is absolute: an upright phone looks at the horizon, wherever it was when the freecam started (it often lies on the table then). Only "center" changes that. Test leaned back 30 to 68 degrees too, not only upright.
- Up and down follow the phone at most 1.3x, however quick the gyro is set, or the camera reaches its end half way.
- The game's own pitch is unknown. In older freecams it stops at 90 degrees: `PitchKeeper` pushes to the ground first and models the rest. Never send pitch as plain differences.
- Roblox's newest freecam (`GameTraits.Newest`) has no end: pushed on, it goes upside down. There (`PitchKeeper.Ends` false) the PC turns to the side and back and sees in the pictures how far up it looks (`InputMapper.SeePitch`: the picture goes round by the sine of the pitch). It corrects itself the same way while the phone turns. It has a menu where players set speed and stiffness, so nothing about it is the same everywhere: the scan measures how it turns (`GameTraits.TurnStiff`, `TurnBy`) and flies (`FlyStiff`); `Tuning.Newest` is only how it comes. Believing in the wrong stiffness makes the camera sink by itself.
- Shift is held only where the scan saw that it slows the camera to a quarter (`SlowBy` 0.25). In one game it kept the camera from moving at all.
- The joystick's ahead is along the ground (`WalkKeeper.AlongGround`): W goes where the camera looks, and it would sink with every step.
- How fast a freecam flies in studs cannot be seen. `FullSpeed` is only how Roblox's own comes; the user makes up for the rest with Steps (`walkScale`, up to 20).
- Ultra (`VideoSettings.Large`): `GameWindow.Enlarge` gives the game's window the phone's shape while the freecam is on, and `PutBack` gives it back. Never touch a window that fills the screen or that the user has moved. `TestBench --shape REPORT` tries it without moving the mouse.
- The phone has two ways to work, never mixed: Joystick (gyro, Up/Down, Look without gyro) and AR Walk (one joystick, turning 1:1, no Up/Down). AR Walk is locked where the Device Scan at the start finds no ARCore or ARKit.
- No Unity, no browser or HTTPS, no code copied from other projects, no keyboard or mouse hooks.
- Following an object runs on the PC (`ObjectTracker`, `FollowControl`, `ObjectFollower`); meanwhile the phone's yaw and pitch stand still. In doubt it loses the object; it must never move on to another one. Try changes with `--track-dry` and look at "on something else".
- Following is put away since 2.2.1: its button is hidden (`CamViewModel.TRACKING`, `CamModel.trackingOffered`). See `docs/ARSIP-TRACK.md` before going on with it.
- A game that draws more pictures than the screen shows cannot be counted and turns less than asked: `InputMapper.Turned` learns how much from the pictures (`ViewTurn`). "Center" raises `epoch`, and the PC then finds the horizon again by way of the ground.
- How late a game shows its pictures differs from PC to PC and must be measured (`Lateness`), never assumed: wrong by 0.1 s, the camera swings round and round a thing that stands still. The test game shows them at once, so also try hidden delays (`--track-dry` does).
- `TestBench --check`, `--track`, `--gate` and `--serve` open a test game and move the real mouse (`--track-dry` and `--scan-dry` do not): tell the user first. Never send input to the user's own Roblox without asking.
- The signing key lives outside the project (`slopcam.key` in `android/local.properties`). Never print or upload it.
