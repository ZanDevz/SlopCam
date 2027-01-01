# How the phone and the PC talk

Everything stays on the local network. There is no server, account, browser or HTTPS. All numbers are big-endian.

## Pairing

The QR code holds a link: `slopcam://pair?v=1&h=<ip,ip>&p=47800&k=<key>&n=<PC name>`.
`k` is a random 16-byte secret in base64url. "Make a new code" replaces it, which locks out every phone paired before.

## Connecting (TCP, port 47800)

| From | Bytes |
| --- | --- |
| PC | `SLOP`, version `3`, 16-byte nonce, 65-byte P-256 public key |
| Phone | 16-byte nonce, 65-byte public key, 32-byte proof |
| PC | `1` and its own 32-byte proof, or 33 zero bytes: refused |

A proof is HMAC-SHA256 with the QR secret over a label (`client`, `server`), both nonces, both public keys (PC first) and the shared
Diffie-Hellman value. The same with the label `session` gives the session secret, and HMACs of that with `s2c`, `c2s`, `udp-up` and
`udp-down` give the four AES keys (first 16 bytes); `id` gives the session number (first 4). The public keys are made for one
connection only, so somebody who records the traffic and learns the QR secret later still cannot read it.

The PC handles at most 12 unfinished connections, 2 per device, and shuts out an address for a minute after 8 wrong proofs.

After this, every TCP message is a record: length (`u32`), then AES-128-GCM ciphertext and its 16-byte tag. The nonce is four zero bytes and a counter.

