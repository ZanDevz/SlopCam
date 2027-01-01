# Arsip: AR Walk (jongkok dan jinjit membawa HP)

AR Walk disimpan dulu sejak versi 2.6.1, bersama [Track](ARSIP-TRACK.md), karena masih banyak bug. Tombolnya disembunyikan, tetapi semua kode dan tesnya tetap ada. Yang tersisa di aplikasi adalah mode Joystick.

## Menyalakannya lagi

- Android: `CamViewModel.WALKING = true`
- iPhone: `CamModel.walkOffered = true`
- Keterangan izin kamera (`pair_permission`, dan `NSCameraUsageDescription` di iPhone) harus menyebut AR Walk lagi, karena saat itu kamera juga dipakai untuk mengetahui posisi HP.

Program PC dan protokolnya tidak perlu diubah. Kodenya ada di `WalkTracker.kt`, `WalkTracker.swift`, dan `WalkKeeper.cs`.

## Yang sudah diketahui

- Menurut pemakai, versi 2.6.0 masih banyak bug di HP sungguhan. Bug-nya belum dicatat satu per satu dan belum diperbaiki.
- Jongkok, jinjit, dan Slow di 2.6.0 hanya pernah dites dengan simulasi, belum di game asli.
- Di freecam yang Shift-nya tidak memperlambat, langkah terkecilnya sekitar 30 cm pada 60 fps, jadi jinjit kecil bisa tidak terlihat.
- Versi iPhone-nya belum pernah dicoba di iPhone sungguhan.

## Langkah berikutnya

1. Catat bug-nya satu per satu dengan rekaman layar dan nama game-nya.
2. Jalankan program PC dengan `SLOPCAM_TRACE` berisi nama berkas saat bug-nya terjadi.
