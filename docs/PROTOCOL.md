# How the phone and the PC talk

Everything stays on the local network. There is no server, account, browser or HTTPS. All numbers are big-endian.

## Pairing

The QR code holds a link: `slopcam://pair?v=1&h=<ip,ip>&p=47800&k=<key>&n=<PC name>`.
`k` is a random 16-byte secret in base64url. It works for one phone only: as soon as a phone is in, the PC makes a new code. "Make a new code" replaces it at once.

## Connecting (TCP, port 47800)

| From | Bytes |
| --- | --- |
| PC | `SLOP`, version `4`, 16-byte nonce, 65-byte P-256 public key |
| Phone | 16-byte device id (zeros while pairing by QR), 16-byte nonce, 65-byte public key, 32-byte proof |
| PC | `1` and its own 32-byte proof, or 33 zero bytes: refused |

A proof is HMAC-SHA256 over a label (`client`, `server`), the device id, both nonces, both public keys (PC first) and the shared
Diffie-Hellman value. Its key is the QR secret while pairing, and the device key afterwards. The same with the label `session` gives
the session secret, and HMACs of that with `s2c`, `c2s`, `udp-up` and `udp-down` give the four AES keys (first 16 bytes); `id` gives
the session number (first 4). The public keys are made for one connection only, so somebody who records the traffic and learns a
secret later still cannot read it.

Pairing by QR also gives the phone an identity of its own, from the session secret: `device-id` and `device` (16 bytes each) are the
id and the key for every connection after that. Nobody sends them. The PC writes the phone into its list of devices once the first
genuine record has arrived from it. **Remove** in the PC window deletes the entry and closes the connection: the phone's key is
worthless from then on, and it needs the code on the screen again. An unknown id is refused just like a wrong proof.

The PC handles at most 12 unfinished connections, 2 per device, and shuts out an address for a minute after 8 wrong proofs.

After this, every TCP message is a record: length (`u32`), then AES-128-GCM ciphertext and its 16-byte tag. The nonce is four zero bytes and a counter.

| PC to phone | Content |
| --- | --- |
| 1 frame | key frame flag (`u8`), time (`i64` µs), width, height (`u16`), H.264 in Annex B form. Only when UDP does not get through |
| 2 status | JSON: `video`, `gameFound`, `focused`, `inputEnabled`, `encoder`, `calibration`, `calibrated`, `freecam` (`off`, `checking`, `on`, `missing`), `recording` (`off`, `starting`, `recording`), `scanStep` (empty, `look`, `keys`, `features`), `scanKey` (the keys being tried, such as `Shift+Z`) and `scanPart` (0 to 1) while it looks for the freecam, `toggle` (the keys that switch this game's freecam), `tilts`, `slows` and `faster` (what it can do), `zoomShift` (doublings that the PC's own mouse wheel added to the phone's zoom; the phone shows the sum), `shown` (width over height of the part of the picture to show), `track` (`off`, `ready`, `following`, `searching`, `lost`), `trackYaw` and `trackPitch` (where the camera looks, counted like the phone's own yaw and pitch). At least every 2 s |
| 4 clip | JSON: `id`, `stage` (`starting`, `recording`, `saving`, `ready`, `failed`), `photo`, `size`, `seconds` |
| 5 chunk | clip id (`u32`), offset (`i64`), data |

| Phone to PC | Content |
| --- | --- |
| 1 settings | JSON: `shape` (`vertical`, `horizontal`, `square`, `auto`), `short` (shorter side), `fps`, `mbps` (the most to use), `clipShort`, `clipFps`, `clipQuality` (0 to 3), `large` (optional; the game's window takes the phone's shape and becomes as large as it can while the freecam is on) |
| 2 alive | empty, every second |
| 3 calibrate | empty |
| 4 record | `1` start, `0` stop |
| 5 photo | look (`u8`): 0 original, 1 vivid, 2 vivid warm, 3 vivid cool, 4 dramatic, 5 dramatic warm, 6 dramatic cool, 7 mono, 8 silvertone, 9 noir |
| 6 fetch | clip id (`u32`), bytes already here (`i64`) |
| 7 got | clip id (`u32`): safely in the gallery |
| 8 freecam | `1` find it and turn it on, `0` turn it off or stop looking, `2` the user switched it on: check that, `3` the user is sure: believe it |
| 9 use TCP | no UDP came through: send the video here |
| 11 device | JSON: `name`, `system`, for the list on the PC. Sent first |
| 10 track | `0` stop, `1` get ready, `2` follow what is here: middle x, y, width, height (`f32` each, 0 to 1 of the filmed picture). Width and height 0: the PC finds out how large it is |

