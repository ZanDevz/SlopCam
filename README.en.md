# SlopCam

**Your phone becomes a cinematic camera for Roblox freecam.** The phone shows the game. Turn the phone and the game camera turns with it.

[Bahasa Indonesia](README.md)

| Before freecam | Video | Following an object | Recording and zoom | Effects |
| --- | --- | --- | --- | --- |
| ![](docs/images/freecam.png) | ![](docs/images/video.png) | ![](docs/images/tracking.png) | ![](docs/images/recording.png) | ![](docs/images/effects.png) |

*The Android app. The picture inside comes from this project's own sample game. See also the [square](docs/images/square.png) and [horizontal](docs/images/horizontal.png) shapes and [photo mode](docs/images/photo.png).*

- Real apps on the PC and the phone, no browser and no HTTPS
- Use the gyro, or drag with a finger on phones without one. An upright phone looks straight ahead, like a real camera. Rather hold it leaned back? Tap **Center** and that becomes straight ahead
- When freecam comes on, the camera looks at the ground for about a second and rises again. That is on purpose: the game does not tell where its camera looks, so SlopCam finds out first. Wait until it is done
- The controls unlock only once freecam is on, so your cursor and player never move by themselves
- **Steer**: slide the control at the bottom left and the camera turns smoothly, without turning your body. While walking, the path curves
- **Follow an object**: tap the follow button, then a car or player in the picture. The camera keeps it in the middle, and looks for it again when something covers it for a moment
- **Slow walk**: only walking slows down; turning stays as quick as ever
- **Follow tilt**: lean the phone and the picture leans on the phone, in videos and in photos. The Roblox window on the PC stays level, because most games' freecam has no key for it. **Level** brings it back to exactly 0°. The shakes (hand, walking, car, impact) work the same way
- **Zooming with the PC mouse** shows on the phone too. For that the PC program reads the mouse wheel while a phone is connected, and its movement up and down, so that a bump against the mouse does not leave the camera askew. It never reads mouse buttons or the keyboard, and nothing is kept
- Video shape: vertical, horizontal, square, or Auto, which follows the Roblox window on the PC
- The app is upright, with a **Video** mode (gallery, joystick, record) and a **Photo** mode (shutter in the middle)
- Smooth zoom from .5× to 5×: tap a lens, slide the zoom wheel or pinch
- Shake effects: handheld (a slow drift), walking (rises and falls with every step, only on the move) and car (springs and road, leaning in bends), plus impact and dolly zoom
- Recordings are made on the PC at full quality and then sent to the phone's gallery. Weak Wi-Fi neither blurs nor stops them
- For modest and fast phones: **Auto** picks a quality your phone can play. Anything it cannot do is marked **Device Not Supported**

## Status

| Part | State |
| --- | --- |
| PC program | Tested on one Windows 11 PC |
| Android app (10+) | Its connection and motion code has steered Roblox's own freecam in Roblox Studio: 55 fps, with the camera following the movement. By simulation it is now about 0.17 s behind, which keeps it smooth when the game's frame rate varies. It is most exact with Roblox's Maximum Frame Rate set to 60. On one physical phone (Android 16, 2.4 GHz Wi-Fi) the picture ran at about 52 fps without a crash. **Recordings and photos have not been confirmed to reach a physical phone's gallery yet.** |
| iPhone app (iOS 16+) | The code is complete but has **never been built or run**, because that needs a Mac. See below. |

Following objects has only been tested in this project's own sample game, where the car stays about 1° from the middle on average. Small things, or ones coloured like their surroundings, are lost more easily; drawing a box around them helps.

AMD and Intel encoders and other people's games have not been tested. Please open an issue if something is wrong.

## You need

- 64-bit Windows 10 or 11
- Android 10 or later. Phones without a gyro work too
- PC and phone on the same Wi-Fi (5 GHz is much smoother; a cable for the PC is best)
- ffmpeg, which captures the game:

  ```powershell
  winget install yt-dlp.FFmpeg
  ```

