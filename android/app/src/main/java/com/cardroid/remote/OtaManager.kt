package com.cardroid.remote

import android.app.PendingIntent
import android.app.admin.DevicePolicyManager
import android.content.Context
import android.content.Intent
import android.content.pm.PackageInstaller
import android.os.Build
import android.util.Base64
import androidx.core.content.FileProvider
import org.json.JSONObject
import java.io.BufferedOutputStream
import java.io.File
import java.io.FileInputStream
import java.io.FileOutputStream
import java.security.MessageDigest
import java.util.zip.ZipInputStream

/**
 * Receives Over-The-Air updates pushed from the CHUWI CarPC over Bluetooth RFCOMM (or USB):
 * - kind="ui":  ~70 KB zip -> atomically extracted into filesDir/ota_www and hot-reloaded in < 1s!
 * - kind="apk": ~3.8 MB APK -> verified with SHA-256 and installed silently if Device Owner (Kiosk)
 *               or via standard 1-tap installer otherwise.
 */
object OtaManager {
    private const val PREFS = "cardroid_ota_prefs"
    private const val KEY_UI_VER = "ui_version"
    private const val KEY_UI_APK_CODE = "ui_apk_code"

    private data class ActiveTransfer(
        val id: String,
        val kind: String,
        val version: String,
        val apkCode: Int,
        val expectedSha256: String,
        val file: File,
        var out: BufferedOutputStream,
        var nextIndex: Int = 0
    )

    private var active: ActiveTransfer? = null
    var onUiUpdated: (() -> Unit)? = null

