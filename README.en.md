# SlopCam

**Your phone becomes a cinematic camera for Roblox freecam.** The phone shows the game. Turn the phone and the game camera turns with it.

[Bahasa Indonesia](README.md)

| Before freecam | Live | AR Walk | Photo and filters | Effects |
| --- | --- | --- | --- | --- |
| ![](docs/images/freecam.png) | ![](docs/images/live.png) | ![](docs/images/arwalk.png) | ![](docs/images/photo.png) | ![](docs/images/effects.png) |

*The Android app. The picture inside comes from this project's own sample game. See also [finding the freecam](docs/images/scan.png), the [square](docs/images/square.png) and [horizontal](docs/images/horizontal.png) shapes and the [settings](docs/images/settings.png).*

- Real apps on the PC and the phone, no browser and no HTTPS
- **Scans first**: SlopCam tries the keys that games use (Shift+P, Shift+Z, Shift+X and more) and finds out whether the freecam can tilt and fly faster. Switched it on yourself? Say so, and SlopCam checks by nudging the camera a little
- The controls unlock only once freecam is on, so your cursor and player never move by themselves
- **Two modes, chosen above the picture.** **Joystick**: fly with the joystick, look around with the gyro. **AR Walk**: crouch or stand on tiptoe with the phone and the camera in the game goes down and up just as far, turning exactly as far as the phone. The joystick does the walking. **Height** (0.5× to 3×) sets how far up and down it goes. Android uses ARCore, the iPhone ARKit, with LiDAR where it has one. The pictures of the phone's camera never leave the phone
- **One joystick** for going far; you look around with the phone itself. With the gyro off a second joystick turns the camera
- **Gyro**: an upright phone looks straight ahead, like a real camera. **Gyro On/Off** is at the top. Everything works without a gyro too
- **Tilt**: lean the phone and the game's camera leans with it, even upside down. Where a game's freecam cannot, SlopCam leans the picture
- **Center**: straight and level at once
- **Stabilizer**: a trembling hand does not show
- **Slow**: flying, turning with the joystick, crouching and standing on tiptoe all become slow. You set both speeds
- **Photos** with nine filters: Vivid, Dramatic, Mono, Silvertone, Noir and more, sent to the phone's gallery
- Smooth zoom from .5× to 5×: tap a lens, slide the zoom wheel or pinch. Zooming with the PC mouse shows on the phone too
- **Ultra** under Live Quality and Photo Quality is as sharp as the PC draws the game: while the freecam is on, the Roblox window becomes upright and as tall as the screen, and gets its own size back afterwards
- Shake effects: **Handheld**, **Walk** (only on the move) and **Car**, plus **Dolly zoom**
- **A list of phones on the PC**, with the name and IP address of each. **Remove** one and it cannot connect again until it scans a new code
- Picture shape: vertical, horizontal, square, or Auto, which follows the Roblox window on the PC
- For modest and fast phones: **Auto** picks a quality your phone can play. Anything it cannot do is marked **Device Not Supported**

When freecam comes on, the camera looks at the ground for about a second and rises again. That is on purpose: the game does not tell where its camera looks, so SlopCam finds out first.

## Status

| Part | State |
| --- | --- |
| PC program | Tested on one Windows 11 PC |
| Android app (10+) | Its connection and motion code has steered Roblox's own freecam in Roblox Studio: 55 fps, with the camera following the movement. By simulation it is now about 0.17 s behind, which keeps it smooth when the game's frame rate varies. It is most exact with Roblox's Maximum Frame Rate set to 60. On one physical phone (Android 16, 2.4 GHz Wi-Fi) the picture ran at about 52 fps without a crash. **Photos have not been confirmed to reach a physical phone's gallery yet.** |
| iPhone app (iOS 16+) | Built by GitHub, and its tests pass in the simulator. It has **never been tried on a real iPhone**. Get it from [Releases](https://github.com/ZanDevz/SlopCam/releases). |

AR Walk, Center and the camera's direction have been tested with Roblox's newest freecam in Roblox Studio, with a simulated phone. In simulations the camera goes up and down as far as the phone, give or take a few centimetres. In a freecam where Shift does not slow it down, the smallest step is about 30 cm at 60 fps, so a slight tiptoe may not show. Following an object (Track) is put away for now; see [docs/ARSIP-TRACK.md](docs/ARSIP-TRACK.md).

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
5. Tap **Turn on freecam** on the phone. SlopCam tries the freecam keys one by one and checks what the freecam can do, usually about 10 seconds, at most a minute. The camera moves by itself, so leave the mouse alone meanwhile.
6. In the phone's settings, tap **Auto Calibrate**. The camera spins by itself for about 6 seconds. Do this once per game.

The PC and the phone must run the same version of SlopCam.

**Ctrl+F8** on the PC switches phone control off at any time.

## Limits

- There is no record button. Use the screen recorder of the phone or the PC
- The widest zoom is .5×, not 1/3×, because Roblox limits the camera to a 120° view
- Shakes are only in the picture on the phone and in photos, not in the Roblox window
- One phone at a time per PC
- If the picture stops for about a second roughly every minute, the Wi-Fi itself went quiet: move the phone to 5 GHz Wi-Fi, or use a cable for the PC
- SlopCam tries Shift with 18 usual letters. A game with other keys has to be switched to freecam by hand.

## Safety and privacy

- Works only on your local network. No account, server, ads or tracking.
- Picture and control are encrypted with new keys for each connection, forged and replayed packets are ignored, a phone without your PC's QR code is refused, and each code works for one phone only. Don't show the code in a video or stream; if you did, press **Make a new code**.
- SlopCam sends mouse and key input through Windows, like an ordinary mouse. It does not read Roblox's memory or change its files. While a phone is connected it reads the mouse wheel and the mouse's movement up and down, and whether Shift and the freecam letter are down; nothing else, and nothing is kept. Each game's own rules still apply.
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
