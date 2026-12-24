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
        // grows with every GitHub build, so a new APK can replace the old one. The 10_000 floor keeps it above every versionCode an earlier workflow ever produced (monotonic: never lower it).
        versionCode = 10_000 + (System.getenv("GITHUB_RUN_NUMBER")?.toIntOrNull() ?: 1)
        versionName = "2.0.0"
    }
    buildFeatures { buildConfig = true }
    packaging { jniLibs { useLegacyPackaging = true } }   // libcloudflared.so must be unpacked on disk to be run
    // No keystore lives in the repository. Debug builds use the machine's own Android debug key (they are for testing only and are never shipped).
    signingConfigs {
        // production key: only from the environment (GitHub Actions secrets), never from the repository
        System.getenv("MOVEIT_KEYSTORE_FILE")?.takeIf { it.isNotBlank() }?.let { path ->
            create("release") {
                storeFile = file(path)
                storePassword = System.getenv("MOVEIT_KEYSTORE_PASSWORD")
                keyAlias = System.getenv("MOVEIT_KEY_ALIAS")
                keyPassword = System.getenv("MOVEIT_KEY_PASSWORD")
            }
        }
    }
    buildTypes {
        // Signed with the production key when the secrets exist, otherwise left unsigned (an unsigned release is never published).
        release {
            isMinifyEnabled = false
            signingConfig = signingConfigs.findByName("release")
        }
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
    testImplementation("junit:junit:4.13.2")           // JVM unit tests of the pure chat policy (ChatTransportPolicyTest)
}
