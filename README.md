# SlopCam

**HP-mu jadi kamera sinematik untuk freecam Roblox.** Gambar game tampil di HP. Putar HP-nya, kamera di game ikut berputar.

[English](README.en.md)

| Sebelum freecam | Live | AR Walk | Foto dan filter | Efek |
| --- | --- | --- | --- | --- |
| ![](docs/images/freecam.png) | ![](docs/images/live.png) | ![](docs/images/arwalk.png) | ![](docs/images/photo.png) | ![](docs/images/effects.png) |

*Tampilan aplikasi Android. Gambar di dalamnya dari game contoh milik proyek ini. Lihat juga [pencarian freecam](docs/images/scan.png), [bentuk kotak](docs/images/square.png), [horizontal](docs/images/horizontal.png), dan [pengaturan](docs/images/settings.png).*

- Aplikasi sungguhan di PC dan HP, tanpa browser dan tanpa HTTPS
- **Scan dulu, baru freecam**: SlopCam mencoba tombol yang biasa dipakai game (Shift+P, Shift+Z, Shift+X, dan lainnya), lalu mengecek apakah freecam-nya bisa miring, terbang lebih cepat atau pelan, dan seberapa lembut geraknya. Itu butuh sekitar 15 detik, sekali tiap game dibuka. Freecam-nya kamu nyalakan sendiri? Tekan **Sudah menyala**, dan SlopCam memeriksanya dengan menggoyang kamera sedikit
- Kontrol baru terbuka setelah freecam menyala, jadi kursor dan pemainmu tidak pernah bergerak sendiri
- **Dua mode, dipilih di atas gambar.** **Joystick**: terbang dengan joystick, menoleh dengan gyro. **AR Walk**: jongkok dan jinjit membawa HP, dan kamera game ikut turun dan naik sejauh itu, sambil menoleh persis sejauh HP. Untuk berjalan tetap pakai joystick. Tombol **Height** (0,5× sampai 3×) mengatur seberapa jauh naik-turunnya. Android memakai ARCore, iPhone memakai ARKit dengan LiDAR kalau ada. Gambar dari kamera HP tidak pernah keluar dari HP
- **Device Scan** saat aplikasi dibuka: memeriksa gyro, sensor miring, ARCore atau ARKit, dan kamera kedalaman (ToF atau LiDAR). Kalau HP tidak mendukung AR Walk, mode itu terkunci dan Joystick tetap bisa dipakai
- **Satu joystick** untuk bergerak jauh; arah pandang dari HP-mu sendiri. Kalau gyro mati, muncul joystick kedua untuk memutar kamera
- **Gyro**: HP tegak berarti kamera lurus ke depan, seperti kamera sungguhan. Tombol **Gyro On/Off** ada di atas. Tanpa gyro pun semuanya bisa dipakai
- **Tilt**: miringkan HP, dan kamera game ikut miring, sampai terbalik sekalipun. Kalau freecam game itu tidak bisa miring, SlopCam memiringkan gambarnya
- **Center**: kamera kembali lurus ke cakrawala
- **Stabilizer**: getaran tangan tidak ikut terlihat
- **Slow**: terbang, memutar kamera, serta jongkok dan jinjit jadi pelan. Kecepatan biasa dan pelannya bisa diatur sendiri
- **Foto** dengan sembilan filter: Vivid, Dramatic, Mono, Silvertone, Noir, dan lainnya. Hasilnya dikirim ke galeri HP
- Zoom halus dari .5× sampai 5×: ketuk lensa, geser roda zoom, atau cubit. Zoom dari mouse PC ikut tampil di HP
- Efek getaran: **Handheld**, **Walk** (hanya saat bergerak), dan **Car**, ditambah **Dolly zoom**
- **Daftar HP di PC**: nama dan alamat IP setiap HP yang pernah memindai kode. Tekan **Remove**, dan HP itu tidak bisa menyambung lagi sampai memindai kode baru
- Bentuk gambar: vertikal, horizontal, kotak, atau Auto yang mengikuti jendela Roblox di PC
- **Ultra** di Live Quality dan Photo Quality: setajam gambar game di PC. Selama freecam menyala, jendela Roblox dibuat tegak dan setinggi layar, lalu ukurannya dikembalikan. Di layar 1440p potongan tegaknya jadi sekitar 765×1360 piksel; dari jendela biasa 1464×927 hanya 521×927
- Untuk HP biasa sampai kencang: **Auto** memilih kualitas yang sanggup diputar HP-mu. Fitur yang tidak didukung diberi tanda **Device Not Supported**

Begitu freecam menyala, kamera menoleh ke samping lalu kembali, sekitar satu detik. Itu disengaja: game tidak memberi tahu arah kameranya, jadi SlopCam melihatnya dari gambar. Di freecam lama, kamera menunduk ke tanah sebentar.

## Status

