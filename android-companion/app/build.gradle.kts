plugins {
    id("com.android.application")
    id("org.jetbrains.kotlin.android")
}

android {
    namespace = "com.moveit.companion"
    compileSdk = 34
    defaultConfig {
        applicationId = "com.moveit.companion"
        minSdk = 24
        targetSdk = 34
        versionCode = 1
        versionName = "1.4.0"
    }
    buildTypes {
        // Debug-signed on purpose: the APK is handed out by the user's own laptop (sideload), not by the Play Store.
        release { isMinifyEnabled = false }
    }
    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
    kotlinOptions { jvmTarget = "17" }
}

dependencies {
    implementation("com.journeyapps:zxing-android-embedded:4.3.0")
}
