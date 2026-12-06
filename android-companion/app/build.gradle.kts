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
        versionCode = System.getenv("GITHUB_RUN_NUMBER")?.toIntOrNull() ?: 1   // grows with every GitHub build, so a new APK can replace the old one
        versionName = "2.0.0"
    }
    // ONE fixed key for every build: without it GitHub makes a new random debug key each time and Android refuses to install the new APK over the old app
    signingConfigs {
        getByName("debug") {
            storeFile = file("moveit-debug.jks"); storePassword = "android"; keyAlias = "moveit"; keyPassword = "android"
        }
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
    implementation("com.github.mwiede:jsch:0.2.20")   // reverse SSH tunnel for the public share link (localhost.run)
}
