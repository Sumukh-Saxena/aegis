plugins {
    id("com.android.application")
}

android {
    namespace = "com.aegis.voice"
    compileSdk = 37

    defaultConfig {
        applicationId = "com.aegis.voice"
        minSdk = 26
        targetSdk = 35
        versionCode = 1
        versionName = "0.1.0"
        testInstrumentationRunner = "androidx.test.runner.AndroidJUnitRunner"
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

}

dependencies {
    implementation("com.google.android.gms:play-services-auth:22.0.0")
    testImplementation("junit:junit:4.13.2")
    // Real org.json implementation for JVM unit tests (the Android framework only provides stubs at compile time).
    testImplementation("org.json:json:20240303")
}
