CARRY SURVIVOR - RUBAH DAN KUCING

Rubah_CarrySurvivor.fbx dan Kucing_CarrySurvivor.fbx berisi mesh, rig revisi, dan dua klip masing-masing.

Animations/Rubah_CarrySurvivor_Pickup.anim: mengambil dari bawah, menunduk, lalu mengangkat ke pundak; 4 detik, 24 fps, sekali putar.
Animations/Rubah_CarrySurvivor_Hold.anim: menahan survivor di pundak; 2 detik, 24 fps, loop.
Animations/Kucing_CarrySurvivor_Pickup.anim: 4 detik, 24 fps, sekali putar.
Animations/Kucing_CarrySurvivor_Hold.anim: 2 detik, 24 fps, loop.

Gunakan tiap klip pada model CarrySurvivor karakter yang sama. Rig Generic, scale import 1, root motion dibake ke pose. Tulang deformasi tambahan Rubah sudah dibake ke animasi FBX. Pickup akhir dan Hold awal, serta awal/akhir Hold, sudah diverifikasi cocok di Unity.

Rig gameplay lama memakai metarig.009 dan CharacterModelAnimatorMirror. Klip ini memakai Rubah_CarrySurvivor_Rig / Kucing_CarrySurvivor_Rig. Mengaktifkan klip di gameplay memerlukan penyesuaian binding/controller, tulang helper dan event kontak Pickup_Grab (frame sumber 41, waktu 1.6667 detik). Belum ada perubahan pada controller/prefab/scene gameplay.

Material URP ada di Materials; permukaan bertekstur memakai Render Face Both agar permukaan dalam pakaian/helm terbaca. Tekstur menggunakan aset karakter yang sudah ada dalam project.

Validasi 2026-12-01: 4 klip, 0 binding hilang, transisi dan loop tanpa selisih pose; 23 skinned mesh Rubah dan 20 Kucing. Mesh/rig sumber Blender tidak diubah oleh proses ekspor.
