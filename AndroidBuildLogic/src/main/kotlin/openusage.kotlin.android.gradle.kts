import com.android.build.api.dsl.CommonExtension

configureOpenUsageKotlinQuality()

pluginManager.withPlugin("com.android.base") {
    extensions.configure<CommonExtension<*, *, *, *, *, *>>("android") {
        lint {
            abortOnError = true
            warningsAsErrors = true
            checkReleaseBuilds = true
            // Non-deterministic upstream version checks break CI whenever a newer release is published.
            disable += setOf(
                "AndroidGradlePluginVersion",
                "GradleDependency",
                "NewerVersionAvailable",
            )
        }
    }
}