Clips are recorded on the PC by a second encoder, so the live picture may shrink or break without touching them. The phone asks for the
next part after every 64 KB, and carries on where it stopped after a reconnect.

## Live channel (UDP, same port)

`SC`, kind (`u8`), session (`u32`), sequence (`u32`), ciphertext, 16-byte tag. The 11 bytes in front are authenticated too. The nonce is
`00000001` and the sequence as `u64`. Old, repeated and forged packets are ignored.

| Kind | Direction | Content |
| --- | --- | --- |
| 1 control | up, 120 a second | the state below, 59 bytes |
| 2 report | up, at least every 45 ms | clock (`u32` ms), received, lost, queue in ms (`u16`), key frame wanted (`u8`), count (`u8`), missing sequence numbers (`u32` each, up to 64) |
| 3 video | down | frame (`u32`), part, parts (`u16`), key (`u8`), time (`i64`), sent at (`u32` ms), width, height (`u16`), up to 1180 bytes of H.264 |
| 4 echo | down | the clock of a report, to measure the ping |
| 5 track | down | `1` following or `2` searching (`u8`), then middle x, y, width, height (`f32` each, 0 to 1 of the filmed picture): where the phone draws the frame |

Missing packets are sent again when asked for, for up to 0.7 seconds. Only then does the phone ask for a key frame, which takes the PC most of a second. The PC lowers the bit rate when packets get lost or start to queue, and raises it again later.

| Control field | Type | Meaning |
| --- | --- | --- |
| epoch | `u8` | changes when the phone starts counting from zero again |
| flags | `u16` | 1 aim, 2 walk (the phone knows where it is in the room), 16 hold right mouse |
| yaw, pitch | `f32` | running totals in degrees, not since the last packet. Yaw counts from the start; pitch 0 is 10 degrees below the horizon |
| tilt | `f32` | how far the phone leans, clockwise, in degrees, all the way round |
| moveX, moveY, moveZ | `f32` | -1 to 1 |
| zoom | `f32` | total zoom in doublings: 0 is 1×, 1 is 2×, -1 is .5× |
| shakeX, shakeY | `f32` | how far the view is moved right and down, in heights of the shown picture |
| room | `f32` | the most that the shake moves it; the picture is enlarged by as much, so that no edge shows |
| speed | `f32` | how fast to fly: 1 is the game's own speed, 0.03 to 4 |
| walkRight, walkUp, walkAhead | `f32` | metres that somebody walked with the phone, in all: to its right, up, and ahead along the ground, each as it was held at that moment |

Where the freecam can lean (`tilts`), the PC leans the game's own camera and the picture is left as it is. Elsewhere the phone turns
its picture, and the PC the recordings (after they end) and photos. Shakes never reach the game, because every freecam smooths them
away: they are always done to the picture. For both, more is filmed than shown; `shown` in the status says which part, by its width
over height, is meant to be seen.

Angles and zoom are running totals. A lost packet therefore costs nothing: the next one carries the full answer.
Yaw is sent on as differences: which way is north means nothing. Pitch must agree with the game, which never tells where its camera
looks. So `PitchKeeper` pushes the camera to the ground once when freecam comes on, and from there works out where it is, with the
freecam's spring and its stops at straight up and down. Near those stops it pushes against them again, which wipes out any error.

