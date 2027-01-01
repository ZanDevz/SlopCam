# Arsip: Track (mengikuti benda)

Track disimpan dulu sejak versi 2.2.1. Tombolnya disembunyikan, tetapi semua kode dan tesnya tetap ada dan tetap ikut dites.

## Menyalakannya lagi

- Android: `CamViewModel.TRACKING = true`
- iPhone: `CamModel.trackingOffered = true`

Program PC tidak perlu diubah. Kodenya ada di `ObjectTracker.cs`, `ObjectFollower.cs`, `FollowControl.cs`, `Lateness.cs`, dan `CameraPath.cs`.

## Yang sudah diketahui

- Di game asli, kamera berayun di sekitar mobil yang diam.
- Sebabnya: freecam Roblox memutar kamera per gambar. Batas fps game itu 240, sedangkan layar hanya menampilkan 164 gambar per detik, jadi SlopCam tidak bisa menghitung fps yang sebenarnya. Kamera hanya berputar sekitar 0,5 kali dari yang diminta, dan gambarnya terlambat sekitar 0,15 detik.
- `Lateness` sekarang mengukur keduanya. Pada log dari game asli, ia menemukan 0,52 kali dan 155 ms dalam 1,7 detik.
- Koreksi itu **belum dicoba di game asli**, baru di tes dan simulasi.

## Langkah berikutnya

1. Nyalakan tombolnya, lalu coba pada mobil yang diam, mobil yang jalan, dan mobil kembar.
2. Jalankan program PC dengan `SLOPCAM_TRACE` berisi nama berkas, lalu cari baris `see` dan `the game turns`.
3. Ulangi `TestBench --track-dry`, dan lihat angka "on something else".
