package com.rznteam.slopcam

import android.content.ContentResolver
import android.content.ContentValues
import android.net.Uri
import android.os.Environment
import android.os.ParcelFileDescriptor
import android.os.StatFs
import android.provider.MediaStore
import org.json.JSONException
import org.json.JSONObject
import java.io.FileOutputStream
import java.io.IOException
import java.nio.ByteBuffer
import java.nio.channels.FileChannel
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.concurrent.Executors

/** What the PC says about a recording or photo. */
data class ClipNews(val id: Long, val stage: String, val photo: Boolean, val size: Long, val seconds: Double) {
    companion object {
        fun parse(json: String): ClipNews? = try {
            JSONObject(json).run { ClipNews(getLong("id"), getString("stage"), getBoolean("photo"), getLong("size"), getDouble("seconds")) }
                .takeIf { it.id in 0..0xFFFFFFFFL && it.size in 0..MOST }
        } catch (_: JSONException) { null }

        private const val MOST = 64L shl 30
    }
}

/** Where a clip is written to. The gallery in the app, a plain list in the tests. */
interface ClipTarget {
    /** @return null if the phone has no room for it. */
    fun create(news: ClipNews): Sink?
    interface Sink {
        fun write(data: ByteBuffer)
        fun keep(): Uri?
        fun discard()
    }
}

/**
 * Collects finished recordings from the PC. They come in numbered pieces; after a lost connection the rest is asked for,
 * not the whole clip again.
 */
class ClipCollector(
    private val target: ClipTarget,
    private val fetch: (id: Long, have: Long) -> Unit,
    private val got: (id: Long) -> Unit,
    private val onProgress: (Float?) -> Unit,
    private val onSaved: (Uri?, Boolean) -> Unit,
) {
    private class Job(val news: ClipNews) { var sink: ClipTarget.Sink? = null; var have = 0L; var asked = 0L }

    private val disk = Executors.newSingleThreadExecutor()
    private val jobs = LinkedHashMap<Long, Job>() // only touched on the disk thread
    private val done = HashSet<Long>()

    /** The PC has a finished clip. It repeats this after every reconnect until it knows that the phone has it. */
    fun offered(news: ClipNews) = run {
        if (news.id in done) { got(news.id); return@run }
        val job = jobs.getOrPut(news.id) { Job(news) }
        if (jobs.values.first() === job) next(true)
    }

    private fun next(again: Boolean = false) {
        val job = jobs.values.firstOrNull() ?: return onProgress(null)
        if (job.sink == null) {
            job.sink = target.create(job.news)
            if (job.sink == null) { jobs.remove(job.news.id); onSaved(null, job.news.photo); return next() } // it stays on the PC
        }
        if (again || job.have == 0L) { job.asked = job.have; fetch(job.news.id, job.have) }
        onProgress(job.have.toFloat() / job.news.size.coerceAtLeast(1))
    }

    fun chunk(id: Long, offset: Long, data: ByteBuffer) = run {
        val job = jobs[id] ?: return@run
        val sink = job.sink ?: return@run
        if (offset != job.have || job.have + data.remaining() > job.news.size) return@run // a leftover from before a reconnect
        val n = data.remaining()
        try { sink.write(data) } catch (_: IOException) { return@run fail(job) }
        job.have += n
        if (job.have < job.news.size) {
            if (job.have - job.asked >= ACK_EVERY) { job.asked = job.have; fetch(id, job.have); onProgress(job.have.toFloat() / job.news.size) }
            return@run
        }
        val uri = try { sink.keep() } catch (_: IOException) { return@run fail(job) }
        jobs.remove(id); done += id
        fetch(id, job.have); got(id)
        onSaved(uri, job.news.photo)
        next()
    }

    private fun fail(job: Job) {
        job.sink?.discard()
        jobs.remove(job.news.id)
        onSaved(null, job.news.photo)
        next()
    }

    fun close() { run { jobs.values.forEach { it.sink?.discard() }; jobs.clear() }; disk.shutdown() }

    private fun run(work: () -> Unit) {
        try { disk.execute { try { work() } catch (_: RuntimeException) { onProgress(null); onSaved(null, false) } } } // one bad clip must not end the app
        catch (_: java.util.concurrent.RejectedExecutionException) { }
    }

    private companion object { const val ACK_EVERY = 64 * 1024L }
}

/** Writes clips to the phone's gallery. They show up there once they are complete. */
class Gallery(private val resolver: ContentResolver) : ClipTarget {
    override fun create(news: ClipNews): ClipTarget.Sink? {
        val free = StatFs(Environment.getDataDirectory().path).availableBytes
        if (free < news.size + SPARE) return null
        val name = "SlopCam_" + SimpleDateFormat("yyyyMMdd_HHmmss_SSS", Locale.US).format(Date())
        val uri = resolver.insert(if (news.photo) MediaStore.Images.Media.EXTERNAL_CONTENT_URI else MediaStore.Video.Media.EXTERNAL_CONTENT_URI, ContentValues().apply {
            put(MediaStore.MediaColumns.DISPLAY_NAME, name + if (news.photo) ".jpg" else ".mp4")
            put(MediaStore.MediaColumns.MIME_TYPE, if (news.photo) "image/jpeg" else "video/mp4")
            put(MediaStore.MediaColumns.RELATIVE_PATH, (if (news.photo) Environment.DIRECTORY_PICTURES else Environment.DIRECTORY_DCIM) + "/SlopCam")
            put(MediaStore.MediaColumns.IS_PENDING, 1)
        }) ?: return null
        val file = try { resolver.openFileDescriptor(uri, "w") } catch (_: IOException) { null }
        if (file == null) { resolver.delete(uri, null, null); return null }
        return Entry(uri, ParcelFileDescriptor.AutoCloseOutputStream(file))
    }

    private inner class Entry(private val uri: Uri, private val file: FileOutputStream) : ClipTarget.Sink {
        private val out: FileChannel = file.channel
        override fun write(data: ByteBuffer) { while (data.hasRemaining()) out.write(data) }
        override fun keep(): Uri {
            file.close()
            resolver.update(uri, ContentValues().apply { put(MediaStore.MediaColumns.IS_PENDING, 0) }, null, null)
            return uri
        }
        override fun discard() { runCatching { file.close() }; runCatching { resolver.delete(uri, null, null) } }
    }

    private companion object { const val SPARE = 100L shl 20 }
}
