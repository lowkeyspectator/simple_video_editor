package local.simplevideoeditor

import java.io.File
import java.io.FileOutputStream
import java.io.IOException
import java.nio.file.Files
import java.nio.file.StandardCopyOption
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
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
    private val marker = File(home, "highlights-emptied")
    private val shelf = File(home, "library.json")
    val copies = File(home, "Shots")
    /** Videos shared from other apps, which only lend them for a moment. */
    val brought = File(home, "Videos")

    /** What only other versions of the app know, such as another kind of fade. It stays in the list until it is replaced. */
    private var others = emptyMap<String, JsonElement>()

    class Opened(val shots: List<Shot>, val finish: Finish, val used: Set<String>, val setAside: String? = null)

    fun open(now: Long = System.currentTimeMillis()): Opened {
        if (!list.exists()) {
            runCatching { marker.delete() }
            return Opened(emptyList(), Finish(), used())
        }
        return try {
            val text = list.readText()
            val all = json.parseToJsonElement(text).jsonObject
            val shots = json.decodeFromJsonElement<Project>(all).shots
            // Something unexpected here must never cost anyone their clips.
            val music = all["music"]?.let { runCatching { json.decodeFromJsonElement<Music>(it) }.getOrNull() }
            val fade = Fade.entries.firstOrNull { it.key != null && JsonPrimitive(it.key) == all["fade"] }
            others = all - setOfNotNull("shots", music?.let { "music" }, fade?.let { "fade" })
            // Only a list that says itself that it has no clips. After a damaged one the backup may be all that is left.
            val emptied = (all["shots"] as? JsonArray)?.isEmpty() == true && home.list()?.none { it.startsWith("${list.nameWithoutExtension}-unreadable-") } == true
            // The second start in a row without clips lets go of the backup, and so of the copies it names.
            runCatching {
                if (emptied && marker.exists()) {
                    if (!backup.exists() || backup.delete()) marker.delete()
                } else {
                    marker.delete()
                    if (emptied && backup.exists()) write(marker, "")
                }
            }
            val used = used()
            // The list as it was when the app opened, in case something goes wrong later.
            if (shots.isNotEmpty()) runCatching { write(backup, text) }
            Opened(shots, Finish(fade ?: Fade.NONE, music), used)
        } catch (e: Exception) {
            runCatching { marker.delete() }
            Opened(emptyList(), Finish(), used(), setAside(list, now))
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
    fun save(shots: List<Shot>, finish: Finish) {
        val all = json.encodeToJsonElement(Project(shots)).jsonObject + others
        val added = listOfNotNull(finish.music?.let { "music" to json.encodeToJsonElement(it) }, finish.fade.key?.let { "fade" to JsonPrimitive(it) })
        write(list, json.encodeToString(JsonObject(all + added)))
    }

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
        /** Footage, and music. */
        private val COPY = Regex("""[0-9A-F\-]{36}-\d+-\d+\.mp4|music-[0-9A-F\-]{36}\.\w+""")
    }
}

/** Every change to the reel can be taken back, and taken back again. */
class History<T : Any>(private val limit: Int = 100) {
    private val past = ArrayDeque<T>()
    private val future = ArrayDeque<T>()
    val canUndo get() = past.isNotEmpty()
    val canRedo get() = future.isNotEmpty()

    fun changed(before: T) {
        past.addLast(before)
        if (past.size > limit) past.removeFirst()
        future.clear()
    }

    fun undo(now: T): T? = past.removeLastOrNull()?.also { future.addLast(now) }
    fun redo(now: T): T? = future.removeLastOrNull()?.also { past.addLast(now) }
}
