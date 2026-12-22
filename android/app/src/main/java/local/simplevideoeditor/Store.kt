package local.simplevideoeditor

import java.io.File
import java.io.FileOutputStream
import java.io.IOException
import java.nio.file.Files
import java.nio.file.StandardCopyOption
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json

/** A video the person added. It stays where it is: only what is needed to find it again is kept. */
@Serializable
data class Video(
    val uri: String,
    val name: String,
    val title: String,
    val clipLabel: String? = null,
    val size: Long,
    val added: Long,                // milliseconds since 1970
    val recorded: Long? = null,
    val duration: Double = 0.0,
    val width: Int = 0,             // as shown, after any rotation
    val height: Int = 0,
    val fps: Double = 30.0,
    val owned: Boolean = false,     // copied into the app, because it was shared from another one
    val watched: Double = 0.0,      // where watching stopped
) {
    val short get() = duration <= 60
    val shape get() = if (height > 0) width.toFloat() / height else 16 / 9f
}

@Serializable
data class Shelf(val videos: List<Video> = emptyList())

/** The app's files. Everything is written to the side first, so a crash never leaves half a list. */
class Store(val home: File) {
    private val list = File(home, "highlights.json")
    private val backup = File(home, "highlights-backup.json")
    private val shelf = File(home, "library.json")
    val copies = File(home, "Shots")
    /** Videos shared from other apps, which only lend them for a moment. */
    val brought = File(home, "Videos")

    class Opened(val shots: List<Shot>, val used: Set<String>, val setAside: String? = null)

    fun open(now: Long = System.currentTimeMillis()): Opened {
        if (!list.exists()) return Opened(emptyList(), copiesIn(backup))
        return try {
            val text = list.readText()
            val shots = json.decodeFromString<Project>(text).shots
            // Keep whatever the list or its backup still refers to.
            val used = shots.mapNotNull { it.copy?.file }.toSet() + copiesIn(backup)
            // The list as it was when the app opened, in case something goes wrong later.
            if (shots.isNotEmpty()) runCatching { write(backup, text) }
            Opened(shots, used)
        } catch (e: Exception) {
            val aside = File(home, "highlights-unreadable-${now / 1000}.json")
            list.renameTo(aside)
            Opened(emptyList(), copiesIn(backup), aside.name)
        }
    }

    private fun copiesIn(file: File): Set<String> =
        runCatching { json.decodeFromString<Project>(file.readText()).shots.mapNotNull { it.copy?.file }.toSet() }.getOrDefault(emptySet())

    @Throws(IOException::class)
    fun save(shots: List<Shot>) = write(list, json.encodeToString(Project(shots)))

    fun videos(): List<Video> = runCatching { json.decodeFromString<Shelf>(shelf.readText()).videos }.getOrDefault(emptyList())

    @Throws(IOException::class)
    fun save(videos: Shelf) = write(shelf, json.encodeToString(videos))

    /** Removes copies nothing refers to any more. Only touches files the app named itself. */
    fun tidy(used: Set<String>) {
        copies.listFiles()?.forEach { if (it.name !in used && OURS.matches(it.name)) it.delete() }
    }

    private fun write(file: File, text: String) {
        home.mkdirs()
        val side = File(home, ".${file.name}.new")
        FileOutputStream(side).use {
            it.write(text.toByteArray())
            it.fd.sync()
        }
        Files.move(side.toPath(), file.toPath(), StandardCopyOption.ATOMIC_MOVE, StandardCopyOption.REPLACE_EXISTING)
    }

    companion object {
        val json = Json {
            prettyPrint = true
            ignoreUnknownKeys = true
            encodeDefaults = true
            explicitNulls = false
        }
        private val OURS = Regex("""[0-9A-F\-]{36}-\d+-\d+\.mp4|\.tmp-.+""")
    }
}

/** Every change to the reel can be taken back, and taken back again. */
class History(private val limit: Int = 100) {
    private val past = ArrayDeque<List<Shot>>()
    private val future = ArrayDeque<List<Shot>>()
    val canUndo get() = past.isNotEmpty()
    val canRedo get() = future.isNotEmpty()

    fun changed(before: List<Shot>) {
        past.addLast(before)
        if (past.size > limit) past.removeFirst()
        future.clear()
    }

    fun undo(now: List<Shot>): List<Shot>? = past.removeLastOrNull()?.also { future.addLast(now) }
    fun redo(now: List<Shot>): List<Shot>? = future.removeLastOrNull()?.also { past.addLast(now) }
}