| PC to phone | Content |
| --- | --- |
| 1 frame | key frame flag (`u8`), time (`i64` µs), width, height (`u16`), H.264 in Annex B form. Only when UDP does not get through |
| 2 status | JSON: `video`, `gameFound`, `focused`, `inputEnabled`, `encoder`, `calibration`, `calibrated`, `freecam` (`off`, `checking`, `on`, `missing`), `recording` (`off`, `starting`, `recording`), `zoomShift` (doublings that the PC's own mouse wheel added to the phone's zoom; the phone shows the sum), `shown` (width over height of the part of the picture to show), `track` (`off`, `ready`, `following`, `searching`, `lost`), `trackYaw` and `trackPitch` (where the camera looks, counted like the phone's own yaw and pitch). At least every 2 s |
| 4 clip | JSON: `id`, `stage` (`starting`, `recording`, `saving`, `ready`, `failed`), `photo`, `size`, `seconds` |
| 5 chunk | clip id (`u32`), offset (`i64`), data |

| Phone to PC | Content |
| --- | --- |
| 1 settings | JSON: `shape` (`vertical`, `horizontal`, `square`, `auto`), `short` (shorter side), `fps`, `mbps` (the most to use), `clipShort`, `clipFps`, `clipQuality` (0 to 2) |
| 2 alive | empty, every second |
| 3 calibrate | empty |
| 4 record | `1` start, `0` stop |
| 5 photo | empty |
| 6 fetch | clip id (`u32`), bytes already here (`i64`) |
| 7 got | clip id (`u32`): safely in the gallery |
| 8 freecam | `1` turn on, `0` turn off, `2` the user says it is on |
| 9 use TCP | no UDP came through: send the video here |
| 10 track | `0` stop, `1` get ready, `2` follow what is here: middle x, y, width, height (`f32` each, 0 to 1 of the filmed picture). Width and height 0: the PC finds out how large it is |

Clips are recorded on the PC by a second encoder, so the live picture may shrink or break without touching them. The phone asks for the
next part after every 64 KB, and carries on where it stopped after a reconnect.

## Live channel (UDP, same port)

`SC`, kind (`u8`), session (`u32`), sequence (`u32`), ciphertext, 16-byte tag. The 11 bytes in front are authenticated too. The nonce is
`00000001` and the sequence as `u64`. Old, repeated and forged packets are ignored.

| Kind | Direction | Content |
| --- | --- | --- |
| 1 control | up, 120 a second | the state below, 43 bytes |
| 2 report | up, at least every 45 ms | clock (`u32` ms), received, lost, queue in ms (`u16`), key frame wanted (`u8`), count (`u8`), missing sequence numbers (`u32` each, up to 64) |
| 3 video | down | frame (`u32`), part, parts (`u16`), key (`u8`), time (`i64`), sent at (`u32` ms), width, height (`u16`), up to 1180 bytes of H.264 |
| 4 echo | down | the clock of a report, to measure the ping |
| 5 track | down | `1` following or `2` searching (`u8`), then middle x, y, width, height (`f32` each, 0 to 1 of the filmed picture): where the phone draws the frame |

Missing packets are sent again when asked for, for up to 0.7 seconds. Only then does the phone ask for a key frame, which takes the PC most of a second. The PC lowers the bit rate when packets get lost or start to queue, and raises it again later.

| Control field | Type | Meaning |
| --- | --- | --- |
| epoch | `u8` | changes when the phone starts counting from zero again |
| flags | `u16` | 1 aim, 16 hold right mouse |
| yaw, pitch | `f32` | running totals in degrees, not since the last packet. Yaw counts from the start; pitch 0 is 10 degrees below the horizon |
| tilt | `f32` | how far the picture leans, clockwise, in degrees |
| moveX, moveY, moveZ | `f32` | -1 to 1 |
| zoom | `f32` | total zoom in doublings: 0 is 1×, 1 is 2×, -1 is .5× |
| shakeX, shakeY | `f32` | how far the view is moved right and down, in heights of the shown picture |
| room | `f32` | the most that the shake moves it; the picture is enlarged by as much, so that no edge shows |

Tilt and shake never reach the game: most freecams have no key for leaning, and all of them smooth a shake away. The phone does them to its own picture, and the PC to recordings (after they end) and photos. For that, more is filmed than shown; `shown` in the status says which part, by its width over height, is meant to be seen.

Angles and zoom are running totals. A lost packet therefore costs nothing: the next one carries the full answer.
Yaw is sent on as differences: which way is north means nothing. Pitch must agree with the game, which never tells where its camera
looks. So `PitchKeeper` pushes the camera to the ground once when freecam comes on, and from there works out where it is, with the
freecam's spring and its stops at straight up and down. Near those stops it pushes against them again, which wipes out any error.

If no packet arrives for 300 ms, the PC releases every key and mouse button.

## Following an object

The PC does it, because it has the picture first and without loss. A second, small copy of the game's picture (256 pixels on its shorter
side) goes to `ObjectTracker`. It learns a pattern of the object and its colours, and looks for both in every picture. When something
covers the object it searches a wider area, for up to 6 seconds, and then gives up (`lost`).

`FollowControl` knows how the freecam's spring trails behind the mouse, so it can tell the object's own movement from the camera's, and
aims at where the object will be. The mouse still goes through `InputMapper`, so it stops with everything else when Roblox is not in
front, freecam is off or the phone is gone.

Meanwhile the phone's own yaw and pitch are ignored. When following ends, the status says where the camera looks. The phone goes on from
there and raises `epoch`, so the camera does not jump.

## Is freecam on?

No input goes out before freecam is on. Roblox does not tell, and reading its memory is out of the question. But the game hides its own
pointer during freecam. The PC puts the mouse in two places by turns and looks in the picture whether a pointer follows. It only counts
as on when the pointer was seen before Shift+P and is gone after it, twice in a row, with longer looks for games that draw slowly.

## From state to game

| Phone | Sent to Roblox |
| --- | --- |
| Gyro or finger | hold right mouse and move |
| Joystick | W A S D, pulsed so half a push gives about half speed |
| Rise, sink | E, Q |
| Zoom | mouse wheel, in parts of a notch |
| Freecam | Shift + P |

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
