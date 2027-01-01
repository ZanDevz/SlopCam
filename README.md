# SlopCam

**HP-mu jadi kamera sinematik untuk freecam Roblox.** Gambar game tampil di HP. Putar HP-nya, kamera di game ikut berputar.

[English](README.en.md)

| Sebelum freecam | Video | Melacak benda | Merekam dan zoom | Efek |
| --- | --- | --- | --- | --- |
| ![](docs/images/freecam.png) | ![](docs/images/video.png) | ![](docs/images/tracking.png) | ![](docs/images/recording.png) | ![](docs/images/effects.png) |

*Tampilan aplikasi Android. Gambar di dalamnya dari game contoh milik proyek ini. Lihat juga [bentuk kotak](docs/images/square.png), [horizontal](docs/images/horizontal.png), dan [mode foto](docs/images/photo.png).*

- Aplikasi sungguhan di PC dan HP, tanpa browser dan tanpa HTTPS
- Pakai gyro, atau geser dengan jari kalau HP tidak punya gyro. HP tegak berarti kamera lurus ke depan, seperti kamera sungguhan. Lebih suka memegangnya rebah? Ketuk **Tengah**, dan posisi itu jadi lurus
- Begitu freecam menyala, kamera menunduk ke tanah sekitar satu detik lalu naik lagi. Itu disengaja: game tidak memberi tahu arah kameranya, jadi SlopCam mencarinya dulu. Tunggu sampai selesai
- Kontrol baru terbuka setelah freecam menyala, jadi kursor dan pemainmu tidak pernah bergerak sendiri
- **Belok**: geser kendali kemudi di kiri bawah dan kamera berbelok halus, tanpa memutar badan. Sambil berjalan, jalurnya melengkung
- **Lacak benda**: ketuk tombol lacak, lalu ketuk mobil atau pemain di gambar. Kamera menjaganya tetap di tengah. Kalau tertutup sebentar, SlopCam mencarinya lagi
- **Jalan pelan**: hanya jalannya yang melambat, putarannya tetap normal
- **Ikut miring**: miringkan HP, gambarnya ikut miring di layar HP, di video, dan di foto. Jendela Roblox di PC tetap tegak, karena freecam kebanyakan game tidak punya tombol miring. Tombol **Luruskan** mengembalikannya tepat ke 0°. Getaran (**Genggam**, **Jalan kaki**, **Mobil**, **Benturan**) bekerja dengan cara yang sama
- **Zoom dari mouse PC** ikut tampil di HP. Untuk itu program PC membaca roda mouse selama HP terhubung, dan gerak naik-turunnya supaya kamera tetap lurus kalau mouse tersenggol. Tombol mouse dan keyboard tidak pernah dibaca, dan tidak ada yang disimpan
- Bentuk video: vertikal, horizontal, kotak, atau Auto yang mengikuti jendela Roblox di PC
- Aplikasinya tegak, dengan mode **Video** (galeri, joystick, rekam) dan **Foto** (rana di tengah)
- Zoom halus dari .5× sampai 5×: ketuk lensa, geser roda zoom, atau cubit
- Efek getaran: genggam (melayang pelan seperti dipegang tangan), jalan kaki (naik turun di tiap langkah, hanya saat bergerak), dan mobil (suspensi dan jalan, condong saat menikung). Ada juga benturan dan dolly zoom
- Rekaman dibuat di PC dengan kualitas penuh, lalu dikirim ke galeri HP. WiFi lemah tidak membuatnya buram atau berhenti
- Untuk HP biasa sampai kencang: **Auto** memilih kualitas yang sanggup diputar HP-mu. Fitur yang tidak didukung diberi tanda **Device Not Supported**

## Status

| Bagian | Keadaan |
| --- | --- |
| Program PC | Dites di satu PC Windows 11 |
| Aplikasi Android 10+ | Kode sambungan dan geraknya sudah mengendalikan freecam asli Roblox di Roblox Studio: 55 fps, dan kamera mengikuti gerakan. Jedanya sekarang sekitar 0,17 detik menurut simulasi, supaya gerakannya halus saat fps game naik-turun. Paling pas dengan Maximum Frame Rate 60 di pengaturan Roblox. Di satu HP fisik (Android 16, WiFi 2,4 GHz), gambarnya sekitar 52 fps tanpa crash. **Rekaman dan foto belum dipastikan sampai ke galeri HP fisik.** |
| Aplikasi iPhone (iOS 16+) | Kodenya lengkap, tetapi **belum pernah dibangun atau dijalankan**, karena butuh Mac. Lihat di bawah. |

Pelacakan benda baru diuji di game contoh milik proyek ini: mobilnya rata-rata meleset sekitar 1° dari tengah. Benda kecil, atau yang warnanya mirip sekitarnya, lebih mudah lepas.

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
5. Ketuk **Nyalakan freecam** di HP, atau tekan Shift+P di PC. SlopCam menggoyang kursor sekitar 3 detik untuk memeriksa apakah freecam benar-benar menyala. Jangan sentuh mouse dulu.
6. Buka Pengaturan di HP dan ketuk **Kalibrasi otomatis**. Kamera berputar sendiri sekitar 6 detik. Lakukan sekali untuk tiap game.