    fun getCurrentApkCode(context: Context): Int {
        return try {
            val pi = context.packageManager.getPackageInfo(context.packageName, 0)
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) pi.longVersionCode.toInt()
            else @Suppress("DEPRECATION") pi.versionCode
        } catch (_: Exception) {
            1
        }
    }

    fun getCurrentUiVersion(context: Context): String {
        val prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
        val savedApk = prefs.getInt(KEY_UI_APK_CODE, 0)
        val curApk = getCurrentApkCode(context)
        val otaDir = File(context.filesDir, "ota_www")
        if (savedApk >= curApk && File(otaDir, "remote.html").exists()) {
            return prefs.getString(KEY_UI_VER, "1.0.0") ?: "1.0.0"
        }
        return try {
            context.packageManager.getPackageInfo(context.packageName, 0).versionName ?: "1.0.0"
        } catch (_: Exception) {
            "1.0.0"
        }
    }

    fun getActiveOtaUiDir(context: Context): File? {
        val prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
        val savedApk = prefs.getInt(KEY_UI_APK_CODE, 0)
        val curApk = getCurrentApkCode(context)
        val otaDir = File(context.filesDir, "ota_www")
        return if (savedApk >= curApk && File(otaDir, "remote.html").exists()) otaDir else null
    }

    fun isDeviceOwner(context: Context): Boolean {
        return try {
            val dpm = context.getSystemService(Context.DEVICE_POLICY_SERVICE) as DevicePolicyManager
            dpm.isDeviceOwnerApp(context.packageName)
        } catch (_: Exception) {
            false
        }
    }

    fun buildHelloMessage(context: Context): String {
        val payload = JSONObject()
        payload.put("uiVersion", getCurrentUiVersion(context))
        payload.put("apkCode", getCurrentApkCode(context))
        payload.put("isDeviceOwner", isDeviceOwner(context))
        val msg = JSONObject()
        msg.put("type", "ota.hello")
        msg.put("payload", payload)
        return msg.toString()
    }

    /**
     * Returns true if the message was an internal binary OTA transfer frame (handled natively).
     */
    fun tryHandleMessage(context: Context, jsonLine: String): Boolean {
        if (!jsonLine.contains(""""ota.transfer.""")) return false
        return try {
            val root = JSONObject(jsonLine)
            val type = root.optString("type", "")
            val p = root.optJSONObject("payload") ?: return false
            when (type) {
                "ota.transfer.start" -> {
                    handleStart(context, p)
                    true
                }
                "ota.transfer.chunk" -> {
                    handleChunk(p)
                    true
                }
                "ota.transfer.commit" -> {
                    handleCommit(context, p)
                    true
                }
                else -> false
            }
        } catch (ex: Exception) {
            sendAck("error", "Erro OTA: ${ex.message}", null, null)
            true
        }
    }

    @Synchronized
    private fun handleStart(context: Context, p: JSONObject) {
        cleanupActive()
        val id = p.optString("transferId")
        val kind = p.optString("kind", "ui")
        val version = p.optString("version", "1.0.0")
        val apkCode = p.optInt("apkCode", getCurrentApkCode(context))
        val sha = p.optString("sha256", "")

        val staging = File(context.filesDir, "ota_staging").apply { mkdirs() }
        val ext = if (kind == "apk") "apk" else "zip"
        val file = File(staging, "cardroid_${id}.$ext")
        if (file.exists()) file.delete()

        active = ActiveTransfer(
            id = id,
            kind = kind,
            version = version,
            apkCode = apkCode,
            expectedSha256 = sha,
            file = file,
            out = BufferedOutputStream(FileOutputStream(file))
        )
    }

    @Synchronized
    private fun handleChunk(p: JSONObject) {
        val cur = active ?: return
        if (p.optString("transferId") != cur.id) return
        val idx = p.optInt("index", -1)
        if (idx != cur.nextIndex) return
        val data = p.optString("data", "")
        if (data.isNotEmpty()) {
            val bytes = Base64.decode(data, Base64.DEFAULT)
            cur.out.write(bytes)
            cur.nextIndex++
        }
    }

    @Synchronized
    private fun handleCommit(context: Context, p: JSONObject) {
        val cur = active ?: return
        if (p.optString("transferId") != cur.id) return
        try {
            cur.out.flush()
            cur.out.close()
        } catch (_: Exception) {}
        active = null

        if (cur.expectedSha256.isNotEmpty()) {
            val actual = sha256File(cur.file)
            if (!actual.equals(cur.expectedSha256, ignoreCase = true)) {
                cur.file.delete()
                sendAck("error", "Hash SHA-256 inválido na transferência Bluetooth.", null, null)
                return
            }
        }

        if (cur.kind == "ui") {
            applyUiZip(context, cur.file, cur.version)
        } else if (cur.kind == "apk") {
            installApk(context, cur.file, cur.version, cur.apkCode)
        }
    }

    private fun applyUiZip(context: Context, zipFile: File, newVersion: String) {
        val tempDir = File(context.filesDir, "ota_www_tmp")
        val finalDir = File(context.filesDir, "ota_www")
        try {
            if (tempDir.exists()) tempDir.deleteRecursively()
            tempDir.mkdirs()

            val canonicalDest = tempDir.canonicalPath + File.separator
            ZipInputStream(FileInputStream(zipFile)).use { zis ->
                var entry = zis.nextEntry
                while (entry != null) {
                    val normalizedName = entry.name.replace('\\', '/').trimStart('/')
                    if (normalizedName.isEmpty()) {
                        zis.closeEntry()
                        entry = zis.nextEntry
                        continue
                    }
                    val outFile = File(tempDir, normalizedName)
                    if (!outFile.canonicalPath.startsWith(canonicalDest)) {
                        throw SecurityException("Zip path traversal bloqueado")
                    }
                    if (entry.isDirectory || normalizedName.endsWith("/")) {
                        outFile.mkdirs()
                    } else {
                        outFile.parentFile?.mkdirs()
                        FileOutputStream(outFile).use { fos -> zis.copyTo(fos) }
                    }
                    zis.closeEntry()
                    entry = zis.nextEntry
                }
            }

            if (!File(tempDir, "remote.html").exists()) {
                throw IllegalStateException("remote.html ausente no pacote OTA")
            }

            if (finalDir.exists()) finalDir.deleteRecursively()
            if (!tempDir.renameTo(finalDir)) {
                tempDir.copyRecursively(finalDir, overwrite = true)
                tempDir.deleteRecursively()
            }

            context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit()
                .putString(KEY_UI_VER, newVersion)
                .putInt(KEY_UI_APK_CODE, getCurrentApkCode(context))
                .apply()

            zipFile.delete()
            sendAck("ok", "Interface Apple atualizada para v$newVersion!", newVersion, getCurrentApkCode(context))
            onUiUpdated?.invoke()
        } catch (ex: Exception) {
            tempDir.deleteRecursively()
            sendAck("error", "Falha ao aplicar UI OTA: ${ex.message}", null, null)
        }
    }

    private fun installApk(context: Context, apkFile: File, version: String, apkCode: Int) {
        try {
            if (isDeviceOwner(context)) {
                // Silent zero-click installation in Kiosk Device Owner mode!
                val installer = context.packageManager.packageInstaller
                val params = PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL)
                val sessionId = installer.createSession(params)
                installer.openSession(sessionId).use { session ->
                    session.openWrite("cardroid_ota.apk", 0, apkFile.length()).use { out ->
                        FileInputStream(apkFile).use { inp -> inp.copyTo(out) }
                        session.fsync(out)
                    }
                    val intent = Intent(context, OtaInstallReceiver::class.java)
                    val flags = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S)
                        PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_MUTABLE
                    else PendingIntent.FLAG_UPDATE_CURRENT
                    val pi = PendingIntent.getBroadcast(context, sessionId, intent, flags)
                    session.commit(pi.intentSender)
                }
                sendAck("ok", "Instalando APK v$version silenciosamente...", version, apkCode)
            } else {
                // Interactive 1-tap fallback when Device Owner isn't enabled yet
                val uri = FileProvider.getUriForFile(context, "${context.packageName}.fileprovider", apkFile)
                val installIntent = Intent(Intent.ACTION_VIEW).apply {
                    setDataAndType(uri, "application/vnd.android.package-archive")
                    addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_ACTIVITY_NEW_TASK)
                }
                context.startActivity(installIntent)
                sendAck("ok", "Confirme a instalação do APK v$version na tela do celular.", version, apkCode)
            }
        } catch (ex: Exception) {
            sendAck("error", "Erro ao instalar APK: ${ex.message}", null, null)
        }
    }

    private fun sendAck(status: String, detail: String, uiVersion: String?, apkCode: Int?) {
        val payload = JSONObject()
        payload.put("status", status)
        payload.put("detail", detail)
        if (uiVersion != null) payload.put("uiVersion", uiVersion)
        if (apkCode != null) payload.put("apkCode", apkCode)
        val msg = JSONObject()
        msg.put("type", "ota.transfer.ack")
        msg.put("payload", payload)
        CardroidTransportManager.sendLine(msg.toString())
    }

    private fun cleanupActive() {
        active?.let {
            try { it.out.close() } catch (_: Exception) {}
            try { it.file.delete() } catch (_: Exception) {}
        }
        active = null
    }

    private fun sha256File(file: File): String {
        val md = MessageDigest.getInstance("SHA-256")
        FileInputStream(file).use { fis ->
            val buf = ByteArray(16 * 1024)
            var n: Int
            while (fis.read(buf).also { n = it } > 0) {
                md.update(buf, 0, n)
            }
        }
        return md.digest().joinToString("") { "%02x".format(it) }
    }
}
