package local.simplevideoeditor

import java.io.File
import java.io.FileOutputStream
import java.io.IOException
import java.nio.file.Files
import java.nio.file.StandardCopyOption
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.decodeFromJsonElement
import kotlinx.serialization.json.encodeToJsonElement
import kotlinx.serialization.json.jsonObject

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

    /** What only other versions of the app know, such as music and fades. It stays in the list. */
    private var others = emptyMap<String, JsonElement>()

    class Opened(val shots: List<Shot>, val used: Set<String>, val setAside: String? = null)

    fun open(now: Long = System.currentTimeMillis()): Opened {
        if (!list.exists()) return Opened(emptyList(), used())
        return try {
            val text = list.readText()
            val all = json.parseToJsonElement(text).jsonObject
            val shots = json.decodeFromJsonElement<Project>(all).shots
            others = all - "shots"
            val used = used()
            // The list as it was when the app opened, in case something goes wrong later.
            if (shots.isNotEmpty()) runCatching { write(backup, text) }
            Opened(shots, used)
        } catch (e: Exception) {
            Opened(emptyList(), used(), setAside(list, now))
        }
    }

    private fun setAside(file: File, now: Long): String {
        val aside = File(home, "${file.nameWithoutExtension}-unreadable-${now / 1000}.json")
        file.renameTo(aside)
        return aside.name
    }

    /** Everything the lists say, also the backup and those that can't be read any more. What they name must not be thrown away. */
    fun lists(): String = home.listFiles { f: File -> f.name.endsWith(".json") }.orEmpty()
        .joinToString("\n") { runCatching { it.readText() }.getOrDefault("") }

    private fun used(): Set<String> = COPY.findAll(lists()).map { it.value }.toSet()

    @Throws(IOException::class)
    fun save(shots: List<Shot>) = write(list, json.encodeToString(JsonObject(json.encodeToJsonElement(Project(shots)).jsonObject + others)))

    fun videos(now: Long = System.currentTimeMillis()): List<Video> {
        if (!shelf.exists()) return emptyList()
        return try { json.decodeFromString<Shelf>(shelf.readText()).videos } catch (e: Exception) { setAside(shelf, now); emptyList() }
    }

    @Throws(IOException::class)
    fun save(videos: Shelf) = write(shelf, json.encodeToString(videos))

    /** Removes copies nothing refers to any more. Only touches files the app named itself. */
    fun tidy(used: Set<String>) {
        copies.listFiles()?.forEach { if (it.name !in used && (COPY.matches(it.name) || it.name.startsWith(".tmp-"))) it.delete() }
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
        private val COPY = Regex("""[0-9A-F\-]{36}-\d+-\d+\.mp4""")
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
