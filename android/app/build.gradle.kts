import java.util.Properties

plugins {
    id("com.android.application")
    id("org.jetbrains.kotlin.plugin.compose")
}

// The signing key stays outside the project: local.properties says where (slopcam.key=C:/.../slopcam-kunci.properties).
val local = Properties().apply { rootProject.file("local.properties").takeIf { it.exists() }?.reader()?.use(::load) }
val signing = local.getProperty("slopcam.key")?.let(::file)?.takeIf { it.exists() }?.let { f -> Properties().apply { f.reader().use(::load) } }

android {
    namespace = "com.rznteam.slopcam"
    compileSdk = 36
    defaultConfig {
        applicationId = "com.rznteam.slopcam"
        minSdk = 29
        targetSdk = 36
        versionCode = 10
        versionName = "2.5.0"
    }
    signingConfigs {
        if (signing != null) create("rzn") {
            storeFile = file(signing.getProperty("storeFile"))
            storePassword = signing.getProperty("password")
            keyAlias = signing.getProperty("keyAlias")
            keyPassword = signing.getProperty("password")
            enableV3Signing = true
        }
    }
    buildTypes {
        release {
            // Without the team's key (you built this yourself) the debug key makes an APK that installs just as well.
            signingConfig = signingConfigs.findByName("rzn") ?: signingConfigs.getByName("debug")
            isMinifyEnabled = true // smaller and faster, which slower phones notice
            isShrinkResources = true
            proguardFiles(getDefaultProguardFile("proguard-android-optimize.txt"), "proguard-rules.pro")
        }
    }
    buildFeatures { compose = true }
    testOptions { unitTests.isIncludeAndroidResources = true }
}

dependencies {
    implementation(platform("androidx.compose:compose-bom:2025.10.01"))
    implementation("androidx.compose.ui:ui")
    implementation("androidx.compose.foundation:foundation")
    implementation("androidx.compose.material3:material3")
    implementation("androidx.activity:activity-compose:1.11.0")
    implementation("androidx.lifecycle:lifecycle-viewmodel-compose:2.9.4")
    implementation("androidx.camera:camera-camera2:1.5.1")
    implementation("androidx.camera:camera-lifecycle:1.5.1")
    implementation("androidx.camera:camera-view:1.5.1")
    implementation("com.google.zxing:core:3.5.3")
    implementation("com.google.ar:core:1.58.0") // where the phone is in the room

    testImplementation("junit:junit:4.13.2")
    testImplementation("org.robolectric:robolectric:4.16")
    testImplementation("androidx.compose.ui:ui-test-junit4")
    debugImplementation("androidx.compose.ui:ui-test-manifest")
}

// ./gradlew test -Pslopcam.pc=PORT:KEY runs the live test against a PC; -Pslopcam.picture=FILE fills the screenshots.
tasks.withType<Test>().configureEach {
    listOf("slopcam.pc", "slopcam.film", "slopcam.picture", "slopcam.out").forEach { name -> providers.gradleProperty(name).orNull?.let { systemProperty(name, it) } }
    maxParallelForks = 2
    testLogging.showStandardStreams = true
}
