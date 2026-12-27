# Keep rules for R8. Not used while isMinifyEnabled = false (see build.gradle.kts); ready for the day it is switched on.
# JSch (reverse SSH tunnel) picks its ciphers, key exchanges and signatures by class NAME at run time.
-keep class com.jcraft.jsch.** { *; }
-dontwarn com.jcraft.jsch.**
# zxing-android-embedded (QR scanner)
-keep class com.journeyapps.barcodescanner.** { *; }
-keep class com.google.zxing.** { *; }
-dontwarn com.google.zxing.**
# libcloudflared.so is started as a program, not through JNI; nothing to keep for it.
