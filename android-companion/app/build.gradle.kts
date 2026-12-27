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
        // On a release run (tag build or MOVEIT_REQUIRE_SIGNING=true) a missing or incomplete signing setup FAILS the build, see the check below.
        release {
            // R8 stays OFF on purpose for 2.0.0: this APK is sideloaded (GitHub Releases, not Google Play), the release was never run with R8 on a real phone,
            // and JSch (loads its algorithms by name), zxing and the cloudflared JNI library would all need testing with shrinking on.
            // To try it later: set this to true and keep proguard-rules.pro (keep rules for JSch and zxing are already there), then QA every screen.
            isMinifyEnabled = false
            proguardFiles(getDefaultProguardFile("proguard-android-optimize.txt"), "proguard-rules.pro")
            signingConfig = signingConfigs.findByName("release")
        }
    }
    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
    kotlinOptions { jvmTarget = "17" }
}

// A release must never be built unsigned or with a half-set key. Releases set MOVEIT_REQUIRE_SIGNING=true (android-companion.yml) or run on a tag.
gradle.taskGraph.whenReady {
    val releaseRequested = allTasks.any { it.name == "assembleRelease" || it.name == "bundleRelease" }
    val required = System.getenv("MOVEIT_REQUIRE_SIGNING") == "true" || System.getenv("GITHUB_REF_TYPE") == "tag"
    if (releaseRequested && required) {
        val missing = listOf("MOVEIT_KEYSTORE_FILE", "MOVEIT_KEYSTORE_PASSWORD", "MOVEIT_KEY_ALIAS", "MOVEIT_KEY_PASSWORD")
            .filter { System.getenv(it).isNullOrBlank() }
        if (missing.isNotEmpty()) throw GradleException("Release signing is required but these are not set: " + missing.joinToString(", "))
        val ks = file(System.getenv("MOVEIT_KEYSTORE_FILE"))
        if (!ks.isFile) throw GradleException("Release signing is required but the keystore file does not exist: $ks")
    }
}

dependencies {
    implementation("com.journeyapps:zxing-android-embedded:4.3.0")
    implementation("com.github.mwiede:jsch:0.2.20")   // reverse SSH tunnel for the public share link (localhost.run)
    testImplementation("junit:junit:4.13.2")           // JVM unit tests
}