PC dan HP harus memakai versi SlopCam yang sama.

**Ctrl+F8** di PC mematikan kendali dari HP kapan saja.

## Kalau ada masalah

| Masalah | Coba ini |
| --- | --- |
| PC tidak terjangkau | Pastikan WiFi-nya sama dan bukan WiFi tamu, lalu izinkan SlopCam di Windows Firewall |
| Gambar ada, kamera diam | Klik jendela Roblox, lalu pastikan freecam sudah menyala |
| "Game ini tidak membuka freecam" | Game itu tidak menyediakannya, atau memakai tombol lain. Kalau freecam-nya sudah kamu nyalakan sendiri, ketuk **Freecam-ku sudah menyala** |
| Kontrol di HP redup | Freecam belum menyala. Ketuk **Nyalakan freecam** |
| Rekaman belum ada di galeri | Biarkan aplikasi terbuka sampai angka persennya selesai. Rekaman juga tersimpan di folder Videos\SlopCam di PC |
| Kamera hanya bergerak, tidak berputar | Nyalakan **Tahan klik kanan** di Pengaturan |
| Kamera berputar terlalu jauh atau kurang | Ulangi **Kalibrasi otomatis** dengan freecam menyala, di tempat yang pemandangannya jelas |
| Benda yang dilacak lepas | Gambar kotak di sekeliling bendanya, bukan hanya mengetuknya. Benda yang besar dan warnanya berbeda dari sekitarnya paling mudah diikuti. Jalankan juga **Kalibrasi otomatis** untuk game itu |
| Kalibrasi gagal | Pastikan freecam menyala dan Roblox ada di depan. Tanpa kalibrasi, SlopCam memakai angka freecam standar |
| Gambar berhenti sekitar 1 detik, kira-kira tiap menit | WiFi-nya yang diam sejenak. Pindahkan HP ke WiFi 5 GHz, atau pakai kabel LAN untuk PC |
| Gambar tersendat | Pakai WiFi 5 GHz dan dekati router. SlopCam menurunkan Mbps sendiri saat WiFi melemah; kalau masih kurang, pilih **Hemat** di Pengaturan. Kabel LAN untuk PC paling membantu |

## Batasannya

- Rekaman tidak bersuara
- Zoom paling lebar .5×, bukan 1/3×, karena Roblox membatasi sudut pandang kamera di 120°
- Miring dan getaran hanya ada di gambar (HP, video, foto), tidak di jendela Roblox. Rekaman yang miring atau bergetar butuh waktu simpan sekitar dua kali durasinya
- Satu HP untuk satu PC
- Tombolnya mengikuti freecam standar Roblox. Game dengan freecam buatan sendiri bisa memakai tombol lain.

## Keamanan dan privasi

- Hanya bekerja di jaringan lokalmu. Tidak ada akun, server, iklan, atau pelacak.
- Gambar dan kendali dienkripsi dengan kunci baru di setiap sambungan, dan paket palsu atau rekaman paket lama ditolak. HP tanpa kode QR dari PC-mu ditolak. Jangan tampilkan kode QR itu di video atau siaran; kalau terlanjur, tekan **Buat kode baru**.
- SlopCam mengirim gerakan mouse dan tombol lewat Windows, seperti mouse biasa. Ia tidak membaca memori Roblox dan tidak mengubah berkasnya. Aturan tiap game tetap berlaku, jadi periksa dulu.
- Aplikasi HP hanya mau menyambung ke alamat jaringan lokal, dan bertanya dulu kalau kode datang dari luar aplikasi.
- SlopCam menebak freecam menyala dari kursor game yang hilang dari layar, karena memori Roblox tidak dibaca.
- `SlopCam.exe` tidak ditandatangani, jadi Windows SmartScreen bisa memberi peringatan. Kalau ragu, bangun sendiri dari kode ini.

## Membangun sendiri

**Program PC** (Visual Studio 2026 atau .NET SDK 10 ke atas):

```powershell
dotnet publish pc/SlopCam.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o release
```

**Aplikasi Android** (Android Studio, atau JDK 17 dan Android SDK saja): buka folder `android`, lalu pilih Build > Generate App Bundles or APKs, atau jalankan `./gradlew :app:assembleRelease`. Tanpa kunci sendiri, APK ditandatangani dengan kunci debug komputermu. Untuk memakai kunci sendiri, tulis `slopcam.key=C\:/lokasi/kunci.properties` di `android/local.properties`; berkas itu berisi `storeFile`, `password`, dan `keyAlias`.

**Aplikasi iPhone** hanya bisa dibangun di macOS. Tanpa Mac, GitHub bisa melakukannya: unggah proyek ini ke GitHub, buka tab **Actions**, pilih **iOS**, lalu unduh `SlopCam-iOS-unsigned`. Berkas IPA itu belum ditandatangani, jadi pasang dengan [Sideloadly](https://sideloadly.io) atau [AltStore](https://altstore.io) memakai Apple ID-mu sendiri. Dengan Apple ID gratis, pemasangannya harus diperbarui tiap 7 hari. Di Mac:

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