| Bagian | Keadaan |
| --- | --- |
| Program PC | Dites di satu PC Windows 11 |
| Aplikasi Android 10+ | Kode sambungan dan geraknya sudah mengendalikan freecam asli Roblox di Roblox Studio: 55 fps, dan kamera mengikuti gerakan. Jedanya sekarang sekitar 0,17 detik menurut simulasi, supaya gerakannya halus saat fps game naik-turun. Paling pas dengan Maximum Frame Rate 60 di pengaturan Roblox. Di satu HP fisik (Android 16, WiFi 2,4 GHz), gambarnya sekitar 52 fps tanpa crash. **Foto belum dipastikan sampai ke galeri HP fisik.** |
| Aplikasi iPhone (iOS 16+) | Dibangun oleh GitHub, dan tesnya lulus di simulator. **Belum pernah dicoba di iPhone sungguhan.** Cara memasangnya ada di halaman [Releases](https://github.com/ZanDevz/SlopCam/releases). |

AR Walk, Center, dan arah kamera sudah dites dengan freecam terbaru Roblox di Roblox Studio, dengan gerakan HP tiruan. Dalam simulasi, kamera turun dan naik sejauh HP dengan selisih beberapa sentimeter. Di freecam yang Shift-nya tidak memperlambat, langkah terkecilnya sekitar 30 cm pada 60 fps, jadi jinjit kecil bisa tidak terlihat. Fitur mengikuti benda (Track) disimpan dulu; lihat [docs/ARSIP-TRACK.md](docs/ARSIP-TRACK.md).

Encoder AMD dan Intel, dan game milik orang lain, belum diuji. Kalau ada yang tidak beres, buka issue.

## Yang dibutuhkan

- Windows 10 atau 11 64-bit
- HP Android 10 atau lebih baru. HP tanpa gyro juga bisa
- PC dan HP di WiFi yang sama (5 GHz jauh lebih lancar; PC paling baik pakai kabel LAN)
- ffmpeg, dipakai untuk mengambil gambar game:

  ```powershell
  winget install yt-dlp.FFmpeg
  ```

- Game yang menyediakan freecam. Freecam bawaan Roblox (Shift+P) hanya aktif untuk pemilik dan editor game itu, jadi di game orang lain bergantung pada pembuat game-nya.

## Cara pakai

1. Buka `SlopCam.exe` di PC. Kalau Windows Firewall bertanya, pilih **Izinkan**, termasuk untuk jaringan publik kalau WiFi-mu berstatus publik.
2. Pasang `SlopCam.apk` di HP. Android akan minta izin memasang dari sumber ini. Kalau masih ada Magic Cam (versi lama), hapus dulu.
3. Buka SlopCam di HP, lalu pindai kode QR di jendela PC. Cukup sekali.
4. Buka Roblox, masuk ke game, lalu **klik jendela Roblox**. Kendali hanya dikirim selama Roblox ada di depan.
5. Ketuk **Nyalakan freecam** di HP. SlopCam mencoba tombol freecam satu per satu dan mengecek fiturnya, biasanya sekitar 10 detik, paling lama semenit. Kamera akan bergerak sendiri, jadi jangan sentuh mouse dulu.
6. Buka Pengaturan di HP dan ketuk **Auto Calibrate**. Kamera berputar sendiri sekitar 6 detik. Lakukan sekali untuk tiap game.

PC dan HP harus memakai versi SlopCam yang sama.

**Ctrl+F8** di PC mematikan kendali dari HP kapan saja.

## Kalau ada masalah

| Masalah | Coba ini |
| --- | --- |
| PC tidak terjangkau | Pastikan WiFi-nya sama dan bukan WiFi tamu, lalu izinkan SlopCam di Windows Firewall |
| Gambar ada, kamera diam | Klik jendela Roblox, lalu pastikan freecam sudah menyala |
| "Freecam tidak ketemu di game ini" | Game itu tidak menyediakannya, atau memakai tombol lain. Nyalakan sendiri di PC, lalu ketuk **Sudah menyala**. Kalau tetap tidak terbaca padahal kamu yakin, ketuk **Tetap pakai** |
| "Tidak mengenali HP ini lagi" | HP-nya sudah di-Remove dari daftar di PC. Pindai kode QR yang baru |
| Kontrol di HP redup | Freecam belum menyala. Ketuk **Nyalakan freecam** |
| Foto belum ada di galeri | Biarkan aplikasi terbuka sebentar sampai terkirim. Foto juga tersimpan di folder Videos\SlopCam di PC |
| Kamera hanya bergerak, tidak berputar | Nyalakan **Hold Right Click** di Pengaturan |
| Kamera berputar terlalu jauh atau kurang | Ulangi **Auto Calibrate** dengan freecam menyala, di tempat yang pemandangannya jelas |
| Benda yang dilacak lepas | Gambar kotak di sekeliling bendanya, bukan hanya mengetuknya. Benda yang besar dan warnanya berbeda dari sekitarnya paling mudah diikuti. Jalankan juga **Auto Calibrate** untuk game itu |
| Kalibrasi gagal | Pastikan freecam menyala dan Roblox ada di depan. Tanpa kalibrasi, SlopCam memakai angka freecam standar |
| Gambar berhenti sekitar 1 detik, kira-kira tiap menit | WiFi-nya yang diam sejenak. Pindahkan HP ke WiFi 5 GHz, atau pakai kabel LAN untuk PC |
| Gambar tersendat | Pakai WiFi 5 GHz dan dekati router. SlopCam menurunkan Mbps sendiri saat WiFi melemah; kalau masih kurang, pilih **Saver** di Pengaturan. Kabel LAN untuk PC paling membantu |

## Batasannya

- Tidak ada tombol rekam di HP. Untuk merekam, pakai perekam layar di HP atau PC
- Zoom paling lebar .5×, bukan 1/3×, karena Roblox membatasi sudut pandang kamera di 120°
- Efek getaran hanya ada di gambar HP dan foto, tidak di jendela Roblox
- Satu HP sekaligus untuk satu PC
- SlopCam mencoba Shift ditambah 18 huruf yang umum. Game dengan tombol lain harus dinyalakan manual.

## Keamanan dan privasi

- Hanya bekerja di jaringan lokalmu. Tidak ada akun, server, iklan, atau pelacak.
- Gambar dan kendali dienkripsi dengan kunci baru di setiap sambungan, dan paket palsu atau rekaman paket lama ditolak. HP tanpa kode QR dari PC-mu ditolak, dan tiap kode hanya berlaku untuk satu HP. Jangan tampilkan kode QR itu di video atau siaran; kalau terlanjur, tekan **Buat kode baru**.
- SlopCam mengirim gerakan mouse dan tombol lewat Windows, seperti mouse biasa. Ia tidak membaca memori Roblox dan tidak mengubah berkasnya. Aturan tiap game tetap berlaku, jadi periksa dulu.
- Aplikasi HP hanya mau menyambung ke alamat jaringan lokal, dan bertanya dulu kalau kode datang dari luar aplikasi.
- SlopCam tahu freecam menyala dengan menggoyang kamera sedikit dan melihat gambarnya, karena memori Roblox tidak dibaca.
- Selama HP terhubung, program PC membaca roda mouse dan gerak naik-turunnya, supaya zoom dan arah kamera tetap cocok. Tombol mouse dan keyboard tidak direkam: hanya dilihat apakah Shift dan huruf freecam game itu sedang ditekan.
- `SlopCam.exe` tidak ditandatangani, jadi Windows SmartScreen bisa memberi peringatan. Kalau ragu, bangun sendiri dari kode ini.

## Membangun sendiri

**Program PC** (Visual Studio 2026 atau .NET SDK 10 ke atas):

```powershell
dotnet publish pc/SlopCam.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o release
```

**Aplikasi Android** (Android Studio, atau JDK 17 dan Android SDK saja): buka folder `android`, lalu pilih Build > Generate App Bundles or APKs, atau jalankan `./gradlew :app:assembleRelease`. Tanpa kunci sendiri, APK ditandatangani dengan kunci debug komputermu. Untuk memakai kunci sendiri, tulis `slopcam.key=C\:/lokasi/kunci.properties` di `android/local.properties`; berkas itu berisi `storeFile`, `password`, dan `keyAlias`.

**Aplikasi iPhone** hanya bisa dibangun di macOS. Tanpa Mac, GitHub melakukannya: unduh `SlopCam-unsigned.ipa` dari halaman [Releases](https://github.com/ZanDevz/SlopCam/releases), atau `SlopCam-iOS-unsigned` dari tab **Actions**. Berkas IPA itu belum ditandatangani, jadi pasang dengan [Sideloadly](https://sideloadly.io) atau [AltStore](https://altstore.io) memakai Apple ID-mu sendiri. Dengan Apple ID gratis, pemasangannya harus diperbarui tiap 7 hari. Di Mac:

```bash
brew install xcodegen && cd ios && xcodegen && open SlopCam.xcodeproj
```

**Tes:**

```powershell
dotnet test pc/SlopCam.Tests
```

```powershell
cd android; ./gradlew :app:testDebugUnitTest
```

Mau mengubah SlopCam? Langkahnya di VS Code ada di [docs/PENGEMBANGAN.md](docs/PENGEMBANGAN.md).

`pc/TestBench` berisi game contoh dan HP tiruan untuk menguji semuanya tanpa Roblox. Cara kerja sambungannya ada di [docs/PROTOCOL.md](docs/PROTOCOL.md).

## Kredit

Dibuat dengan vibe coding bersama Claude. Idenya terinspirasi dari [cdidphonecamera](https://github.com/AiRiellz/cdidphonecamera) oleh AiRiellz dan mod kamera HP untuk Assetto Corsa. Kode SlopCam ditulis dari nol, tidak ada yang disalin dari proyek itu.

Pustaka yang dipakai: [QRCoder](https://github.com/codebude/QRCoder) (MIT), [ZXing](https://github.com/zxing/zxing) (Apache 2.0), AndroidX dan Jetpack Compose (Apache 2.0). [FFmpeg](https://ffmpeg.org) dijalankan sebagai program terpisah dan tidak ikut dibagikan.

SlopCam bukan produk Roblox dan tidak berafiliasi dengan Roblox Corporation.

Lisensi: [MIT](LICENSE)
