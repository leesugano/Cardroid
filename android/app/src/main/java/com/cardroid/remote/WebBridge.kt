package com.cardroid.remote

import android.content.Context
import android.os.Build
import android.os.VibrationEffect
import android.os.Vibrator
import android.webkit.JavascriptInterface
import java.io.File

/**
 * JavaScript <-> Android Native Bridge exposed as window.CardroidNative.
 * Provides Bluetooth RFCOMM transport, USB Dev WebSocket, Taptic-like haptics,
 * persistent local thumbnail disk cache (saves Bluetooth airtime!), and Kiosk exit.
 */
class WebBridge(
    private val activity: MainActivity
) {
    private val cacheDir = File(activity.filesDir, "thumb_cache").apply { mkdirs() }
    private val vibrator = activity.getSystemService(Context.VIBRATOR_SERVICE) as? Vibrator

    @JavascriptInterface
    fun sendMessage(json: String) {
        CardroidTransportManager.sendLine(json)
    }

    @JavascriptInterface
    fun getConnectionStatus(): String {
        return CardroidTransportManager.getStatusJson(activity.isKioskLocked())
    }

    @JavascriptInterface
    fun getPairedBluetoothDevices(): String {
        return CardroidTransportManager.getPairedBluetoothDevicesJson()
    }

    @JavascriptInterface
    fun connectBluetooth(address: String) {
        CardroidTransportManager.connectBluetooth(address)
    }

    @JavascriptInterface
    fun connectUsbDev(url: String) {
        CardroidTransportManager.connectUsbDev(url)
    }

    @JavascriptInterface
    fun disconnect() {
        CardroidTransportManager.disconnect()
    }

    @JavascriptInterface
    fun haptic(kind: String) {
        val v = vibrator ?: return
        try {
            val (ms, amp) = when (kind) {
                "heavy" -> 26L to 180
                "medium" -> 14L to 130
                "selection" -> 5L to 70
                else -> 8L to 95
            }
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
                v.vibrate(VibrationEffect.createOneShot(ms, amp))
            } else {
                @Suppress("DEPRECATION")
                v.vibrate(ms)
            }
        } catch (_: Exception) {}
    }

    @JavascriptInterface
    fun getCachedThumb(key: String): String {
        return try {
            val safe = key.replace(Regex("[^a-zA-Z0-9_-]"), "_")
            val file = File(cacheDir, "$safe.txt")
            if (file.exists()) {
                file.setLastModified(System.currentTimeMillis())
                file.readText(Charsets.UTF_8)
            } else ""
        } catch (_: Exception) {
            ""
        }
    }

    @JavascriptInterface
    fun saveCachedThumb(key: String, dataUrl: String) {
        try {
            val safe = key.replace(Regex("[^a-zA-Z0-9_-]"), "_")
            val file = File(cacheDir, "$safe.txt")
            file.writeText(dataUrl, Charsets.UTF_8)
            pruneCacheIfNeeded()
        } catch (_: Exception) {}
    }

    @JavascriptInterface
    fun exitKiosk() {
        activity.runOnUiThread { activity.exitKioskMode() }
    }

    @JavascriptInterface
    fun isKioskActive(): Boolean = activity.isKioskLocked()

    private fun pruneCacheIfNeeded() {
        val files = cacheDir.listFiles() ?: return
        if (files.size > 260) {
            files.sortedBy { it.lastModified() }.take(files.size - 200).forEach { it.delete() }
        }
    }
}
