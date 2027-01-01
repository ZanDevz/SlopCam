# Memperbarui SlopCam dari VS Code

Buka folder **SlopCam** lewat **File > Open Folder**. Saat VS Code menawarkan ekstensi yang disarankan (C# dan Kotlin), pasang supaya kodenya berwarna dan program PC bisa dijalankan dengan F5.

## Alur tiap kali memperbarui

1. Ubah kodenya.
2. **Terminal > Run Task > SlopCam: Tes semua**. Jangan lanjut kalau ada yang gagal.
3. **SlopCam: Ganti nomor versi**, misalnya 2.1.0. HP hanya mau memperbarui kalau nomornya naik atau sama.
4. **SlopCam: Tes lalu buat rilis**. Hasilnya `release/SlopCam.exe` dan `release/SlopCam.apk`. Tutup dulu SlopCam di PC.
5. **SlopCam: Pasang ke HP lewat USB**, atau kirim APK-nya ke HP.

Pasang PC dan HP bersamaan kalau cara bicaranya berubah (lihat `docs/PROTOCOL.md`).

## Di mana letaknya

| Mau mengubah | Buka |
| --- | --- |
| Gyro, joystick, miring, stabilizer, efek getaran, zoom | `android/app/src/main/java/com/rznteam/slopcam/MotionEngine.kt` |
| Tampilan kamera di HP | `CameraScreen.kt`, `Controls.kt`, dan `ZoomControl.kt` di folder yang sama |
| Pengaturan di HP | `SettingsSheet.kt` |
| Tulisan di HP | `android/app/src/main/res/values-in/strings.xml` (Indonesia) dan `values/strings.xml` (Inggris) |
| Penghubung antara tombol, sensor, dan PC | `CamViewModel.kt` |
| Jendela program PC | `pc/SlopCam.App/MainWindow.xaml` |
| Tombol dan mouse yang dikirim ke Roblox | `pc/SlopCam.Core/InputMapper.cs` |
| Mencari tombol freecam dan fiturnya | `pc/SlopCam.Core/GameScan.cs`, urutannya di `FreecamGate.cs` |
| Mengukur jeda gambar game saat melacak | `pc/SlopCam.Core/Lateness.cs`, dipakai oleh `FollowControl.cs` |
| Memiringkan kamera game | `pc/SlopCam.Core/RollKeeper.cs` |
| Daftar HP yang boleh menyambung | `pc/SlopCam.Core/DeviceBook.cs` |
| Mengetahui kamera game sedang melihat seberapa tinggi | `pc/SlopCam.Core/PitchKeeper.cs` |
| Mengenali benda yang dilacak | `pc/SlopCam.Core/ObjectTracker.cs` |
| Cara kamera mengejar benda itu | `pc/SlopCam.Core/FollowControl.cs`, dihubungkan oleh `ObjectFollower.cs` |
| Gambar langsung ke HP | `pc/SlopCam.Core/VideoPipeline.cs` |
| Foto | `pc/SlopCam.Core/ClipStudio.cs`, kemiringannya di `Tilt.cs`, filternya di `Look.cs` |
| Aplikasi iPhone | `ios/SlopCam`, nama berkasnya sama dengan yang di Android |

`MotionEngine.kt` dan `MotionEngine.swift` harus selalu sama hitungannya. Begitu juga `Tilt.kt`, `Tilt.swift`, dan `Tilt.cs`, serta filter foto di `PhotoLook.kt`, `PhotoLook.swift`, dan `Look.cs`.

## Mencoba tanpa Roblox

`pc/TestBench` punya game contoh dan HP tiruan. Bangun sekali, lalu pilih:

```powershell
dotnet build pc/TestBench -c Release
```

| Perintah | Isinya |
| --- | --- |
| `TestBench --check laporan.txt` | Semua fitur dari awal sampai akhir. **Membuka jendela dan menggerakkan mouse sungguhan** |
| `TestBench --track laporan.txt` | Melacak mobil di game contoh, sekitar 45 detik. **Juga menggerakkan mouse sungguhan** |
| `TestBench --gate laporan.txt` | Mencari freecam di game cepat, lambat, dan yang tidak punya, sekitar 2 menit. **Juga menggerakkan mouse sungguhan** |
| `TestBench --track-dry laporan.txt` | 20 simulasi pelacakan tanpa jendela dan tanpa mouse |
| `TestBench --boxes gambar.raw lebar tinggi daftar.txt laporan.txt` | Menilai kotak di sekeliling benda yang diketuk, dengan gambar dari game sungguhan |
| `TestBench --track-film film.raw lebar tinggi mulai x y jumlah laporan.txt` | Menjalankan pelacak pada film dari game sungguhan |
| `TestBench --scan-dry laporan.txt` | Simulasi pencarian freecam di banyak jenis game |

## Alat yang dipakai

- .NET SDK 10 atau lebih baru, dan ffmpeg
- JDK 17 dan Android SDK. Letaknya ditulis di `android/local.properties`, yang hanya untuk komputer ini:

  ```properties
  sdk.dir=C\:/lokasi/sdk
  slopcam.jdk=C\:/lokasi/jdk
  slopcam.key=C\:/lokasi/kunci.properties
  ```

**Kunci tanda tangan** ada di luar proyek ini dan tidak boleh diunggah. Simpan cadangannya: tanpa kunci itu, SlopCam yang sudah terpasang di HP orang tidak bisa diperbarui lagi.
