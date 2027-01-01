# Arsip: AR Walk (jongkok dan jinjit membawa HP)

AR Walk tidak ada lagi di aplikasi sejak versi 2.7.0. Versi itu kembali ke kode 2.3.0 karena gyro dan Slow-nya lebih halus, lalu ARCore (Android) dan ARKit (iPhone) dikeluarkan. Yang tersisa adalah joystick dan gyro.

## Di mana kodenya

- Versi terakhirnya ada di tag `v2.6.1`: `WalkTracker.kt`, `WalkTracker.swift`, dan `WalkKeeper.cs`.
- Protokolnya tidak berubah: HP sekarang mengirim 0 di `walkRight`, `walkUp`, dan `walkAhead`.

## Yang sudah diketahui

- Menurut pemakai, versi 2.6.0 masih banyak bug di HP sungguhan. Bug-nya belum dicatat satu per satu dan belum diperbaiki.
- Jongkok, jinjit, dan Slow di 2.6.0 hanya pernah dites dengan simulasi, belum di game asli.
- Di freecam yang Shift-nya tidak memperlambat, langkah terkecilnya sekitar 30 cm pada 60 fps, jadi jinjit kecil bisa tidak terlihat.
- Versi iPhone-nya belum pernah dicoba di iPhone sungguhan.

## Langkah berikutnya

1. Catat bug-nya satu per satu dengan rekaman layar dan nama game-nya.
2. Jalankan program PC dengan `SLOPCAM_TRACE` berisi nama berkas saat bug-nya terjadi.