The apps send only how far the phone went up and down since 2.6, times the height scale; right and ahead stay 0. With Slow on, they let
that total glide after the phone. The PC only counts a step between two packets that both say walk, and none longer than two metres. `WalkKeeper` knows the spring of the
freecam, so it works out where the camera will come to rest and presses the keys for a moment whenever that is not yet where the phone
is. Walking, the freecam is kept at a quarter of its speed (one metre is 3.57 studs), and Shift makes the steps finer still.

If no packet arrives for 300 ms, the PC releases every key and mouse button.

## Following an object

The PC does it, because it has the picture first and without loss. A second, small copy of the game's picture (256 pixels on its shorter
side) goes to `ObjectTracker`. It learns a pattern of the object and its colours, and looks for both in every picture. When something
covers the object it searches a wider area, for up to 10 seconds, and then gives up (`lost`). It would rather lose the object than
take up with another one: what it finds must have the same colours, look like one of the pictures it has kept of the object, have
about its shape and size, and move if the object was moving.

`FollowControl` knows how the freecam's spring trails behind the mouse, so it can tell the object's own movement from the camera's, and
aims at where the object will be. The mouse still goes through `InputMapper`, so it stops with everything else when Roblox is not in
front, freecam is off or the phone is gone.

Meanwhile the phone's own yaw and pitch are ignored. When following ends, the status says where the camera looks. The phone goes on from
there and raises `epoch`, so the camera does not jump.

## Finding the freecam

No input goes out before freecam is on. Roblox does not tell, and reading its memory is out of the question. But it shows in the
picture. The PC nudges the mouse by a few degrees and watches the scenery (`GameScan`): a freecam turns on the spot and comes to rest
slowly, an ordinary camera turns around the player, and all at once. Where that leaves a doubt, the mouse pointer decides, because
most games hide it during freecam.

1. `look`: is it on already? If the picture still moves by itself, it waits and looks again.
2. `keys`: presses Shift with P, L, Z, X, C, V, B, N, M, Y, T, K, J, H, G, F, U and O by turns, with a nudge after each. The one that
   worked last is tried first. A key that opened a menu is pressed again to close it.
3. `features`: holds C for a quarter of a second and measures how far the picture leans; levels it again with a double tap or X; flies
   a short way there and back, once with Shift and once after the up arrow, and looks whether everything is back in its place.

The result is kept while that game's window is open. After "I switched it on" only step 1 runs, and step 3 if it agrees.

## From state to game

| Phone | Sent to Roblox |
| --- | --- |
| Gyro, finger or the Look joystick | hold right mouse and move |
| Crouching, standing on tiptoe | E and Q, and W or S where the camera looks up or down, in short presses |
| Move joystick | W A S D, pulsed so half a push gives about half speed |
| Rise, sink | E, Q |
| Slow, and speeds below 1 | Shift, pulsed where that is not exactly right |
| Speeds above 1 | the up arrow until it flies that fast, where the freecam knows it |
| Leaning the phone | C and Z, held for as long as the angle takes; a double tap now and then to wipe out errors |
| Zoom | mouse wheel, in parts of a notch |
| Freecam | Shift and the letter that the scan found |

Input is only sent while the Roblox window is in front and freecam is on.

## Matching the game

Roblox's freecam runs every turn through a slow spring, so its camera trails about 0.32 s behind the mouse and swings only
two thirds as far on quick back-and-forth moves. The PC sends the mouse ahead by part of what the spring will hold back
(`LeadFilter`), which leaves about 0.17 s in simulation. The full correction would leave less, but it sends many times the
movement forth and back, and a game with an uneven frame rate turns that into jerks.

Turning also slows down as the view narrows. The copies of the freecam that many games carry multiply the mouse by the time
each picture took, so they turn and zoom less at a higher frame rate. `FrameMeter` counts the pictures that differ while
the view moves, and the mouse makes up for it. It is right up to about 100 fps and too low above. Calibration
measures all of it: it spins the camera at a steady rate and watches how long the scenery takes to come round, first at the
normal view and then zoomed in. The result is kept on the PC.
