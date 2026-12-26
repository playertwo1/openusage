pluginManagement {
    includeBuild("../AndroidBuildLogic")
    repositories {
        google()
        // Google's mirror of Maven Central first: Maven Central rate-limits shared CI runners (HTTP 429).
        maven("https://maven-central.storage-download.googleapis.com/maven2/")
        mavenCentral()
        gradlePluginPortal()
    }
}

dependencyResolutionManagement {
    repositoriesMode.set(RepositoriesMode.FAIL_ON_PROJECT_REPOS)
    repositories {
        google()
        // Google's mirror of Maven Central first: Maven Central rate-limits shared CI runners (HTTP 429).
        maven("https://maven-central.storage-download.googleapis.com/maven2/")
        mavenCentral()
    }
}

rootProject.name = "OpenUsageMobile"
includeBuild("../AndroidSharedUI")
include(":core", ":app")
