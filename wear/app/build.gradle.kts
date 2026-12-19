import java.io.File
plugins {
    id("com.android.application")
    id("org.jetbrains.kotlin.android")
    id("org.jetbrains.kotlin.plugin.compose")
}

// The version people see and the number that must go up for an update to install (build/mobile.sh passes them:
// -PwearVersion=0.3.1 -PwearBuild=12).
val wearVersion = (findProperty("wearVersion") as String?) ?: "0.3.1"
val wearBuild = ((findProperty("wearBuild") as String?) ?: "1").toInt()

android {
    namespace = "com.azmud.wear"
    compileSdk = 35

    defaultConfig {
        // The Android app's ID: the Wearable Data Layer only links a phone app and a watch app with the same ID and key.
        applicationId = "com.azmud.android"
        minSdk = 30
        targetSdk = 34
        versionCode = wearBuild
        versionName = wearVersion
    }

    // Signed with the Android app's key (the Data Layer needs the same one): ANDROID_KEYSTORE, ANDROID_KEY_ALIAS and
    // ANDROID_KEYSTORE_PASS, as for build/mobile.sh android-publish; otherwise .NET's debug key, which signs the
    // Android app's debug-signed builds.
    signingConfigs {
        create("azmud") {
            val keystore = System.getenv("ANDROID_KEYSTORE")
            if (!keystore.isNullOrEmpty()) {
                storeFile = file(keystore)
                keyAlias = System.getenv("ANDROID_KEY_ALIAS") ?: "azmud"
                storePassword = System.getenv("ANDROID_KEYSTORE_PASS")
                keyPassword = System.getenv("ANDROID_KEYSTORE_PASS")
            } else {
                // Where .NET keeps it: ~/Library/Application Support on a Mac since .NET 8, ~/.local/share before (and on
                // Linux), %LOCALAPPDATA% on Windows. DEBUG_KEYSTORE names it outright.
                val home = System.getProperty("user.home")
                val candidates = listOfNotNull(
                    System.getenv("DEBUG_KEYSTORE"),
                    "$home/Library/Application Support/Xamarin/Mono for Android/debug.keystore",
                    "$home/.local/share/Xamarin/Mono for Android/debug.keystore",
                    System.getenv("LOCALAPPDATA")?.let { "$it/Xamarin/Mono for Android/debug.keystore" },
                )
                storeFile = file(candidates.firstOrNull { File(it).isFile } ?: candidates[1])
                keyAlias = "androiddebugkey"
                storePassword = "android"
                keyPassword = "android"
            }
        }
    }

    buildTypes {
        debug {
            signingConfig = signingConfigs.getByName("azmud")
        }
        release {
            isMinifyEnabled = false
            signingConfig = signingConfigs.getByName("azmud")
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
    kotlinOptions {
        jvmTarget = "17"
    }
    // Built from the command line for sideloading: lint's checks (Play Store rules among them) don't stop the build.
    lint {
        abortOnError = false
        checkReleaseBuilds = false
    }
    buildFeatures {
        compose = true
        buildConfig = true
    }
}

dependencies {
    val composeBom = platform("androidx.compose:compose-bom:2024.12.01")
    implementation(composeBom)
    implementation("androidx.compose.foundation:foundation")
    implementation("androidx.compose.ui:ui")
    implementation("androidx.activity:activity-compose:1.9.3")
    implementation("androidx.wear.compose:compose-foundation:1.4.0")
    implementation("androidx.wear.compose:compose-navigation:1.4.0")
    implementation("androidx.wear:wear-input:1.1.0")
    implementation("com.google.android.gms:play-services-wearable:19.0.0")
    implementation("org.jetbrains.kotlinx:kotlinx-coroutines-android:1.9.0")
    // The tile (AzmudTileService): the tick counting down, the vitals and Level Up, from the watch face.
    implementation("androidx.wear.tiles:tiles:1.4.1")
    implementation("androidx.wear.protolayout:protolayout:1.2.1")
    implementation("androidx.wear.protolayout:protolayout-expression:1.2.1")
    implementation("com.google.guava:guava:33.3.1-android")
}
