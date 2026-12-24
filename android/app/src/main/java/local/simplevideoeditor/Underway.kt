package local.simplevideoeditor

import android.app.ActivityManager
import android.app.ApplicationExitInfo
import android.content.Context
import android.net.Uri
import android.os.Build
import android.provider.Settings
import androidx.core.net.toUri
import java.io.File
import java.io.FileOutputStream
import kotlin.math.abs
import kotlinx.serialization.KSerializer
import kotlinx.serialization.Serializable
import kotlinx.serialization.descriptors.PrimitiveKind
import kotlinx.serialization.descriptors.PrimitiveSerialDescriptor
import kotlinx.serialization.encoding.Decoder
import kotlinx.serialization.encoding.Encoder

/** An export as it is written down, so that it can begin again after the app was killed. */
@Serializable
data class Underway(
    val shots: List<Shot>,
    val choice: Choice,
    val finish: Finish,
    /** The folder with the app's copies of the footage. */
    val copies: String,
    /** When it was started last, in milliseconds since 1970. */
    val began: Long = 0,
    val starts: Int = 0,
    /** The run of the phone in which the app was left alone with it, as Android allows. Null while somebody looks on. */
    val alone: Int? = null,
)

/** What to do when an export is cut short, and what to tell about leaving the app. */
object Rules {
    /** Who ended the app. For [APP] it was a crash or an update. */
    enum class Who { PERSON, SYSTEM, APP }
    enum class Next { AGAIN, GIVE_UP, DROP }

    private val own = setOf(ApplicationExitInfo.REASON_EXIT_SELF, ApplicationExitInfo.REASON_CRASH, ApplicationExitInfo.REASON_CRASH_NATIVE,
        ApplicationExitInfo.REASON_ANR, ApplicationExitInfo.REASON_INITIALIZATION_FAILURE, ApplicationExitInfo.REASON_PERMISSION_CHANGE,
        ApplicationExitInfo.REASON_DEPENDENCY_DIED, ApplicationExitInfo.REASON_PACKAGE_STATE_CHANGE, ApplicationExitInfo.REASON_PACKAGE_UPDATED)

    /** [reason] is one of [ApplicationExitInfo]'s, or null when Android doesn't tell. */
    fun who(reason: Int?, updated: Boolean) = when {
        updated -> Who.APP      // some versions of Android say that it was the person
        reason == ApplicationExitInfo.REASON_USER_REQUESTED || reason == ApplicationExitInfo.REASON_USER_STOPPED -> Who.PERSON
        reason in own -> Who.APP
        else -> Who.SYSTEM
    }

    /** An export that never gets to its end may be what ends the app, so it isn't started again and again. */
    fun next(who: Who, starts: Int) = if (who == Who.PERSON) Next.DROP else if (starts >= 3) Next.GIVE_UP else Next.AGAIN

    /** [service] is what became of the service that lets the app work out of sight. */
    fun leave(service: Exports.Leave, restricted: Boolean, stops: Boolean) = when {
        restricted -> Exports.Leave.RESTRICTED
        service == Exports.Leave.YES && stops -> Exports.Leave.STOPPED
        else -> service
    }

    /** Whether a system that [killed] the app at that time may well do so again. */
    fun stops(killed: Long?, now: Long) = killed != null && now - killed in 0..30 * 24 * 60 * 60 * 1000L

    /** Android says only in words why it refuses the service. */
    fun refusal(words: String?) = if (words?.contains("time limit", ignoreCase = true) == true) Exports.Leave.TIME else Exports.Leave.REFUSED

    /**
     * Whether it helps to begin again after an export broke off [at] some point. Another app may have taken the video chip,
     * but only while this one was [away]. Breaking off where it did [before] is the footage's fault.
     */
    fun again(away: Boolean, at: Float, before: Float?) = away && (before == null || at < 0.01f || abs(at - before) > 0.01f)
}

/** What is written down about exports. A new phone must not inherit it, so it isn't kept with the lists. */
class Diary(private val home: File) {
    constructor(context: Context) : this(context.noBackupFilesDir)

    var underway: Underway?
        get() = read("export.json")?.let { runCatching { Store.json.decodeFromString<Underway>(it) }.getOrNull() }
        set(v) { write("export.json", v?.let { Store.json.encodeToString(it) }) }

    /** How the last one ended, until the person has closed the export sheet. */
    var end: Exports.Stage?
        get() = read("export-end.json")?.let { runCatching { Store.json.decodeFromString<Exports.Stage>(it) }.getOrNull() }
        set(v) { write("export-end.json", v?.let { Store.json.encodeToString(it) }) }

    /** When the system last killed the app during an export out of sight, in milliseconds since 1970. */
    var killed: Long?
        get() = read("export-killed")?.toLongOrNull()
        set(v) { write("export-killed", v?.toString()) }

    private fun read(name: String) = runCatching { File(home, name).readText() }.getOrNull()

    /** To the side first, so that what is there is always whole. No export has to fail because this can't be written. */
    private fun write(name: String, text: String?) = runCatching {
        val file = File(home, name)
        if (text == null) return@runCatching file.delete()
        val side = File(home, ".$name.new")
        FileOutputStream(side).use {
            it.write(text.toByteArray())
            it.fd.sync()
        }
        side.renameTo(file)
    }
}

/** A video's address is written down as text. */
object Address : KSerializer<Uri> {
    override val descriptor = PrimitiveSerialDescriptor("Address", PrimitiveKind.STRING)
    override fun serialize(encoder: Encoder, value: Uri) = encoder.encodeString(value.toString())
    override fun deserialize(decoder: Decoder): Uri = decoder.decodeString().toUri()
}

/** Which run of the phone this is. */
internal val Context.boot get() = Settings.Global.getInt(contentResolver, Settings.Global.BOOT_COUNT, 0)

/** Whether the person has restricted what the app may do in the background. */
internal val Context.restricted get() = getSystemService(ActivityManager::class.java).isBackgroundRestricted

/** Who ended the app first after [since], in milliseconds since 1970. */
internal fun Context.ended(since: Long) = Rules.who(died(this, since), packageManager.getPackageInfo(packageName, 0).lastUpdateTime > since)

/** The reason that Android gives for it, from Android 11 on. Tests can say something else. */
internal var died: (Context, Long) -> Int? = { context, since ->
    if (Build.VERSION.SDK_INT < 30) null
    else context.getSystemService(ActivityManager::class.java).getHistoricalProcessExitReasons(null, 0, 0).lastOrNull { it.timestamp >= since }?.reason
}
