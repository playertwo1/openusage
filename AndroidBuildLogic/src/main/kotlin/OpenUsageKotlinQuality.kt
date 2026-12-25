import com.diffplug.gradle.spotless.SpotlessExtension
import io.gitlab.arturbosch.detekt.extensions.DetektExtension
import org.gradle.api.Project
import org.gradle.kotlin.dsl.configure
import org.gradle.kotlin.dsl.withType
import org.jetbrains.kotlin.gradle.dsl.JvmTarget
import org.jetbrains.kotlin.gradle.tasks.KotlinJvmCompile
import java.io.File

private const val KTLINT_VERSION = "1.5.0"

internal fun Project.findRepoRoot(): File {
    var dir: File? = projectDir
    while (dir != null) {
        if (File(dir, ".editorconfig").isFile && File(dir, "config/detekt/detekt.yml").isFile) {
            return dir
        }
        dir = dir.parentFile
    }
    error(
        "Could not locate repository root containing .editorconfig and config/detekt/detekt.yml " +
            "from ${projectDir.absolutePath}",
    )
}

internal fun Project.configureOpenUsageKotlinQuality() {
    val repoRoot = findRepoRoot()
    val editorConfigFile = File(repoRoot, ".editorconfig")
    val detektConfigFile = File(repoRoot, "config/detekt/detekt.yml")

    tasks.withType<KotlinJvmCompile>().configureEach {
        compilerOptions {
            jvmTarget.set(JvmTarget.JVM_17)
            allWarningsAsErrors.set(true)
        }
    }

    pluginManager.apply("com.diffplug.spotless")
    extensions.configure<SpotlessExtension> {
        kotlin {
            target("src/**/*.kt")
            targetExclude("**/build/**/*.kt")
            ktlint(KTLINT_VERSION).setEditorConfigPath(editorConfigFile)
        }
        kotlinGradle {
            target("*.gradle.kts")
            ktlint(KTLINT_VERSION).setEditorConfigPath(editorConfigFile)
        }
    }

    pluginManager.apply("io.gitlab.arturbosch.detekt")
    extensions.configure<DetektExtension> {
        buildUponDefaultConfig = true
        allRules = false
        parallel = true
        ignoreFailures = false
        config.setFrom(detektConfigFile)
    }
}