- A game that offers freecam. Roblox's built-in one (Shift+P) only works for a game's owner and editors, so in other people's games it depends on the developer.

## Use it

1. Open `SlopCam.exe` on the PC. If Windows Firewall asks, choose **Allow**, including public networks if your Wi-Fi is set to public.
2. Install `SlopCam.apk` on the phone. Android asks you to allow this source. Remove Magic Cam (the old version) first if you have it.
3. Open SlopCam on the phone and scan the QR code in the PC window. Once is enough.
4. Open Roblox, join a game and **click the Roblox window**. Control is only sent while Roblox is in front.
5. Tap **Turn on freecam** on the phone, or press Shift+P on the PC. SlopCam wags the cursor for about 3 seconds to check that freecam is really on. Leave the mouse alone meanwhile.
6. In the phone's settings, tap **Calibrate automatically**. The camera spins by itself for about 6 seconds. Do this once per game.

The PC and the phone must run the same version of SlopCam.

**Ctrl+F8** on the PC switches phone control off at any time.

## Limits

- Recordings have no sound
- The widest zoom is .5×, not 1/3×, because Roblox limits the camera to a 120° view
- Tilt and shake are only in the picture (phone, videos, photos), not in the Roblox window. Saving a tilted or shaken recording takes about twice its length
- One phone per PC
- If the picture stops for about a second roughly every minute, the Wi-Fi itself went quiet: move the phone to 5 GHz Wi-Fi, or use a cable for the PC
- Keys follow Roblox's standard freecam. A game with its own freecam may use others.

## Safety and privacy

- Works only on your local network. No account, server, ads or tracking.
- Picture and control are encrypted with new keys for each connection, forged and replayed packets are ignored, and a phone without your PC's QR code is refused. Don't show the code in a video or stream; if you did, press **Make a new code**.
- SlopCam sends mouse and key input through Windows, like an ordinary mouse. It does not read Roblox's memory or change its files. Each game's own rules still apply.
- The phone app only connects to local network addresses, and asks first when a code comes from outside the app.
- `SlopCam.exe` is not signed, so Windows SmartScreen may warn you. You can build it yourself from this code.

## Build it

PC (Visual Studio 2026 or .NET SDK 10 and later):

```powershell
dotnet publish pc/SlopCam.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o release
```

Android: open the `android` folder in Android Studio and build an APK, or run `./gradlew :app:assembleRelease` with JDK 17 and the Android SDK.

iPhone: only macOS can build it. Without a Mac, push this project to GitHub, open **Actions**, choose **iOS** and download `SlopCam-iOS-unsigned`. That IPA is unsigned: install it with [Sideloadly](https://sideloadly.io) or [AltStore](https://altstore.io) and your own Apple ID. With a free Apple ID it has to be renewed every 7 days. On a Mac: `brew install xcodegen && cd ios && xcodegen && open SlopCam.xcodeproj`.

Tests: `dotnet test pc/SlopCam.Tests` and, in `android`, `./gradlew :app:testDebugUnitTest`. [docs/PROTOCOL.md](docs/PROTOCOL.md) explains the connection.

## Credits

Vibe-coded with Claude. The idea was inspired by [cdidphonecamera](https://github.com/AiRiellz/cdidphonecamera) by AiRiellz and the phone camera mod for Assetto Corsa. SlopCam's code was written from scratch and copies nothing from that project.

Libraries: [QRCoder](https://github.com/codebude/QRCoder) (MIT), [ZXing](https://github.com/zxing/zxing) (Apache 2.0), AndroidX and Jetpack Compose (Apache 2.0). [FFmpeg](https://ffmpeg.org) runs as a separate program and is not included.

SlopCam is not a Roblox product and is not affiliated with Roblox Corporation.

License: [MIT](LICENSE)
