pluginManagement {
    repositories {
        google()
        gradlePluginPortal()
    }
}

dependencyResolutionManagement {
    repositoriesMode = RepositoriesMode.FAIL_ON_PROJECT_REPOS
    repositories {
        google()
        // Google's copy of Maven Central.
        maven("https://maven-central.storage-download.googleapis.com/maven2/")
    }
}

rootProject.name = "simple_video_editor"
include(":app")
